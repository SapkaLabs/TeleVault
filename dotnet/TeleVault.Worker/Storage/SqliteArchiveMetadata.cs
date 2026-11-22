using TeleVault.Platform;
using System.Reflection;
using Microsoft.Data.Sqlite;

namespace TeleVault.Worker.Storage;

/// <summary>Owns the SQLite writer connection and archive writer lock.</summary>
internal sealed partial class SqliteArchiveMetadata : ICaptureArchive, IArchiveOriginals, IDisposable
{
    private const long ApplicationId = 0x54454c56;
    private const long LatestSchema = 7;
    private readonly object _writes = new();
    private readonly SqliteConnection _writer;
    private readonly FileStream _writerLock;
    private readonly IDisposable? _identityLease;

    private SqliteArchiveMetadata(SqliteConnection writer, FileStream writerLock, IDisposable? identityLease, ArchiveIdentity identity)
    {
        _writer = writer;
        _writerLock = writerLock;
        _identityLease = identityLease;
        Identity = identity;
    }

    internal ArchiveIdentity Identity { get; }

    internal static SqliteArchiveMetadata Open(string directory, ArchiveIdentity identity, bool create,
        IArchiveWriterLease? lease = null)
    {
        if (OperatingSystem.IsMacOS())
            throw new PlatformNotSupportedException("The local SQLite adapter needs an archive writer lock.");

        string root = Path.GetFullPath(directory);
        EnsureSafeDirectory(root);
        string database = Path.Combine(root, "archive.sqlite3");
        string marker = Path.Combine(root, "store.id");
        string lockPath = Path.Combine(root, "writer.lock");

        ValidateRegularFile(lockPath);
        bool databaseExists = ValidateRegularFile(database);
        bool markerExists = ValidateRegularFile(marker);
        ValidateLocation(identity, create, databaseExists, markerExists, marker);

        var identityLease = lease?.Acquire(identity);
        FileStream? writerLock = null;
        try
        {
            if (databaseExists)
            {
                using var snapshot = OpenConnection(database, SqliteOpenMode.ReadOnly, immutable: !ValidateSidecars(database));
                ReadSchema(snapshot, identity, allowEmpty: create && markerExists);
            }

            writerLock = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.ReadWrite);
            writerLock.Lock(0, 1);
            return OpenUnderLock(database, marker, identity, create, writerLock, identityLease);
        }
        catch
        {
            ReleaseLocks(writerLock, identityLease);
            throw;
        }
    }

    internal bool IsMediaStoreInitialized() =>
        (long)Scalar(_writer, "SELECT EXISTS(SELECT 1 FROM media_store_state WHERE id = 1)") == 1;

    internal void MarkMediaStoreInitialized()
    {
        using var command = _writer.CreateCommand();
        command.CommandText = "INSERT INTO media_store_state (id) VALUES (1) ON CONFLICT(id) DO NOTHING";
        command.ExecuteNonQuery();
    }

    internal SqliteRuntime ReadRuntime()
    {
        lock (_writes)
        {
            using var command = _writer.CreateCommand();
            command.CommandText = "PRAGMA compile_options";
            var compileOptions = ReadRows(command, row => row.GetString(0));
            return new SqliteRuntime(
                (string)Scalar(_writer, "SELECT sqlite_version()"),
                (string)Scalar(_writer, "PRAGMA journal_mode"),
                (long)Scalar(_writer, "PRAGMA synchronous"),
                (long)Scalar(_writer, "PRAGMA foreign_keys") == 1,
                (long)Scalar(_writer, "SELECT sqlite_compileoption_used('ENABLE_FTS5')") == 1, compileOptions);
        }
    }

    private static SqliteArchiveMetadata OpenUnderLock(
        string database, string marker, ArchiveIdentity identity, bool create, FileStream writerLock, IDisposable? identityLease)
    {
        ValidateSidecars(database);
        bool databaseExists = ValidateRegularFile(database);
        bool markerExists = ValidateRegularFile(marker);
        ValidateLocation(identity, create, databaseExists, markerExists, marker);
        if (create && !markerExists)
            WriteIdentity(marker, identity);

        SqliteOpenMode mode = create ? SqliteOpenMode.ReadWriteCreate : SqliteOpenMode.ReadWrite;
        var writer = OpenConnection(database, mode);
        try
        {
            long version = ReadSchema(writer, identity, allowEmpty: create);
            ConfigureWriter(writer);
            if (version < LatestSchema)
                Migrate(writer, identity, version);

            return new SqliteArchiveMetadata(writer, writerLock, identityLease, identity);
        }
        catch
        {
            writer.Dispose();
            throw;
        }
    }

    private static void ValidateLocation(
        ArchiveIdentity identity, bool create, bool databaseExists, bool markerExists, string marker)
    {
        if ((databaseExists || !create) && !markerExists ||
            !create && !databaseExists ||
            markerExists && ReadIdentity(marker) != identity)
            throw new InvalidDataException("The selected archive does not match the expected store.");
    }

    private static void Migrate(SqliteConnection connection, ArchiveIdentity identity, long previous)
    {
        using var transaction = connection.BeginTransaction(deferred: false);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;

        if (previous == 0)
        {
            ApplySchema(command, "schema");
            command.CommandText = "INSERT INTO store_identity VALUES ($identity)";
            command.Parameters.AddWithValue("$identity", identity.Value);
            command.ExecuteNonQuery();
            command.Parameters.Clear();
            command.CommandText = $"PRAGMA application_id = {ApplicationId}";
            command.ExecuteNonQuery();
        }

        if (previous < 2)
            ApplySchema(command, "authorization");
        if (previous < 3)
        {
            ApplySchema(command, "events");
            ApplySchema(command, "work");
        }
        if (previous < 4)
            ApplySchema(command, "policy");
        if (previous < 5)
            ApplySchema(command, "capture");
        if (previous < 6)
            ApplySchema(command, "media");
        ApplySchema(command, "reader");

        command.CommandText = $"PRAGMA user_version = {LatestSchema}";
        command.ExecuteNonQuery();
        transaction.Commit();
    }

    private static void ApplySchema(SqliteCommand command, string name)
    {
        Assembly assembly = typeof(SqliteArchiveMetadata).Assembly;
        using Stream script = assembly.GetManifestResourceStream($"TeleVault.ArchiveSchema.{name}.sql")
            ?? throw new InvalidOperationException($"Missing embedded SQLite schema {name}.");
        using var reader = new StreamReader(script);
        command.CommandText = reader.ReadToEnd();
        command.ExecuteNonQuery();
    }

    private static void ConfigureWriter(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            PRAGMA foreign_keys = ON;
            PRAGMA synchronous = FULL;
            CREATE VIRTUAL TABLE temp.fts5_check USING fts5(body);
            DROP TABLE temp.fts5_check;
            """;
        command.ExecuteNonQuery();

        if ((string)Scalar(connection, "PRAGMA journal_mode = WAL") != "wal" ||
            (long)Scalar(connection, "PRAGMA synchronous") != 2 ||
            (long)Scalar(connection, "PRAGMA foreign_keys") != 1)
            throw new IOException("The required SQLite writer settings are unavailable.");
    }

    private static long ReadSchema(SqliteConnection connection, ArchiveIdentity identity, bool allowEmpty)
    {
        long application = (long)Scalar(connection, "PRAGMA application_id");
        long version = (long)Scalar(connection, "PRAGMA user_version");

        if (application == ApplicationId && version is >= 1 and <= LatestSchema &&
            (string)Scalar(connection, "SELECT id FROM store_identity") == identity.Value)
            return version;

        if (allowEmpty && application == 0 && version == 0 &&
            (long)Scalar(connection, "SELECT count(*) FROM sqlite_schema") == 0)
            return 0;

        throw new InvalidDataException("The archive schema or identity is incompatible.");
    }

    private static SqliteConnection OpenConnection(string database, SqliteOpenMode mode, bool immutable = false)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = immutable ? new Uri(database).AbsoluteUri + "?immutable=1" : database,
            Mode = mode,
            Cache = SqliteCacheMode.Private,
            DefaultTimeout = 2,
            Pooling = false,
        }.ToString());
        try
        {
            connection.Open();
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    private static bool ValidateSidecars(string database)
    {
        ValidateRegularFile(database + "-shm");
        return ValidateRegularFile(database + "-wal");
    }

    private static bool ValidateRegularFile(string path)
    {
        try
        {
            FileAttributes attributes = File.GetAttributes(path);
            if ((attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
                throw new IOException("Archive files must be regular files.");
            return true;
        }
        catch (FileNotFoundException)
        {
            return false;
        }
    }

    private static void EnsureSafeDirectory(string path)
    {
        for (DirectoryInfo? directory = new(path); directory is not null; directory = directory.Parent)
        {
            FileAttributes attributes = File.GetAttributes(directory.FullName);
            if ((attributes & FileAttributes.Directory) == 0 || (attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("The archive directory path contains an unsupported entry.");
        }
    }

    private static ArchiveIdentity ReadIdentity(string marker)
    {
        using var markerFile = new FileStream(marker, FileMode.Open, FileAccess.Read, FileShare.Read);
        Span<byte> buffer = stackalloc byte[33];
        int length = markerFile.ReadAtLeast(buffer, buffer.Length, false);
        if (length != 32)
            throw new InvalidDataException("The archive marker is invalid.");

        return new ArchiveIdentity(System.Text.Encoding.ASCII.GetString(buffer[..length]));
    }

    private static void WriteIdentity(string marker, ArchiveIdentity identity)
    {
        using var markerFile = new FileStream(marker, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        markerFile.Write(System.Text.Encoding.ASCII.GetBytes(identity.Value));
        markerFile.Flush(flushToDisk: true);
    }

    private static object Scalar(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar() ?? throw new InvalidDataException("Missing archive metadata.");
    }

    public void Dispose()
    {
        try
        {
            _writer.Dispose();
        }
        finally
        {
            ReleaseLocks(_writerLock, _identityLease);
        }
    }

    private static void ReleaseLocks(FileStream? writerLock, IDisposable? identityLease)
    {
        try
        {
            writerLock?.Dispose();
        }
        finally
        {
            identityLease?.Dispose();
        }
    }

    internal sealed record SqliteRuntime(string Version, string JournalMode, long Synchronous, bool ForeignKeys, bool Fts5,
        IReadOnlyList<string> CompileOptions);
}
