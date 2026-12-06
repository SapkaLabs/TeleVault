using TeleVault.Application;
using TeleVault.Platform;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using TeleVault.Worker.Browser;
using TeleVault.Worker.Assistant;
using TeleVault.Worker.Telegram;

namespace TeleVault.Worker.Storage;

/// <summary>Opens the database, media store and secrets of one data directory and composes the worker around them.</summary>
public sealed class LocalArchive
{
    private readonly DataDirectory _data;
    private readonly ISecretProtector _protector;
    private readonly IArchiveFiles _files;
    private readonly IArchiveMetadataProvider _metadata;

    public LocalArchive(DataDirectory data, ISecretProtector protector, IArchiveFiles files, IArchiveWriterLease writerLease)
    {
        _data = data;
        _protector = protector;
        _files = files;
        _metadata = new SqliteArchiveProvider(writerLease);
    }

    public LocalArchive(string dataDirectory, ISecretProtector protector, IArchiveFiles files, IArchiveWriterLease writerLease)
        : this(DataDirectory.Open(dataDirectory), protector, files, writerLease)
    {
    }

    public void RegisterArchive(IServiceCollection services)
    {
        services.AddSingleton(_ => Open());
        services.AddSingleton(provider => new WTelegramLibraryLog(provider.GetService<WorkerDiagnostics>()));
        services.AddSingleton(provider =>
        {
            var metadata = provider.GetRequiredService<MountedArchive>().Metadata;
            return new ProtectedTelegramRegistration(_data.Secrets, metadata.Identity, metadata.ReadTelegramRegistration,
                metadata.TrySaveTelegramRegistration, _protector, _files);
        });
        services.AddHostedService<MountGuard>();
        services.AddHostedService(provider =>
        {
            var mounted = provider.GetRequiredService<MountedArchive>();
            return new RetiredOriginalMaintenance(new(mounted.Metadata, mounted.BinaryStore));
        });
        services.AddSingleton(_ => new CaptureLiveness(TimeProvider.System));
        services.AddSingleton(provider => new DownloadService(provider.GetRequiredService<MountedArchive>().Metadata,
            TimeProvider.System, new RecentMediaDownloads(TimeProvider.System)));
        services.AddHostedService(provider => provider.GetRequiredService<DownloadService>());
        services.AddSingleton(provider =>
        {
            var mounted = provider.GetRequiredService<MountedArchive>();
            return new MediaProcessingService(mounted.Metadata, mounted.BinaryStore, TimeProvider.System);
        });
        services.AddSingleton(provider =>
        {
            var archive = provider.GetRequiredService<MountedArchive>();
            return new PreparedChatExports(new ChatExportWriter(archive.Metadata,
                originals: new OriginalOperations(archive.Metadata, archive.BinaryStore)), _data.Root);
        });
        services.AddSingleton(provider =>
        {
            var archive = provider.GetRequiredService<MountedArchive>();
            return new OriginalConsolidation(archive.Metadata, archive.BinaryStore,
                provider.GetRequiredService<MediaProcessingService>(), provider.GetRequiredService<PreparedChatExports>());
        });
        services.AddHostedService(provider => new StartupOriginalConsolidation(
            provider.GetRequiredService<MountedArchive>().Metadata, provider.GetRequiredService<OriginalConsolidation>()));
        services.AddSingleton(provider =>
        {
            var mounted = provider.GetRequiredService<MountedArchive>();
            var metadata = mounted.Metadata;
            var diagnostics = provider.GetService<WorkerDiagnostics>();
            provider.GetRequiredService<WTelegramLibraryLog>();
            var registrations = provider.GetRequiredService<ProtectedTelegramRegistration>();
            ProtectedTelegramSession SessionFor(TelegramSessionOwner owner) =>
                new(_data.Secrets, owner, metadata.IsTelegramSessionCurrent, _protector, _files);
            return new TelegramAccounts(metadata,
                (owner, requireExistingSession) =>
                {
                    var registration = registrations.Read(owner.Account.WorkspaceId, owner.RegistrationRevision)
                        ?? throw new FileNotFoundException("The protected Telegram registration is unavailable.");
                    return new WTelegramAccountClient(registration, SessionFor(owner), requireExistingSession, diagnostics);
                },
                owner => SessionFor(owner).DeleteRevokedSession(),
                new ArchiveMediaDownloader(metadata, mounted.BinaryStore, diagnostics,
                    downloadService: provider.GetRequiredService<DownloadService>()), diagnostics,
                provider.GetRequiredService<CaptureLiveness>());
        });
        services.AddHostedService(provider => provider.GetRequiredService<TelegramAccounts>());
    }

    public void RegisterBrowser(IServiceCollection services, string assetDirectory, IArchiveDesktopShell? shell = null)
    {
        services.AddHostedService(provider => new BrowserReplayMaintenance(provider.GetRequiredService<MountedArchive>().Metadata));
        services.AddHostedService(provider => new ArchiveRetentionMaintenance(provider.GetRequiredService<MountedArchive>().Metadata));
        services.AddSingleton(provider => new ArchiveConnections(provider.GetRequiredService<MountedArchive>().Metadata));
        services.AddSingleton(provider => new ArchiveTopics(provider.GetRequiredService<MountedArchive>().Metadata,
            provider.GetRequiredService<ArchiveConnections>()));
        services.AddSingleton(provider =>
        {
            var archive = provider.GetRequiredService<MountedArchive>();
            string version = typeof(ArchiveWorkerHost).Assembly.GetName().Version!.ToString(3);
            return new ReaderOperations(archive.Metadata, archive.BinaryStore, version, _data.Root,
                captureLiveness: provider.GetRequiredService<CaptureLiveness>(),
                downloadService: provider.GetRequiredService<DownloadService>(),
                mediaProcessing: provider.GetRequiredService<MediaProcessingService>());
        });
        services.AddSingleton(provider =>
        {
            var archive = provider.GetRequiredService<MountedArchive>();
            var api = new TelegramOperations(archive.Metadata, provider.GetRequiredService<ProtectedTelegramRegistration>(),
                provider.GetRequiredService<TelegramAccounts>());
            var reader = provider.GetRequiredService<ReaderOperations>();
            var work = new WorkOperations(archive.Metadata, archive.BinaryStore);
            var originals = new OriginalOperations(archive.Metadata, archive.BinaryStore);
            var localFiles = shell is null ? null : new DesktopOriginals(originals, shell);
            var repair = new OriginalRepairOperations(archive.Metadata, archive.BinaryStore);
            var recovery = new DetailRecoveryOperations(archive.Metadata);
            var exports = provider.GetRequiredService<PreparedChatExports>();
            var consolidation = provider.GetRequiredService<OriginalConsolidation>();
            return new BrowserWorker(assetDirectory, (app, access) =>
            {
                app.MapLocalReaders(access, new LocalReaders(archive.Metadata, access, TimeProvider.System));
                app.MapArchiveConnections(access, provider.GetRequiredService<ArchiveConnections>(), archive.Metadata.Identity.Value);
                app.MapArchiveTopics(access, provider.GetRequiredService<ArchiveTopics>());
                app.MapTelegramBrowser(access, api, new CapturePolicyOperations(archive.Metadata),
                    new ArchiveErasure(archive.Metadata, archive.BinaryStore, exports, provider.GetRequiredService<ArchiveConnections>()));
                app.MapArchiveWork(access, work);
                app.MapOriginalConsolidation(access, consolidation);
                app.MapArchiveReader(access, reader, localFiles, repair, recovery);
                app.MapArchiveChatExports(access, exports);
                app.MapOwnMessagePreview(access, new OwnMessagePreviewOperations(archive.Metadata, archive.BinaryStore,
                    provider.GetRequiredService<TelegramAccounts>(), provider.GetService<TimeProvider>() ?? TimeProvider.System));
                app.MapOwnMessageCleanup(access, provider.GetRequiredService<TelegramAccounts>());
                new ArchiveMediaEndpoint(originals, access).Map(app);
                new BrowserEventStream(reader, access).Map(app);
            }, archive.Metadata.ReadWorkspaceAccess, access => new LocalAdministrator(archive.Metadata, access, TimeProvider.System),
                () => ViewerOriginFor(archive.Metadata.Identity).Read());
        });
        services.AddHostedService(provider => provider.GetRequiredService<BrowserWorker>());
        services.AddHostedService(provider =>
        {
            var mounted = provider.GetRequiredService<MountedArchive>();
            var archive = mounted.Metadata;
            var connections = provider.GetRequiredService<ArchiveConnections>();
            var reader = new AssistantArchiveReader(provider.GetRequiredService<ReaderOperations>(), archive);
            var browser = provider.GetRequiredService<BrowserWorker>();
            var topics = provider.GetRequiredService<ArchiveTopics>();
            var originals = new OriginalOperations(archive, mounted.BinaryStore);
            return new ArchiveMcpTransport(archive.Identity.Value,
                () => new ArchiveMcpSession(connections, reader, () => browser.ViewerOrigin, topics, originals));
        });
    }

    internal void EnableViewerInstallation(Action<X509Certificate2> trust)
    {
        if (_data.Read() is not { ArchiveReady: true, ArchiveId: { } id })
            throw new InvalidOperationException("Start TeleVault once before setting up browser installation.");
        ViewerOriginFor(new ArchiveIdentity(id)).Enroll(trust);
    }

    private ViewerOriginStore ViewerOriginFor(ArchiveIdentity identity) => new(_data.Secrets, identity, _protector, _files, TimeProvider.System);

    internal MountedArchive Open()
    {
        var held = Acquire();
        try
        {
            var config = _data.Read();
            if (config.ArchiveId is null)
            {
                // Saved before anything is created, so an interrupted first start resumes with the same identity.
                config = config with { ArchiveId = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16)) };
                _data.Update(current => current with { ArchiveId = config.ArchiveId });
            }

            var storage = OpenStorage(new ArchiveIdentity(config.ArchiveId), create: !config.ArchiveReady);
            try
            {
                if (!config.ArchiveReady)
                    _data.Update(current => current with { ArchiveReady = true });
                return new MountedArchive(held, storage);
            }
            catch
            {
                storage.Dispose();
                throw;
            }
        }
        catch
        {
            held.Dispose();
            throw;
        }
    }

    internal MountedArchive OpenExisting()
    {
        var held = Acquire();
        try
        {
            var config = _data.Read();
            if (config.ArchiveId is null || !config.ArchiveReady)
                throw new FileNotFoundException("This folder does not contain an initialized TeleVault archive.");
            return new MountedArchive(held, OpenStorage(new(config.ArchiveId), create: false));
        }
        catch
        {
            held.Dispose();
            throw;
        }
    }

    private MountedStorage OpenStorage(ArchiveIdentity identity, bool create)
    {
        var pins = _files.PinFolder(_data.Root, create: false);
        try
        {
            var metadata = _metadata.Open(_data.Database, identity, create);
            try
            {
                new NativeExportRecovery(_data.Secrets, identity, _protector, _files).Recover();
                bool initializeMedia = !metadata.IsMediaStoreInitialized();
                var media = LocalMediaStore.Open(_data.Root, identity, create: initializeMedia, _files);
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

    private FileStream Acquire()
    {
        var file = _files.OpenFile(_data.LockFile, FileAccess.ReadWrite, FileShare.ReadWrite, FileMode.OpenOrCreate);
        try
        {
            _files.Lock(file);
            return file;
        }
        catch
        {
            file.Dispose();
            throw new IOException("Another TeleVault is already using this data folder.");
        }
    }

    internal sealed class MountedArchive(IDisposable dataLock, MountedStorage storage) : IDisposable
    {
        internal IArchiveMetadata Metadata => storage.Metadata;
        internal ICaptureArchive Capture => storage.Metadata;
        internal IArchiveOriginals Originals => storage.Metadata;
        internal IBinaryStore BinaryStore => storage.BinaryStore;

        public void Dispose()
        {
            try { storage.Dispose(); }
            finally { dataLock.Dispose(); }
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
