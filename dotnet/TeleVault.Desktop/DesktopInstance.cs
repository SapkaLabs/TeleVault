using System.ComponentModel;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace TeleVault.Desktop;

/// <summary>The first process holds the local activation pipe until the desktop exits.</summary>
internal sealed class DesktopInstance : IDisposable
{
    private const byte Activation = 1;
    private const byte Accepted = 2;
    private const byte Received = 3;
    private const uint PipeAccessDuplex = 0x00000003;
    private const uint FirstPipeInstance = 0x00080000;
    private const uint Overlapped = 0x40000000;
    private const uint RejectRemoteClients = 0x00000008;
    private const int AccessDenied = 5;
    private const int PipeBusy = 231;
    private const uint QueryLimitedInformation = 0x1000;
    private const uint TokenQuery = 0x0008;
    private const int TokenSessionId = 12;
    private const int TokenElevationType = 18;
    private readonly CancellationTokenSource _stopping = new();
    private readonly NamedPipeServerStream _pipe;
    private readonly Owner _owner;
    private Task? _listener;

    private DesktopInstance(NamedPipeServerStream pipe, Owner owner)
    {
        _pipe = pipe;
        _owner = owner;
    }

    /// <summary>Returns null when the verified resident instance accepted activation.</summary>
    internal static DesktopInstance? Open(string profile, bool activateExisting)
    {
        using var identity = WindowsIdentity.GetCurrent();
        Owner owner = Owner.FromIdentity(identity);
        string normalized = Path.TrimEndingDirectorySeparator(Path.GetFullPath(profile)).ToUpperInvariant();
        string digest = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)));
        string name = $"TeleVault.DotNet.{owner.User.Value}.{digest}.v1";
        try
        {
            return new DesktopInstance(CreateServer(name, owner.User), owner);
        }
        catch (Win32Exception error) when (error.NativeErrorCode is AccessDenied or PipeBusy)
        {
            if (!activateExisting)
                throw new IOException("Exit the resident TeleVault before running an offline archive command.");
            ActivateExistingAsync(name, owner).GetAwaiter().GetResult();
            return null;
        }
        catch (Win32Exception error)
        {
            throw new IOException("The TeleVault desktop activation pipe could not be created.", error);
        }
    }

    internal void Listen(Action activate) => _listener = Task.Run(() => ListenAsync(activate));

    private async Task ListenAsync(Action activate)
    {
        while (!_stopping.IsCancellationRequested)
        {
            try { await _pipe.WaitForConnectionAsync(_stopping.Token); }
            catch (OperationCanceledException) when (_stopping.IsCancellationRequested) { return; }

            try
            {
                using var request = CancellationTokenSource.CreateLinkedTokenSource(_stopping.Token);
                request.CancelAfter(TimeSpan.FromSeconds(2));
                var command = new byte[1];
                await _pipe.ReadExactlyAsync(command, request.Token);
                if (command[0] == Activation && ReadClientOwner() == _owner)
                {
                    activate();
                    await _pipe.WriteAsync(new byte[] { Accepted }, request.Token);
                    await _pipe.ReadExactlyAsync(command, request.Token);
                    if (command[0] != Received)
                        throw new InvalidDataException("Invalid desktop activation acknowledgement.");
                }
            }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or Win32Exception or
                                          InvalidOperationException or OperationCanceledException)
            {
                // Reject this connection and retain the first-instance handle.
            }
            finally
            {
                _pipe.Disconnect();
            }
        }
    }

    private Owner? ReadClientOwner()
    {
        Owner? client = null;
        _pipe.RunAsClient(() =>
        {
            using WindowsIdentity? identity = WindowsIdentity.GetCurrent(ifImpersonating: true);
            if (identity is not null)
                client = Owner.FromIdentity(identity);
        });
        return client;
    }

    private static async Task ActivateExistingAsync(string name, Owner expected)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous,
            TokenImpersonationLevel.Identification);
        try
        {
            await client.ConnectAsync(timeout.Token);
            if (!GetNamedPipeServerProcessId(client.SafePipeHandle, out uint serverId))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            using SafeProcessHandle process = OpenProcess(QueryLimitedInformation, false, serverId);
            if (process.IsInvalid || !OpenProcessToken(process, TokenQuery, out SafeAccessTokenHandle token))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            using (token)
            using (var identity = new WindowsIdentity(token.DangerousGetHandle()))
            {
                if (Owner.FromIdentity(identity) != expected)
                    throw new UnauthorizedAccessException("The resident TeleVault belongs to another Windows sign-in or elevation level.");
            }

            AllowSetForegroundWindow(serverId);
            await client.WriteAsync(new byte[] { Activation }, timeout.Token);
            var reply = new byte[1];
            await client.ReadExactlyAsync(reply, timeout.Token);
            if (reply[0] != Accepted)
                throw new IOException("The resident TeleVault did not accept activation.");
            await client.WriteAsync(new byte[] { Received }, timeout.Token);
        }
        catch (Exception error) when (error is Win32Exception or OperationCanceledException)
        {
            throw new IOException("Could not activate the resident TeleVault in this Windows session.", error);
        }
    }

    private static NamedPipeServerStream CreateServer(string name, SecurityIdentifier user)
    {
        var rules = new PipeSecurity();
        rules.SetOwner(user);
        rules.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        rules.AddAccessRule(new PipeAccessRule(user, PipeAccessRights.FullControl, AccessControlType.Allow));
        GCHandle descriptor = GCHandle.Alloc(rules.GetSecurityDescriptorBinaryForm(), GCHandleType.Pinned);
        try
        {
            var security = new SecurityAttributes { Length = Marshal.SizeOf<SecurityAttributes>(), Descriptor = descriptor.AddrOfPinnedObject() };
            SafePipeHandle handle = CreateNamedPipeW(@"\\.\pipe\" + name, PipeAccessDuplex | FirstPipeInstance | Overlapped,
                RejectRemoteClients, 1, 64, 64, 0, ref security);
            if (handle.IsInvalid)
            {
                int error = Marshal.GetLastWin32Error();
                handle.Dispose();
                throw new Win32Exception(error);
            }
            try { return new NamedPipeServerStream(PipeDirection.InOut, isAsync: true, isConnected: false, handle); }
            catch { handle.Dispose(); throw; }
        }
        finally
        {
            descriptor.Free();
        }
    }

    public void Dispose()
    {
        _stopping.Cancel();
        try { _listener?.GetAwaiter().GetResult(); }
        finally
        {
            _pipe.Dispose();
            _stopping.Dispose();
        }
    }

    private sealed record Owner(SecurityIdentifier User, int Elevation, int Session)
    {
        internal static Owner FromIdentity(WindowsIdentity identity) => new(
            identity.User ?? throw new UnauthorizedAccessException("The Windows owner could not be verified."),
            ReadToken(identity.AccessToken, TokenElevationType), ReadToken(identity.AccessToken, TokenSessionId));

        private static int ReadToken(SafeAccessTokenHandle token, int information)
        {
            if (!GetTokenInformation(token, information, out int value, sizeof(int), out _))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            return value;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SecurityAttributes
    {
        public int Length;
        public nint Descriptor;
        [MarshalAs(UnmanagedType.Bool)] public bool Inherit;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafePipeHandle CreateNamedPipeW(string name, uint openMode, uint pipeMode, uint maxInstances,
        uint outputBuffer, uint inputBuffer, uint timeout, ref SecurityAttributes security);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeProcessHandle OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint processId);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(SafeProcessHandle process, uint access, out SafeAccessTokenHandle token);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetTokenInformation(SafeAccessTokenHandle token, int information, out int value,
        int capacity, out int length);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllowSetForegroundWindow(uint processId);
}
