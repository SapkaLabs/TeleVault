using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using System.Runtime.ExceptionServices;
using TeleVault.Data;
using TeleVault.Platform;

namespace TeleVault.Worker.Storage;

internal sealed partial class SqliteArchiveDatabase : IArchiveDatabase
{
    internal const int ApplicationId = 0x54564145;
    internal const int SchemaVersion = 30;
    private readonly object _writes = new();
    private readonly object _reads = new();
    private readonly SemaphoreSlim _viewerSlots = new(4, 4);
    private long _commitRevision;
    private long _downloadCommitRevision;
    private readonly SqliteConnection _writer;
    private SqliteConnection? _reader;
    private readonly FileStream _fileLease;
    private readonly IDisposable? _identityLease;

    private SqliteArchiveDatabase(SqliteConnection writer, FileStream fileLease, IDisposable? identityLease)
    {
        _writer = writer;
        _fileLease = fileLease;
        _identityLease = identityLease;
    }

    internal static IArchiveMetadata Open(string directory, ArchiveIdentity identity, bool create, IArchiveWriterLease? lease = null,
        TimeProvider? captureClock = null) => new ArchiveOperations(Mount(directory, identity, create, lease), identity, captureClock);

    internal static SqliteArchiveDatabase Mount(string directory, ArchiveIdentity identity, bool create, IArchiveWriterLease? lease = null)
    {
        if (OperatingSystem.IsMacOS())
            throw new PlatformNotSupportedException("The local SQLite adapter needs an archive writer lock.");

        string root = Path.GetFullPath(directory);
        EnsureSafeDirectory(root);
        string database = Path.Combine(root, "archive.sqlite3");
        string marker = Path.Combine(root, "store.id");
        string lockPath = Path.Combine(root, "writer.lock");
        ValidateRegularFile(lockPath);
        ValidateBeforeWrite(database, marker, identity, create);

        IDisposable? identityLease = lease?.Acquire(identity);
        FileStream? fileLease = null;
        SqliteConnection? writer = null;
        try
        {
            fileLease = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.ReadWrite);
            fileLease.Lock(0, 1);
            bool initialize = ValidateBeforeWrite(database, marker, identity, create);

            if (!ValidateRegularFile(marker))
                WriteIdentity(marker, identity);
            writer = OpenConnection(database, create ? SqliteOpenMode.ReadWriteCreate : SqliteOpenMode.ReadWrite);
            ConfigureWriter(writer);
            if (initialize)
            {
                using var db = Context(writer);
                // The archive lease excludes other app migrators. Release a lock left by a process that stopped mid-migration.
                db.Database.ExecuteSqlRaw("DROP TABLE IF EXISTS __EFMigrationsLock");
                db.Database.Migrate();
                if (!db.Set<ArchiveStore>().Any())
                {
                    using var bootstrap = db.Database.BeginTransaction();
                    db.Add(new ArchiveStore { Identity = identity });
                    db.Set<BrowserStream>().Single().Epoch = new(Guid.NewGuid());
                    db.SaveChanges();
                    bootstrap.Commit();
                }
            }
            return new SqliteArchiveDatabase(writer, fileLease, identityLease);
        }
        catch
        {
            writer?.Dispose();
            ReleaseLocks(fileLease, identityLease);
            throw;
        }
    }

    private static bool ValidateBeforeWrite(string database, string marker, ArchiveIdentity identity, bool create)
    {
        bool exists = ValidateRegularFile(database);
        bool marked = ValidateRegularFile(marker);
        if ((marked && ReadIdentity(marker) != identity) || !create && (!marked || !exists))
            throw Incompatible();
        if (!exists)
            return true;

        using var read = OpenConnection(database, SqliteOpenMode.ReadOnly, immutable: !ValidateSidecars(database));
        return NeedsInitialization(read, identity, create, marked);
    }

    private static bool NeedsInitialization(SqliteConnection connection, ArchiveIdentity identity, bool create, bool marked)
    {
        var (application, version) = Header(connection);
        if (create && application == 0 && version == 0 && (long)Scalar(connection,
            "SELECT COUNT(*) FROM sqlite_schema WHERE tbl_name NOT IN ('__EFMigrationsHistory','__EFMigrationsLock')") == 0)
        {
            if ((long)Scalar(connection, "SELECT COUNT(*) FROM sqlite_schema WHERE name = '__EFMigrationsHistory'") == 0)
                return true;
            using var empty = Context(connection);
            if (!empty.Database.GetAppliedMigrations().Any())
                return true;
        }

        if (application != ApplicationId || version is < 1 or > SchemaVersion)
            throw Incompatible();

        using var db = Context(connection);
        var applied = db.Database.GetAppliedMigrations().ToArray();
        var known = db.Database.GetMigrations().ToArray();
        if (applied.Length != version || !known.Take(applied.Length).SequenceEqual(applied))
            throw Incompatible();
        var store = db.Set<ArchiveStore>().AsNoTracking().SingleOrDefault();
        if (store is null && create)
            return true;
        if (!marked || store?.Identity != identity)
            throw Incompatible();
        return applied.Length < known.Length;
    }

    private static InvalidDataException Incompatible() =>
        new("The selected database has an incompatible archive schema or identity.");

    private static (long, long) Header(SqliteConnection connection) =>
        ((long)Scalar(connection, "PRAGMA application_id"), (long)Scalar(connection, "PRAGMA user_version"));

    internal static ArchiveDbContext Context(SqliteConnection connection, bool readOnly = false) =>
        new(new DbContextOptionsBuilder<ArchiveDbContext>().UseSqlite(connection,
                sqlite => sqlite.MigrationsAssembly(typeof(SqliteArchiveDatabase).Assembly.FullName))
            .UseQueryTrackingBehavior(readOnly ? QueryTrackingBehavior.NoTracking : QueryTrackingBehavior.TrackAll).Options);

    public T Read<T>(Func<ArchiveDbContext, T> operation)
    {
        lock (_reads)
        {
            _reader ??= OpenConnection(_writer.DataSource, SqliteOpenMode.ReadOnly);
            using var snapshot = _reader.BeginTransaction(deferred: true);
            using var db = Context(_reader, readOnly: true);
            db.Database.UseTransaction(snapshot);
            return operation(db);
        }
    }

    public long CommitRevision => Volatile.Read(ref _commitRevision);
    public long DownloadCommitRevision => Volatile.Read(ref _downloadCommitRevision);

    public T ReadViewer<T>(Func<ArchiveDbContext, T> operation, CancellationToken cancellation)
    {
        if (!_viewerSlots.Wait(0, cancellation))
            throw new ArchiveQueryBusyException();
        try { return ReadSnapshot(operation, cancellation); }
        finally { _viewerSlots.Release(); }
    }

    public T ReadSnapshot<T>(Func<ArchiveDbContext, T> operation) => ReadSnapshot(operation, CancellationToken.None);

    private T ReadSnapshot<T>(Func<ArchiveDbContext, T> operation, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        using var reader = OpenConnection(_writer.DataSource, SqliteOpenMode.ReadOnly);
        using var snapshot = reader.BeginTransaction(deferred: true);
        using var db = Context(reader, readOnly: true);
        db.Database.UseTransaction(snapshot);
        if (cancellation.CanBeCanceled)
            SQLitePCL.raw.sqlite3_progress_handler(reader.Handle!, 2_000,
                static state => ((CancellationToken)state).IsCancellationRequested ? 1 : 0, cancellation);
        try
        {
            var result = operation(db);
            cancellation.ThrowIfCancellationRequested();
            return result;
        }
        catch (SqliteException error) when (error.SqliteErrorCode == 9 && cancellation.IsCancellationRequested)
        {
            throw new OperationCanceledException("The archive read was canceled.", error, cancellation);
        }
        finally
        {
            if (cancellation.CanBeCanceled)
                SQLitePCL.raw.sqlite3_progress_handler(reader.Handle!, 0, null, null);
        }
    }

    public T Write<T>(Func<ArchiveDbContext, T> operation, Action<T>? committed = null)
    {
        lock (_writes)
        {
            try
            {
                using var transaction = _writer.BeginTransaction(deferred: false);
                using var db = Context(_writer);
                db.Database.UseTransaction(transaction);
                db.Database.AutoSavepointsEnabled = false;
                var result = operation(db);
                bool downloadChanged = db.ChangeTracker.Entries().Any(entry =>
                    entry.State == EntityState.Added && entry.Entity is TelegramAccount or BrowserNotification { Resource: ArchiveResource.Work } ||
                    entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted &&
                        entry.Entity is MediaAcquisition or ArchiveJob { Kind: ArchiveJobKind.Media });
                bool changed = db.SaveChanges() != 0;
                // An odd revision spans the commit, so a concurrent cache cannot publish under the old revision.
                if (changed)
                    Interlocked.Increment(ref _commitRevision);
                try { transaction.Commit(); }
                finally
                {
                    if (changed)
                        Interlocked.Increment(ref _commitRevision);
                }
                if (downloadChanged)
                    Interlocked.Increment(ref _downloadCommitRevision);
                committed?.Invoke(result);
                return result;
            }
            catch (DbUpdateException error) when (error.InnerException is SqliteException sqlite)
            {
                // The worker classifies and recovers from provider database errors through DbException.
                ExceptionDispatchInfo.Throw(sqlite);
                throw;
            }
        }
    }

    public SqliteRuntime ReadRuntime()
    {
        lock (_writes)
        {
            using var command = _writer.CreateCommand();
            command.CommandText = "PRAGMA compile_options";
            var options = new List<string>();
            using (var rows = command.ExecuteReader())
                while (rows.Read())
                    options.Add(rows.GetString(0));
            return new((string)Scalar(_writer, "SELECT sqlite_version()"),
                (string)Scalar(_writer, "PRAGMA journal_mode"), (long)Scalar(_writer, "PRAGMA synchronous"),
                (long)Scalar(_writer, "PRAGMA foreign_keys") == 1,
                (long)Scalar(_writer, "SELECT sqlite_compileoption_used('ENABLE_FTS5')") == 1, options);
        }
    }

    public void Dispose()
    {
        lock (_writes)
        lock (_reads)
        {
            try
            {
                _reader?.Dispose();
                _writer.Dispose();
            }
            finally { ReleaseLocks(_fileLease, _identityLease); }
        }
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

    private static SqliteConnection OpenConnection(string database, SqliteOpenMode mode, bool immutable = false)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = immutable ? new Uri(database).AbsoluteUri + "?immutable=1" : database,
            Mode = mode,
            Cache = SqliteCacheMode.Private,
            DefaultTimeout = 2,
            ForeignKeys = true,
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

}
