// THROWAWAY synthetic protocol experiment, not TeleVault application code.
using System.ComponentModel;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;

internal static class Program
{
    static readonly UTF8Encoding Utf8 = new(false, true);
    static readonly SecurityIdentifier Owner = WindowsIdentity.GetCurrent().User!;
    const uint RejectRemote = 8;

    static async Task<int> Main(string[] args)
    {
        try
        {
            if (args.Length != 2 || args[1].Length > 100 ||
                args[1].Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-'))
                throw new ArgumentException("Expected mode and alphanumeric/hyphen pipe name.");
            switch (args[0])
            {
                case "server": await Serve(args[1]); break;
                case "client": await Client(args[1], "launch"); break;
                case "invalid-client": await Client(args[1], "launch extra"); break;
                case "inspect": using (var p = Create(args[1])) Inspect(p); break;
                case "restricted": Restricted(args[1]); break;
                case "second-instance": using (var p = Create(args[1], first: false))
                    throw new InvalidOperationException("Unexpected second instance.");
                default: throw new ArgumentException("Unknown mode.");
            }
            return 0;
        }
        catch (Exception ex)
        {
            // Deliberately no exception message: messages can contain account/path/input data.
            Console.Error.WriteLine($"FAIL {ex.GetType().Name} 0x{ex.HResult:X8}" +
                (ex is Win32Exception win32 ? $" win32={win32.NativeErrorCode}" : ""));
            return 1;
        }
    }

    static NamedPipeServerStream Create(string name, bool first = true)
    {
        // Native equivalent of CurrentUserOnly, with an explicit protected DACL.
        // The managed constructor has no PIPE_REJECT_REMOTE_CLIENTS parameter.
        var security = new PipeSecurity();
        security.SetOwner(Owner);
        security.SetAccessRuleProtection(true, false);
        security.AddAccessRule(new PipeAccessRule(Owner, PipeAccessRights.FullControl, AccessControlType.Allow));
        byte[] descriptor = security.GetSecurityDescriptorBinaryForm();
        var pinned = GCHandle.Alloc(descriptor, GCHandleType.Pinned);
        try
        {
            var attributes = new SecurityAttributes
            {
                Length = Marshal.SizeOf<SecurityAttributes>(),
                Descriptor = pinned.AddrOfPinnedObject(),
                Inherit = false
            };
            uint options = (uint)PipeOptions.Asynchronous;
            if (first) options |= (uint)PipeOptions.FirstPipeInstance;
            SafePipeHandle handle = CreateNamedPipeW(@"\\.\pipe\" + name,
                3 | options, RejectRemote, 1, 4096, 4096, 0, ref attributes);
            if (handle.IsInvalid)
            {
                int error = Marshal.GetLastWin32Error();
                handle.Dispose();
                throw new Win32Exception(error);
            }
            try { return new NamedPipeServerStream(PipeDirection.InOut, true, false, handle); }
            catch { handle.Dispose(); throw; }
        }
        finally { pinned.Free(); }
    }

    static async Task Serve(string name)
    {
        using var pipe = Create(name);
        Inspect(pipe, Console.Error);
        int elevation = Elevation(WindowsIdentity.GetCurrent().AccessToken);
        Console.WriteLine("READY");
        while (true)
        {
            // Reuse this exact handle: disconnect never releases the protected pipe name.
            await pipe.WaitForConnectionAsync();
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            try
            {
                string command = await ReadLine(pipe, 32, deadline.Token);
                bool authorized = false;
                pipe.RunAsClient(() =>
                {
                    using var client = WindowsIdentity.GetCurrent(true);
                    authorized = client != null && client.User == Owner &&
                        client.ImpersonationLevel == TokenImpersonationLevel.Identification &&
                        Elevation(client.AccessToken) == elevation;
                });
                if (!authorized || command != "launch") throw new UnauthorizedAccessException();
                Console.WriteLine("LAUNCH");
                string url = await Console.In.ReadLineAsync(deadline.Token)
                    ?? throw new EndOfStreamException();
                CheckUrl(url);
                await pipe.WriteAsync(Utf8.GetBytes(url + "\n"), deadline.Token);
                await pipe.FlushAsync(deadline.Token);
                // Client acknowledges receipt before disconnect; bounded by same deadline.
                if (await ReadLine(pipe, 8, deadline.Token) != "ACK") throw new IOException();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
                OperationCanceledException or ArgumentException)
            {
                Console.Error.WriteLine("REQUEST_REJECTED");
            }
            finally { if (pipe.IsConnected) pipe.Disconnect(); }
        }
    }

    static async Task Client(string name, string command)
    {
        using var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut,
            PipeOptions.CurrentUserOnly | PipeOptions.Asynchronous,
            TokenImpersonationLevel.Identification, HandleInheritability.None);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await pipe.ConnectAsync(deadline.Token);
        // CurrentUserOnly validates the server's owner before any request is sent.
        await pipe.WriteAsync(Utf8.GetBytes(command + "\n"), deadline.Token);
        string url = await ReadLine(pipe, 4096, deadline.Token);
        CheckUrl(url);
        await pipe.WriteAsync(Utf8.GetBytes("ACK\n"), deadline.Token);
        await pipe.FlushAsync(deadline.Token);
        Console.WriteLine(url);
    }

    static void CheckUrl(string url)
    {
        if (url.Length > 4096 || !Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            uri.Scheme != "http" || !(uri.Host == "127.0.0.1" ||
                System.Text.RegularExpressions.Regex.IsMatch(uri.Host, @"^tv-[a-f0-9]{32}\.localhost$")) || uri.Port <= 0 ||
            uri.UserInfo != "" || url.Any(char.IsControl)) throw new ArgumentException();
    }

    static async Task<string> ReadLine(Stream stream, int max, CancellationToken ct)
    {
        byte[] buffer = new byte[max];
        byte[] next = new byte[1];
        for (int count = 0; count <= max; count++)
        {
            if (await stream.ReadAsync(next, ct) == 0) throw new EndOfStreamException();
            if (next[0] == '\n') return Utf8.GetString(buffer, 0, count);
            if (count == max || next[0] == '\r') throw new IOException();
            buffer[count] = next[0];
        }
        throw new IOException();
    }

    static int Elevation(SafeAccessTokenHandle token)
    {
        if (!GetTokenInformation(token, 20, out int value, 4, out _))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        return value;
    }

    static void Inspect(NamedPipeServerStream pipe, TextWriter? output = null)
    {
        output ??= Console.Out;
        var actual = pipe.GetAccessControl();
        var rules = actual.GetAccessRules(true, true, typeof(SecurityIdentifier));
        bool valid = actual.AreAccessRulesProtected && Equals(actual.GetOwner(typeof(SecurityIdentifier)), Owner)
            && rules.Count == 1;
        if (valid)
        {
            var rule = rules[0] as PipeAccessRule;
            valid = rule != null && rule.IdentityReference.Equals(Owner) && rule.AccessControlType == AccessControlType.Allow
                && rule.PipeAccessRights == PipeAccessRights.FullControl && !rule.IsInherited;
        }
        if (!valid) throw new UnauthorizedAccessException();
        // Redact the actual account SID before any output.
        output.WriteLine("DACL " + actual.GetSecurityDescriptorSddlForm(AccessControlSections.Owner |
            AccessControlSections.Access).Replace(Owner.Value, "<CURRENT_USER>"));
        output.WriteLine("DACL_VALID owner-only protected one-allow-full-control");
    }

    static void Restricted(string name)
    {
        // A temporary restricted token only; no user creation or security-policy mutation.
        var sid = new SecurityIdentifier(WellKnownSidType.RestrictedCodeSid, null);
        byte[] bytes = new byte[sid.BinaryLength];
        sid.GetBinaryForm(bytes, 0);
        var pinned = GCHandle.Alloc(bytes, GCHandleType.Pinned);
        try
        {
            var restrictedSid = new SidAndAttributes { Sid = pinned.AddrOfPinnedObject() };
            using var identity = WindowsIdentity.GetCurrent();
            if (!CreateRestrictedToken(identity.AccessToken, 1, 0, IntPtr.Zero, 0, IntPtr.Zero,
                1, ref restrictedSid, out var restricted)) throw new Win32Exception(Marshal.GetLastWin32Error());
            using (restricted)
            {
                int observed = WindowsIdentity.RunImpersonated(restricted, () =>
                {
                    using var handle = CreateFileW(@"\\.\pipe\" + name, 0xC0000000,
                        0, IntPtr.Zero, 3, 0x00110000, IntPtr.Zero);
                    return handle.IsInvalid ? Marshal.GetLastWin32Error() : 0;
                });
                if (observed != 5) throw new InvalidOperationException();
                Console.WriteLine("RESTRICTED_TOKEN_DENIED win32=5");
            }
        }
        finally { pinned.Free(); }
    }

    [StructLayout(LayoutKind.Sequential)] struct SecurityAttributes
    { public int Length; public IntPtr Descriptor; [MarshalAs(UnmanagedType.Bool)] public bool Inherit; }
    [StructLayout(LayoutKind.Sequential)] struct SidAndAttributes
    { public IntPtr Sid; public uint Attributes; }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafePipeHandle CreateNamedPipeW(string name, uint openMode, uint pipeMode,
        uint instances, uint outSize, uint inSize, uint timeout, ref SecurityAttributes attributes);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr attributes,
        uint disposition, uint flags, IntPtr template);
    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool GetTokenInformation(SafeAccessTokenHandle token, int type, out int information,
        int size, out int returned);
    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool CreateRestrictedToken(SafeAccessTokenHandle existing, uint flags, uint disabledCount,
        IntPtr disabled, uint deleteCount, IntPtr deleted, uint restrictedCount,
        ref SidAndAttributes restrictedSid, out SafeAccessTokenHandle token);
}
