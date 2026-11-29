using Microsoft.Data.Sqlite;
using System.Security.Cryptography;

namespace TeleVault.Worker.Storage;

internal sealed partial class SqliteArchiveDatabase
{
    public IOriginalDigestTally OpenOriginalDigestTally()
    {
        // SQLite allocates a private temporary database for an empty filename.
        var connection = new SqliteConnection("Data Source=;Pooling=False");
        try
        {
            connection.Open();
            using var initialize = connection.CreateCommand();
            initialize.CommandText = """
                PRAGMA journal_mode = OFF;
                PRAGMA synchronous = OFF;
                PRAGMA cache_size = -256;
                CREATE TABLE DigestTally (Identity BLOB NOT NULL PRIMARY KEY) WITHOUT ROWID;
                """;
            initialize.ExecuteNonQuery();
            return new SqliteOriginalDigestTally(connection);
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    private sealed class SqliteOriginalDigestTally(SqliteConnection connection) : IOriginalDigestTally
    {
        private readonly byte[] _key = RandomNumberGenerator.GetBytes(32);

        public bool Add(ReadOnlySpan<byte> sha256)
        {
            using var insert = connection.CreateCommand();
            insert.CommandText = "INSERT OR IGNORE INTO DigestTally (Identity) VALUES ($identity)";
            insert.Parameters.AddWithValue("$identity", HMACSHA256.HashData(_key, sha256));
            return insert.ExecuteNonQuery() == 1;
        }

        public void Clear()
        {
            using var clear = connection.CreateCommand();
            clear.CommandText = "DELETE FROM DigestTally";
            clear.ExecuteNonQuery();
        }

        public void Dispose()
        {
            CryptographicOperations.ZeroMemory(_key);
            connection.Dispose();
        }
    }
}
