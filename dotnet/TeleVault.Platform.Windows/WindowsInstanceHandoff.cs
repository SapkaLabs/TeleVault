using System.Runtime.Versioning;
using System.ComponentModel;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;
using TeleVault.Worker;

namespace TeleVault.Platform.Windows;

[SupportedOSPlatform("windows")]
public sealed class WindowsInstanceHandoff : ILocalInstanceHandoff
{
    public ILocalInstance? Open(ResidentRequest? request, out DiagnosticLevel? level) =>
        DesktopInstance.Open(request, out level);
}

/// <summary>The first process holds the local activation pipe until the desktop exits.</summary>
[SupportedOSPlatform("windows")]
internal sealed class DesktopInstance : ILocalInstance
{
    private const int WireSize = 34;
    private const byte Accepted = 2;
    private const byte Received = 3;
    private const uint PipeAccessDuplex = 0x00000003;
    private const uint FirstPipeInstance = 0x00080000;
    private const uint Overlapped = 0x40000000;
    private const uint RejectRemoteClients = 0x00000008;
    private const int AccessDenied = 5;
    private const int PipeBusy = 231;
    private const int ClientClosedBeforeAccept = unchecked((int)0x800700E8);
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

    /// <summary>Returns null when a request was sent to the verified resident instance.</summary>
    internal static DesktopInstance? Open(ResidentRequest? request, out DiagnosticLevel? level)
    {
        level = null;
        using var identity = WindowsIdentity.GetCurrent();
        Owner owner = Owner.FromIdentity(identity);
        string name = $"TeleVault.DotNet.{owner.User.Value}.v1";
        try
        {
            return new DesktopInstance(CreateServer(name, owner.User), owner);
        }
        catch (Win32Exception error) when (error.NativeErrorCode is AccessDenied or PipeBusy)
        {
            if (request is null)
                throw new IOException("Exit the resident TeleVault before running an offline archive command.");
            level = SendAsync(name, owner, request.Value).GetAwaiter().GetResult();
            return null;
        }
        catch (Win32Exception error)
        {
            throw new IOException("The TeleVault desktop activation pipe could not be created.", error);
        }
    }

    public void Listen(Func<ResidentRequest, DiagnosticLevel?> handle) => _listener = Task.Run(() => ListenAsync(handle));

    private static byte[] Encode(ResidentRequest request)
    {
        var bytes = new byte[WireSize];
        bytes[0] = (byte)request.Command;
        bytes[1] = (byte)request.Level;
        request.Launch.TryWriteBytes(bytes.AsSpan(2, 16));
        request.Request.TryWriteBytes(bytes.AsSpan(18, 16));
        return bytes;
    }

    private static ResidentRequest Decode(byte[] bytes)
    {
        var command = (ResidentCommand)bytes[0];
        var level = (DiagnosticLevel)bytes[1];
        var launch = new Guid(bytes.AsSpan(2, 16));
        var request = new Guid(bytes.AsSpan(18, 16));
        if (!Enum.IsDefined(command) || !Enum.IsDefined(level) || launch == Guid.Empty || request == Guid.Empty)
            throw new InvalidDataException("Invalid desktop request.");
        return new(command, launch, request, level);
    }

    private async Task ListenAsync(Func<ResidentRequest, DiagnosticLevel?> handle)
    {
        while (!_stopping.IsCancellationRequested)
        {
            try { await _pipe.WaitForConnectionAsync(_stopping.Token); }
            catch (OperationCanceledException) when (_stopping.IsCancellationRequested) { return; }
            catch (IOException error) when (error.HResult == ClientClosedBeforeAccept)
            {
                // The client connected and closed before the managed stream entered its connected state.
                // Reset that client on the same first-instance handle so ownership remains continuous.
                if (!DisconnectNamedPipe(_pipe.SafePipeHandle))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                continue;
            }

            try
            {
                using var request = CancellationTokenSource.CreateLinkedTokenSource(_stopping.Token);
                request.CancelAfter(TimeSpan.FromSeconds(2));
                var command = new byte[WireSize];
                await _pipe.ReadExactlyAsync(command, request.Token);
                if (ReadClientOwner() == _owner)
                {
                    var decoded = Decode(command);
                    DiagnosticLevel? level = handle(decoded);
                    await _pipe.WriteAsync(new byte[] { Accepted, level is { } value ? (byte)value : byte.MaxValue }, request.Token);
                    await _pipe.ReadExactlyAsync(command.AsMemory(0, 1), request.Token);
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

    private static async Task<DiagnosticLevel?> SendAsync(string name, Owner expected, ResidentRequest request)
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

            if (request.Command == ResidentCommand.Activate)
                AllowSetForegroundWindow(serverId);
            await client.WriteAsync(Encode(request), timeout.Token);
            var reply = new byte[2];
            await client.ReadExactlyAsync(reply, timeout.Token);
            if (reply[0] != Accepted)
                throw new IOException("The resident TeleVault did not accept the request.");
            await client.WriteAsync(new byte[] { Received }, timeout.Token);
            var level = (DiagnosticLevel)reply[1];
            return Enum.IsDefined(level) ? level : null;
        }
        catch (Exception error) when (error is Win32Exception or OperationCanceledException)
        {
            throw new IOException("Could not contact the resident TeleVault in this Windows session.", error);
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
    private static extern bool DisconnectNamedPipe(SafePipeHandle pipe);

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
