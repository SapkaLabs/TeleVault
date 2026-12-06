using System.Text.Json;
using System.Text.Json.Serialization;

namespace TeleVault.Worker.Storage;

/// <summary>
/// The one folder that holds everything TeleVault stores: the configuration file, database, media, logs and secrets.
/// To relocate it, exit TeleVault, move the folder and start TeleVault with the new path.
/// </summary>
public sealed class DataDirectory
{
    private const string ConfigFile = "config.json";
    private const string Sqlite = "sqlite";
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = true,
    };
    private readonly object _gate = new();

    private DataDirectory(string root) => Root = root;

    /// <summary>The platform's per-user application data location.</summary>
    public static string DefaultRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TeleVault");

    public string Root { get; }
    public string Database => Path.Combine(Root, "database");
    public string Logs => Path.Combine(Root, "logs");
    public string Secrets => Path.Combine(Root, "secrets");
    internal string LockFile => Path.Combine(Root, "data.lock");

    /// <summary>Accepts a missing folder, an empty folder, or a folder that already holds TeleVault data.</summary>
    public static DataDirectory Open(string path) => Open(path, allowCreate: true);

    internal static DataDirectory OpenExisting(string path) => Open(path, allowCreate: false);

    private static DataDirectory Open(string path, bool allowCreate)
    {
        if (!Path.IsPathFullyQualified(path))
            throw new ArgumentException("Give the data folder as a full path, for example D:\\TeleVault.");

        var data = new DataDirectory(Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)));
        if (File.Exists(data.Root))
            throw new IOException($"The data folder path points to a file: {data.Root}");

        string config = Path.Combine(data.Root, ConfigFile);
        if (!File.Exists(config))
        {
            if (!allowCreate)
                throw new FileNotFoundException("This folder does not contain an initialized TeleVault archive.");
            if (Directory.Exists(data.Root) && Directory.EnumerateFileSystemEntries(data.Root).Any())
                throw new IOException(
                    $"The data folder must be empty or already hold TeleVault data: {data.Root}");

            Directory.CreateDirectory(data.Root);
            data.Write(new Config(1, Sqlite, ViewerHost: ViewerAddress.DefaultHost, ViewerPort: ViewerAddress.DefaultPort), overwrite: false);
        }

        Config current = data.Read();
        if (current.Version != 1 || current.Database != Sqlite)
            throw new InvalidDataException($"This version of TeleVault cannot use the configuration in {config}");

        if (current.ArchiveReady && current.ArchiveId is null)
            throw new InvalidDataException("The TeleVault configuration is missing its archive identity.");
        if (current.ArchiveId is not null)
            _ = new ArchiveIdentity(current.ArchiveId);
        _ = current.ReadViewerAddress();

        if (allowCreate)
        {
            Directory.CreateDirectory(data.Database);
            Directory.CreateDirectory(data.Logs);
            Directory.CreateDirectory(data.Secrets);
        }
        return data;
    }

    public string? LogLevel => Read().LogLevel;

    public void SaveLogLevel(string level) => Update(config => config with { LogLevel = level });

    internal ViewerAddress ReadViewerAddress() => Read().ReadViewerAddress();

    internal ViewerAddress SaveViewerAddress(string host, int port)
    {
        var address = ViewerAddress.Parse(host, port);
        Update(config => config with { ViewerHost = address.Host, ViewerPort = address.Port });
        return address;
    }

    internal Config Read()
    {
        lock (_gate)
        {
            try
            {
                using var file = File.OpenRead(Path.Combine(Root, ConfigFile));
                return JsonSerializer.Deserialize<Config>(file, JsonOptions)
                    ?? throw new InvalidDataException("The TeleVault configuration file is empty.");
            }
            catch (JsonException error)
            {
                throw new InvalidDataException("The TeleVault configuration file could not be read.", error);
            }
        }
    }

    internal void Update(Func<Config, Config> change)
    {
        lock (_gate)
            Write(change(Read()));
    }

    private void Write(Config config, bool overwrite = true)
    {
        string destination = Path.Combine(Root, ConfigFile);
        string temporary = Path.Combine(Root, $".config-{Guid.NewGuid():N}.tmp");
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(file, config, JsonOptions);
                file.Flush(flushToDisk: true);
            }
            File.Move(temporary, destination, overwrite);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    /// <param name="Database">The database type. Only SQLite exists today.</param>
    /// <param name="ArchiveId">Ties the database, media and secrets in this folder together.</param>
    /// <param name="ArchiveReady">False until the database has been created once. Prevents silently recreating a lost database.</param>
    internal sealed record Config(int Version, string Database, string? ArchiveId = null, bool ArchiveReady = false,
        string? LogLevel = null, string? ViewerHost = null, int? ViewerPort = null)
    {
        internal ViewerAddress ReadViewerAddress() =>
            ViewerAddress.Parse(ViewerHost ?? ViewerAddress.DefaultHost, ViewerPort ?? ViewerAddress.DefaultPort);
    }
}
