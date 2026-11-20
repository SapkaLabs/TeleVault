using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;
using TL;
using WTelegram;

const BindingFlags InstanceFields = BindingFlags.Instance | BindingFlags.NonPublic;
const int InterruptedExitCode = 31;
DateTime day = new(2026, 1, 10, 0, 0, 0, DateTimeKind.Utc);
Helpers.Log = (_, _) => { };

if (args is ["before" or "after", string database])
{
    CommitEdits(database, 2, 10, interrupt: args[0]);
    throw new InvalidOperationException("Expected an intentional process exit.");
}
if (args is ["session", string session])
{
    await using var reopened = OpenClient(ReadSession(session, "workspace|account|4|2"), _ => throw new IOException());
    object vendorSession = GetVendorSession(reopened);
    var dataCenters = (System.Collections.IDictionary)vendorSession.GetType().GetField("DCSessions")!.GetValue(vendorSession)!;
    object dataCenter = dataCenters[2]!;
    byte[] authKey = (byte[])dataCenter.GetType().GetField("AuthKey")!.GetValue(dataCenter)!;
    Check(authKey.Length == 256 && authKey[0] == 42, "Synthetic authorization material did not survive reopen.");
    return;
}

string root = Directory.CreateTempSubdirectory("TeleVault-telegram-fixture-").FullName;
try
{
    await TestUpdateManagerAsync();
    await TestSessionAsync(Path.Combine(root, "protected.session"));
    await TestCommitAsync(Path.Combine(root, "archive.db"));
    TestMediaRenewal();
}
finally
{
    Directory.Delete(root, recursive: true);
}

async Task TestUpdateManagerAsync()
{
    await using var client = OpenClient(null, _ => throw new IOException());
    int calls = 0;
    var states = new Dictionary<long, UpdateManager.MBoxState>
    {
        [0] = new() { pts = 10 },
        [-1] = new(),
        [-2] = new() { access_hash = day.Ticks },
    };
    var manager = client.WithUpdateManager(_ =>
    {
        calls++;
        throw new IOException("Synthetic archive commit refused");
    }, states);
    manager.Log = null;

    // Inject a synthetic inbound TL object into the library's real event.
    // The private event raiser is a test seam only. Production uses the public OnUpdates event.
    var receive = (Func<UpdatesBase, Task>)typeof(Client).GetField("OnUpdates", InstanceFields)!.GetValue(client)!;
    var inbound = new Updates { updates = [Edit(11, "revision a"), Edit(12, "revision b")], users = [], chats = [], date = day };
    await receive(inbound);
    Check(calls == 2 && manager.State[0].pts == 12, "UpdateManager did not expose the expected precommit advancement.");
    await receive(inbound);
    Check(calls == 2, "UpdateManager did not suppress replay after its callback failed.");

    Console.WriteLine("UpdateManager rejected as archive cursor: failed callbacks advanced its cursor and suppressed replay.");
}

async Task TestSessionAsync(string path)
{
    const string owner = "workspace|account|4|2";
    bool saved = false;
    bool writeFailed = false;
    await using (var client = OpenClient(null, bytes =>
    {
        WriteSession(path, owner, bytes);
        saved = true;
    }))
    {
        // Populate the package serializer with a synthetic session key without running sign-in.
        object vendorSession = GetVendorSession(client);
        var dataCenters = (System.Collections.IDictionary)vendorSession.GetType().GetField("DCSessions")!.GetValue(vendorSession)!;
        Type dcType = vendorSession.GetType().GetNestedType("DCSession", BindingFlags.Public | BindingFlags.NonPublic)!;
        object dataCenter = Activator.CreateInstance(dcType, nonPublic: true)!;
        var fakeAuthorization = new byte[256];
        fakeAuthorization[0] = 42;
        dcType.GetField("AuthKey")!.SetValue(dataCenter, fakeAuthorization);
        dataCenters.Add(2, dataCenter);
        ForceSessionSave(client);
    }
    Check(saved, "The WTelegram session callback did not receive package output.");
    await RunChildAsync(0, "session", path);

    try
    {
        ReadSession(path, "workspace|wrong-account|4|2");
        throw new InvalidOperationException("Protected session admitted a different account.");
    }
    catch (CryptographicException) { }

    await using (var failing = OpenClient(null, _ =>
    {
        writeFailed = true;
        throw new IOException("Synthetic denied session write");
    }))
    {
        ForceSessionSave(failing);
    }
    Check(writeFailed, "Expected a failed session save attempt.");
    Console.WriteLine("DPAPI-protected WTelegram session bytes reopened in a fresh process. Wrong account rejected.");
    Console.WriteLine("WTelegram swallows save exceptions; the adapter must independently surface write failure.");
}

async Task TestCommitAsync(string path)
{
    using (var connection = OpenDatabase(path))
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE capture (generation INT NOT NULL, pts INT NOT NULL);
            INSERT INTO capture VALUES (2, 10);
            CREATE TABLE observation (pts INT PRIMARY KEY, text TEXT NOT NULL);
            """;
        command.ExecuteNonQuery();
    }

    await RunChildAsync(InterruptedExitCode, "before", path);
    Check(ReadArchive(path) == (10, 0), "A pre-commit interruption changed durable state.");
    Check(!CommitEdits(path, 1, 10), "A stale generation wrote to the archive.");
    Check(!CommitEdits(path, 2, 8), "A noncontiguous capture range advanced the archive.");
    await RunChildAsync(InterruptedExitCode, "after", path);
    Check(ReadArchive(path) == (13, 3), "A post-commit interruption lost accepted revisions or position.");
    Check(!CommitEdits(path, 2, 10), "Replay created duplicate revisions.");
    Check(ReadArchive(path) == (13, 3), "Replay altered the position or collapsed repeated text revisions.");
    Console.WriteLine("Caller-owned raw difference fixture: pre/post-commit interruption, fenced generation, gap, and replay passed.");
}

bool CommitEdits(string path, int generation, int expected, string? interrupt = null)
{
    // The adapter owns progression. The SDK transports a whole difference as typed data.
    var batch = new Updates_Difference
    {
        new_messages = [], new_encrypted_messages = [], users = [], chats = [],
        other_updates = [Edit(11, "revision a"), Edit(12, "revision b"), Edit(13, "revision a")],
        state = new Updates_State { pts = 13, date = day },
    };
    if (batch.OtherUpdates[0].GetMBox().pts != expected + 1)
        return false;

    using var connection = OpenDatabase(path);
    using var tx = connection.BeginTransaction();
    using var command = connection.CreateCommand();
    command.Transaction = tx;
    command.CommandText = "UPDATE capture SET pts = $next WHERE generation = $generation AND pts = $expected";
    command.Parameters.AddWithValue("$next", batch.state.pts);
    command.Parameters.AddWithValue("$generation", generation);
    command.Parameters.AddWithValue("$expected", expected);
    if (command.ExecuteNonQuery() != 1)
        return false;

    command.Parameters.Clear();
    command.CommandText = "INSERT INTO observation VALUES ($pts, $text)";
    var pts = command.Parameters.Add("$pts", SqliteType.Integer);
    var text = command.Parameters.Add("$text", SqliteType.Text);
    foreach (UpdateEditMessage edit in batch.OtherUpdates)
    {
        pts.Value = edit.pts;
        text.Value = ((Message)edit.message).message;
        command.ExecuteNonQuery();
    }

    if (interrupt == "before")
        Environment.Exit(InterruptedExitCode);
    tx.Commit();
    if (interrupt == "after")
        Environment.Exit(InterruptedExitCode);
    return true;
}

static void TestMediaRenewal()
{
    // Only identity validation is exercised. No Telegram RPC or media bytes are requested.
    var original = new Document { id = 201, file_reference = [1] };
    var renewed = new Document { id = 201, file_reference = [2] };
    var replacement = new Document { id = 202, file_reference = [2] };
    static byte[]? Renew(Document expected, Document fromSameMessageRevision) =>
        expected.id == fromSameMessageRevision.id ? fromSameMessageRevision.file_reference : null;
    Check(Renew(original, renewed)?.Single() == 2, "Expected a renewed reference for the same document.");
    Check(Renew(original, replacement) is null, "Renewal substituted a different document.");
    Console.WriteLine("Synthetic media identity guard accepted a refreshed reference and refused a replacement original.");
}

UpdateEditMessage Edit(int pts, string text) => new()
{
    pts = pts, pts_count = 1,
    message = new Message { id = 101, peer_id = new PeerChat { chat_id = 1 }, message = text, date = day },
};

static (int Pts, int Observations) ReadArchive(string path)
{
    using var connection = OpenDatabase(path);
    using var command = connection.CreateCommand();
    command.CommandText = "SELECT pts, (SELECT count(*) FROM observation) FROM capture";
    using var reader = command.ExecuteReader();
    Check(reader.Read(), "No durable state.");
    return (reader.GetInt32(0), reader.GetInt32(1));
}

static SqliteConnection OpenDatabase(string path)
{
    var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
    connection.Open();
    return connection;
}

static Client OpenClient(byte[]? restored, Action<byte[]> persist) => new(key => key switch
{
    "session_key" => new string('0', 64),
    "api_id" => "1",
    _ => null!,
}, restored!, persist);

static object GetVendorSession(Client client) =>
    typeof(Client).GetField("_session", InstanceFields)!.GetValue(client)!;

static void ForceSessionSave(Client client)
{
    object session = GetVendorSession(client);
    session.GetType().GetMethod("Save", InstanceFields)!.Invoke(session, null);
}

static void WriteSession(string path, string owner, byte[] session)
{
    byte[] protectedBytes = ProtectedData.Protect(session, Encoding.UTF8.GetBytes(owner), DataProtectionScope.CurrentUser);
    string temporary = path + ".pending";
    using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
    {
        file.Write(protectedBytes);
        file.Flush(flushToDisk: true);
    }
    File.Move(temporary, path, overwrite: true);
}

static byte[] ReadSession(string path, string owner) =>
    ProtectedData.Unprotect(File.ReadAllBytes(path), Encoding.UTF8.GetBytes(owner), DataProtectionScope.CurrentUser);

static async Task RunChildAsync(int exitCode, params string[] arguments)
{
    var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true };
    if (Path.GetFileNameWithoutExtension(start.FileName).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
        start.ArgumentList.Add(Assembly.GetExecutingAssembly().Location);
    foreach (string argument in arguments)
        start.ArgumentList.Add(argument);
    using Process child = Process.Start(start)!;
    await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
    Check(child.ExitCode == exitCode, $"Fixture child returned exit code {child.ExitCode}; expected {exitCode}.");
}

static void Check(bool condition, string message)
{
    if (!condition)
        throw new InvalidOperationException(message);
}
