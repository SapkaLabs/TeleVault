namespace TeleVault.Worker.Storage;

internal enum ReaderWallpaperKind { Plain, Grid, Dots, Custom }
internal sealed record ReaderWallpaper(ReaderWallpaperKind Kind, string? Mime, byte[]? Image)
{
    internal const int MaximumImageBytes = 1024 * 1024;
    internal const int MaximumRequestBytes = 4 * ((MaximumImageBytes + 2) / 3) + 256;
    internal static ReaderWallpaper Plain { get; } = new(ReaderWallpaperKind.Plain, null, null);

    internal void Validate()
    {
        if (!Enum.IsDefined(Kind))
            throw new ArgumentException("Invalid wallpaper selection.");
        if (Kind != ReaderWallpaperKind.Custom)
        {
            if (Mime is not null || Image is not null)
                throw new ArgumentException("Only a custom wallpaper accepts image data.");
            return;
        }
        if (Image is not { Length: > 12 and <= MaximumImageBytes } ||
            Mime switch
            {
                "image/jpeg" => !Image.AsSpan().StartsWith(new byte[] { 0xff, 0xd8, 0xff }),
                "image/png" => !Image.AsSpan().StartsWith(new byte[] { 0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a }),
                "image/webp" => !(Image.AsSpan().StartsWith("RIFF"u8) && Image.AsSpan(8).StartsWith("WEBP"u8)),
                _ => true,
            })
            throw new ArgumentException("Use a JPEG, PNG, or WebP wallpaper under 1 MiB.");
    }
}

internal sealed record ReaderNotificationPreference(bool Enabled);
internal sealed record ReaderStatisticsPreference(bool HideMenu = false, int RefreshMinutes = 0);
internal sealed record ReaderStatisticsPreferenceChange(bool? HideMenu = null, int? RefreshMinutes = null)
{
    internal void Validate()
    {
        if ((HideMenu is null && RefreshMinutes is null) || RefreshMinutes is not (null or 0 or 5 or 15 or 30))
            throw new ArgumentException("Invalid statistics preference.");
    }
}
