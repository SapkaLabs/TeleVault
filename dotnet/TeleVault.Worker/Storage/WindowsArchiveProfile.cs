using TeleVault.Application;
using TeleVault.Platform;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using TeleVault.Worker.Browser;
using TeleVault.Worker.Telegram;

namespace TeleVault.Worker.Storage;

/// <summary>The desktop-owned archive selection and offline operations for one Windows profile.</summary>
public sealed class WindowsArchiveProfile : IArchiveLocation
{
    private const string Locator = "archive.locator";
    private const string Bootstrap = "archive.bootstrap";
    private const string PendingRestore = "archive.restore";
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };
    private readonly string _root;
    private readonly ISecretProtector _protector;
    private readonly IArchiveFiles _files;
    private readonly IArchiveMetadataProvider _metadata;
    private readonly ArchiveRecoveryCopy _recovery;

    public WindowsArchiveProfile(string root, ISecretProtector protector, IArchiveFiles files,
        IArchiveWriterLease writerLease)
    {
        _protector = protector;
        _files = files;
        _metadata = new SqliteArchiveProvider(writerLease);
        _recovery = new ArchiveRecoveryCopy(files, writerLease, _metadata);
        _root = _files.LocalPath(root, ArchivePathUse.PrivateLocation);
        _files.ValidateArchiveFolder(_root);
    }

    public void RegisterArchive(IServiceCollection services, string? initialDirectory = null)
    {
        services.AddSingleton(_ => Open(initialDirectory));
        services.AddSingleton(provider =>
        {
            var metadata = provider.GetRequiredService<MountedArchive>().Metadata;
            return new ProtectedTelegramRegistration(_root, metadata.Identity, metadata.ReadTelegramRegistration,
                metadata.TrySaveTelegramRegistration, _protector, _files);
        });
        services.AddHostedService<MountGuard>();
        services.AddSingleton(provider =>
        {
            var mounted = provider.GetRequiredService<MountedArchive>();
            var metadata = mounted.Metadata;
            var diagnostics = provider.GetService<WorkerDiagnostics>();
            var registrations = provider.GetRequiredService<ProtectedTelegramRegistration>();
            ProtectedTelegramSession SessionFor(TelegramSessionOwner owner) => new(_root, owner, metadata.IsTelegramSessionCurrent, _protector, _files);
            return new TelegramAccounts(metadata,
                (owner, requireExistingSession) =>
                {
                    var registration = registrations.Read(owner.Account.WorkspaceId, owner.RegistrationRevision)
                        ?? throw new FileNotFoundException("The protected Telegram registration is unavailable.");
                    return new WTelegramAccountClient(registration, SessionFor(owner), requireExistingSession);
                },
                owner => SessionFor(owner).DeleteRevokedSession(),
                new ArchiveMediaDownloader(metadata, mounted.BinaryStore, diagnostics), diagnostics);
        });
        services.AddHostedService(provider => provider.GetRequiredService<TelegramAccounts>());
    }

    public void RegisterBrowser(IServiceCollection services, string assetDirectory)
    {
        services.AddHostedService(provider => new BrowserReplayMaintenance(provider.GetRequiredService<MountedArchive>().Metadata));
        services.AddSingleton(provider =>
        {
            var archive = provider.GetRequiredService<MountedArchive>();
            var api = new TelegramOperations(archive.Metadata, provider.GetRequiredService<ProtectedTelegramRegistration>(),
                provider.GetRequiredService<TelegramAccounts>());
            string version = typeof(ArchiveWorkerHost).Assembly.GetName().Version!.ToString(3);
            var reader = new ReaderOperations(archive.Metadata, archive.BinaryStore, version);
            var work = new WorkOperations(archive.Metadata, archive.BinaryStore);
            var originals = new OriginalOperations(archive.Metadata, archive.BinaryStore);
            return new BrowserWorker(assetDirectory, (app, access) =>
            {
                app.MapTelegramBrowser(access, api, new CapturePolicyOperations(archive.Metadata));
                app.MapArchiveWork(access, work);
                app.MapArchiveReader(access, reader);
                new ArchiveMediaEndpoint(originals, access).Map(app);
                new BrowserEventStream(reader, access).Map(app);
            }, archive.Metadata.ReadWorkspaceAccess);
        });
        services.AddHostedService(provider => provider.GetRequiredService<BrowserWorker>());
    }

    public void CopyArchive(string destination, bool select)
        => CopyArchive(destination, select, progress: null, CancellationToken.None);

    public string? SelectedDirectory
    {
        get
        {
            try
            {
                using var profile = _files.PinPrivate(_root, create: false);
                return ReadSelection(Locator)?.Directory;
            }
            catch (DirectoryNotFoundException)
            {
                return null;
            }
        }
    }

    public void MoveArchive(string destination, IProgress<ArchiveMovePhase> progress, CancellationToken cancellationToken)
        => CopyArchive(destination, select: true, progress, cancellationToken);

    public void RebuildArchiveProjections(long workspace, long account)
    {
        var scope = new AccountArchive(workspace, account);
        using var profile = Acquire();
        EnsureNoRestore();
        var selected = ReadSelection(Locator) ?? throw new InvalidOperationException("No archive has been selected.");
        using var archive = OpenStorage(selected, create: false);
        archive.Metadata.RebuildProjections(scope);
    }

    private void CopyArchive(string destination, bool select, IProgress<ArchiveMovePhase>? progress,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        progress?.Report(ArchiveMovePhase.Preparing);
        using var profile = Acquire();
        EnsureNoRestore();
        Selection selected = ReadSelection(Locator) ?? throw new InvalidOperationException("No archive has been selected.");
        string target = ValidateExternalArchive(destination);
        if (_files.SamePath(selected.Directory, target))
            throw new IOException("Choose a different archive folder.");

        _recovery.Create(selected.Directory, target, selected.Identity, cancellationToken, progress);
        if (select)
        {
            progress?.Report(ArchiveMovePhase.Switching);
            cancellationToken.ThrowIfCancellationRequested();
            WriteSelection(Locator, new Selection(target, selected.Identity), replace: true);
        }
    }

    public void RestoreArchive(string sourceDirectory, string destination)
    {
        using var profile = Acquire();
        string source = _files.LocalPath(sourceDirectory, ArchivePathUse.PrivateLocation);
        string target = ValidateExternalArchive(destination);
        var identity = ReadIdentity(source);
        Selection? selected = ReadSelection(Locator);
        if (selected is not null && selected.Identity != identity)
            throw new InvalidDataException("The recovery copy has a different identity from the selected archive.");

        RestoreDocument? pending = ReadDocument<RestoreDocument>(PendingRestore);
        var restore = new RestoreDocument(source, target, identity.Value);
        if (pending is not null && pending != restore)
            throw new InvalidOperationException("Resume the pending restore with the same source and destination.");

        if (selected is not null && _files.SamePath(selected.Directory, target))
        {
            if (pending is null)
                throw new IOException("Choose a separate destination for recovery.");

            File.Delete(Path.Combine(_root, PendingRestore));
            return;
        }

        if (pending is null)
        {
            _recovery.Create(source, target, identity);
            WriteDocument(PendingRestore, restore, replace: false);
        }

        using (var archive = OpenStorage(new Selection(target, identity), create: false))
            archive.Metadata.RequireFreshAuthorization();

        WriteSelection(Locator, new Selection(target, identity), replace: selected is not null);
        File.Delete(Path.Combine(_root, PendingRestore));
    }

    internal MountedArchive Open(string? initialDirectory = null)
    {
        var profile = Acquire();
        try
        {
            Selection? selected = ReadSelection(Locator);
            RestoreDocument? pending = ReadDocument<RestoreDocument>(PendingRestore);
            if (pending is not null)
            {
                if (selected is null || selected.Identity.Value != pending.Identity ||
                    !_files.SamePath(selected.Directory, pending.Destination))
                    throw new InvalidOperationException("Resume the pending archive restore before continuing.");

                // Selection was committed before the interruption. The verified destination is authoritative.
                File.Delete(Path.Combine(_root, PendingRestore));
            }

            if (selected is not null)
            {
                if (initialDirectory is not null && !_files.SamePath(selected.Directory, _files.LocalPath(initialDirectory, ArchivePathUse.PrivateLocation)))
                    throw new InvalidOperationException("An archive folder is already selected.");

                return new MountedArchive(profile, OpenStorage(selected, create: false));
            }

            Selection? bootstrap = ReadSelection(Bootstrap);
            if (bootstrap is null)
            {
                string archiveFolder = initialDirectory is null
                    ? Path.Combine(_root, "archive") : ValidateExternalArchive(initialDirectory);
                if (Directory.Exists(archiveFolder) || File.Exists(archiveFolder))
                    throw new IOException("Choose a new folder for a new archive, or restore an existing archive.");

                bootstrap = new Selection(archiveFolder,
                    new ArchiveIdentity(Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16))));
                WriteSelection(Bootstrap, bootstrap, replace: false);
            }
            else if (initialDirectory is not null &&
                     !_files.SamePath(bootstrap.Directory, _files.LocalPath(initialDirectory, ArchivePathUse.PrivateLocation)))
            {
                throw new InvalidOperationException("Resume initial setup with the same archive folder.");
            }

            var storage = OpenStorage(bootstrap, create: true);
            try
            {
                WriteSelection(Locator, bootstrap, replace: false);
                File.Delete(Path.Combine(_root, Bootstrap));
                return new MountedArchive(profile, storage);
            }
            catch
            {
                storage.Dispose();
                throw;
            }
        }
        catch
        {
            profile.Dispose();
            throw;
        }
    }

    private MountedStorage OpenStorage(Selection selection, bool create)
    {
        _files.ValidateArchiveFolder(selection.Directory);
        var pins = _files.PinPrivate(selection.Directory, create);
        try
        {
            var metadata = _metadata.Open(selection.Directory, selection.Identity, create);
            try
            {
                bool initializeMedia = !metadata.IsMediaStoreInitialized();
                var media = LocalMediaStore.Open(selection.Directory, selection.Identity, create: initializeMedia, _files);
                if (initializeMedia)
                    metadata.MarkMediaStoreInitialized();
                return new MountedStorage(pins, metadata, media);
            }
            catch
            {
                metadata.Dispose();
                throw;
            }
        }
        catch
        {
            pins.Dispose();
            throw;
        }
    }

    private ProfileLock Acquire()
    {
        var pins = _files.PinPrivate(_root, create: true);
        try
        {
            var file = _files.OpenFile(Path.Combine(_root, "profile.lock"),
                FileAccess.ReadWrite, FileShare.ReadWrite, FileMode.OpenOrCreate);
            try
            {
                _files.Lock(file);
                return new ProfileLock(pins, file);
            }
            catch
            {
                file.Dispose();
                throw new IOException("Close the archive worker before running an offline archive operation.");
            }
        }
        catch
        {
            pins.Dispose();
            throw;
        }
    }

    private string ValidateExternalArchive(string directory)
    {
        string full = _files.LocalPath(directory, ArchivePathUse.PrivateLocation);
        _files.ValidateArchiveFolder(full);
        if (_files.Contains(_root, full) || _files.Contains(full, _root))
            throw new IOException("Choose an archive folder separate from the application profile.");
        return full;
    }

    private Selection? ReadSelection(string file)
    {
        var document = ReadDocument<SelectionDocument>(file);
        if (document is null)
            return null;
        if (document.Version != 1)
            throw new InvalidDataException("The archive locator version is unsupported.");

        return new Selection(_files.LocalPath(document.Directory, ArchivePathUse.PrivateLocation), new ArchiveIdentity(document.Identity));
    }

    private void WriteSelection(string file, Selection selection, bool replace) =>
        WriteDocument(file, new SelectionDocument(1, selection.Identity.Value, selection.Directory), replace);

    private T? ReadDocument<T>(string name) where T : class
    {
        try
        {
            using var file = _files.OpenFile(Path.Combine(_root, name), FileAccess.Read, FileShare.Read, FileMode.Open);
            if (file.Length is 0 or > 32 * 1024)
                throw new InvalidDataException("The archive selection file has an invalid length.");
            return JsonSerializer.Deserialize<T>(file, JsonOptions)
                ?? throw new InvalidDataException("The archive selection file is empty.");
        }
        catch (FileNotFoundException)
        {
            return null;
        }
        catch (JsonException error)
        {
            throw new InvalidDataException("The archive selection file could not be read.", error);
        }
    }

    private void WriteDocument<T>(string name, T value, bool replace)
    {
        string destination = Path.Combine(_root, name);
        string temporary = Path.Combine(_root, ".selection-" + Guid.NewGuid().ToString("N"));
        try
        {
            using (var file = _files.OpenFile(temporary, FileAccess.ReadWrite, FileShare.None, FileMode.CreateNew))
            {
                JsonSerializer.Serialize(file, value, JsonOptions);
                file.Flush(flushToDisk: true);
            }
            if (!_files.TryPublish(temporary, destination, replace))
                throw new IOException("The archive selection changed before it could be saved.");
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    private ArchiveIdentity ReadIdentity(string source)
    {
        using var pins = _files.PinParentsAndDirectory(source);
        using var file = _files.OpenFile(Path.Combine(source, "store.id"),
            FileAccess.Read, FileShare.Read, FileMode.Open);
        Span<byte> bytes = stackalloc byte[33];
        if (file.ReadAtLeast(bytes, bytes.Length, false) != 32)
            throw new InvalidDataException("The recovery copy has an invalid archive identity.");
        return new ArchiveIdentity(Encoding.ASCII.GetString(bytes[..32]));
    }

    private void EnsureNoRestore()
    {
        if (ReadDocument<RestoreDocument>(PendingRestore) is not null)
            throw new InvalidOperationException("Resume the pending archive restore before continuing.");
    }

    private sealed record Selection(string Directory, ArchiveIdentity Identity);

    private sealed record SelectionDocument(
        [property: JsonRequired, JsonPropertyName("version")] int Version,
        [property: JsonRequired, JsonPropertyName("identity")] string Identity,
        [property: JsonRequired, JsonPropertyName("directory")] string Directory);

    private sealed record RestoreDocument(
        [property: JsonRequired] string Source, [property: JsonRequired] string Destination,
        [property: JsonRequired] string Identity);

    internal sealed class MountedArchive(IDisposable profile, MountedStorage storage) : IDisposable
    {
        internal IArchiveMetadata Metadata => storage.Metadata;
        internal ICaptureArchive Capture => storage.Metadata;
        internal IArchiveOriginals Originals => storage.Metadata;
        internal IBinaryStore BinaryStore => storage.BinaryStore;

        public void Dispose()
        {
            try { storage.Dispose(); }
            finally { profile.Dispose(); }
        }
    }

    internal sealed class MountedStorage(IDisposable paths, IArchiveMetadata metadata, IBinaryStore binaryStore) : IDisposable
    {
        internal IArchiveMetadata Metadata { get; } = metadata;
        internal IBinaryStore BinaryStore { get; } = binaryStore;

        public void Dispose()
        {
            try { Metadata.Dispose(); }
            finally { paths.Dispose(); }
        }
    }

    private sealed class ProfileLock(IDisposable paths, FileStream file) : IDisposable
    {
        public void Dispose()
        {
            try { file.Dispose(); }
            finally { paths.Dispose(); }
        }
    }

    private sealed class MountGuard(IServiceProvider services) : IHostedService
    {
        public Task StartAsync(CancellationToken cancellationToken)
        {
            services.GetRequiredService<MountedArchive>();
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
