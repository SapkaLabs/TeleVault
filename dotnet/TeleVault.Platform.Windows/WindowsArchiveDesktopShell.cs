using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace TeleVault.Platform.Windows;

[SupportedOSPlatform("windows")]
public sealed class WindowsArchiveDesktopShell : IArchiveDesktopShell
{
    private readonly SemaphoreSlim _turn = new(1);

    public Task OpenAsync(string managedPath, ArchiveOpenFormat format, CancellationToken cancellation) =>
        InvokeAsync(() =>
        {
            string association = format switch
            {
                ArchiveOpenFormat.Jpeg => ".jpg",
                ArchiveOpenFormat.Png => ".png",
                ArchiveOpenFormat.Gif => ".gif",
                ArchiveOpenFormat.Webp => ".webp",
                ArchiveOpenFormat.Wav => ".wav",
                ArchiveOpenFormat.Ogg => ".ogg",
                ArchiveOpenFormat.Mp3 => ".mp3",
                ArchiveOpenFormat.Mp4 => ".mp4",
                ArchiveOpenFormat.M4a => ".m4a",
                ArchiveOpenFormat.Webm => ".webm",
                _ => throw new ArgumentOutOfRangeException(nameof(format)),
            };
            var execution = new ShellExecution
            {
                Size = Marshal.SizeOf<ShellExecution>(),
                Mask = 0x00000001 | 0x00000100 | 0x00000400, // Class name, synchronous handoff, no shell UI.
                Verb = "open",
                File = managedPath,
                Class = association,
                Show = 1,
            };
            if (!ShellExecuteEx(ref execution))
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "Windows could not open this archive item.");
        }, cancellation);

    public Task RevealAsync(string managedPath, CancellationToken cancellation) =>
        InvokeAsync(() =>
        {
            Marshal.ThrowExceptionForHR(SHParseDisplayName(managedPath, IntPtr.Zero, out var item, 0, IntPtr.Zero));
            try { Marshal.ThrowExceptionForHR(SHOpenFolderAndSelectItems(item, 0, IntPtr.Zero, 0)); }
            finally { Marshal.FreeCoTaskMem(item); }
        }, cancellation);

    private async Task InvokeAsync(Action action, CancellationToken cancellation)
    {
        await _turn.WaitAsync(cancellation);
        try
        {
            var result = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var thread = new Thread(() =>
            {
                try
                {
                    cancellation.ThrowIfCancellationRequested();
                    Marshal.ThrowExceptionForHR(CoInitializeEx(IntPtr.Zero, 2));
                    try
                    {
                        cancellation.ThrowIfCancellationRequested();
                        action();
                    }
                    finally { CoUninitialize(); }
                    result.SetResult();
                }
                catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { result.SetCanceled(cancellation); }
                catch (Exception failure) { result.SetException(failure); }
            }) { IsBackground = true };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            await result.Task;
        }
        finally { _turn.Release(); }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShellExecution
    {
        internal int Size;
        internal uint Mask;
        internal IntPtr Window;
        internal string? Verb;
        internal string? File;
        internal string? Parameters;
        internal string? Directory;
        internal int Show;
        internal IntPtr Instance;
        internal IntPtr Item;
        internal string? Class;
        internal IntPtr ClassKey;
        internal uint HotKey;
        internal IntPtr IconOrMonitor;
        internal IntPtr Process;
    }

    [DllImport("shell32.dll", EntryPoint = "ShellExecuteExW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShellExecuteEx(ref ShellExecution request);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHParseDisplayName(string name, IntPtr binding, out IntPtr item, uint attributes, IntPtr resultAttributes);

    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern int SHOpenFolderAndSelectItems(IntPtr item, uint count, IntPtr children, uint flags);

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int CoInitializeEx(IntPtr reserved, uint apartment);

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern void CoUninitialize();
}
