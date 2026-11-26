namespace TeleVault.Platform;

public enum ArchiveOpenFormat { Jpeg, Png, Gif, Webp, Wav, Ogg, Mp3, Mp4, M4a, Webm }

public interface IArchiveDesktopShell
{
    Task OpenAsync(string managedPath, ArchiveOpenFormat format, CancellationToken cancellation);
    Task RevealAsync(string managedPath, CancellationToken cancellation);
}
