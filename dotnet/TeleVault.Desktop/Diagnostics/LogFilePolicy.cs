namespace TeleVault.Diagnostics;

/// <summary>Settings for Serilog's rolling file sink: one file per day, split by size, oldest files removed first.</summary>
internal readonly record struct LogFilePolicy(long FileBytes, int RetainedFiles, TimeSpan RetainedAge)
{
    // 31 files of 64 MiB keep the folder at about 2 GB. Files older than seven days are removed.
    internal static LogFilePolicy Production { get; } = new(64 * 1024 * 1024, 31, TimeSpan.FromDays(7));
}
