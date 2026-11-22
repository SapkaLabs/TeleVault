using System.Reflection;
using TeleVault.Worker;
using TeleVault.Platform;
using TeleVault.Platform.Windows;

namespace TeleVault.Diagnostics;

internal sealed class DiagnosticPreferences
{
    private readonly string _levelFile;
    private readonly IArchiveFiles _files = new WindowsArchiveFiles();
    private readonly DiagnosticLevel _defaultLevel = typeof(DiagnosticPreferences).Assembly
        .GetCustomAttributes<AssemblyMetadataAttribute>()
        .Any(attribute => attribute.Key == "TeleVaultChannel" && attribute.Value == "stable")
            ? DiagnosticLevel.Info : DiagnosticLevel.Trace;

    internal DiagnosticPreferences(string root)
    {
        Folder = Path.Combine(root, "logs");
        _levelFile = Path.Combine(Folder, "level.txt");
    }

    internal string Folder { get; }
    internal DiagnosticLevel DefaultLevel => _defaultLevel;

    internal static string DefaultRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TeleVault");

    internal IDisposable PinFolder()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Folder)!);
        return _files.PinPrivate(_files.LocalPath(Folder, ArchivePathUse.PrivateLocation), create: true);
    }

    internal DiagnosticLevel Read()
    {
        using var folder = PinFolder();
        if (!File.Exists(_levelFile))
            return _defaultLevel;
        using var file = new FileStream(_levelFile, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (file.Length is < 3 or > 5)
            throw new InvalidDataException("The diagnostic level preference is invalid.");
        Span<byte> bytes = stackalloc byte[(int)file.Length];
        file.ReadExactly(bytes);
        if (!TryParse(System.Text.Encoding.ASCII.GetString(bytes), out var level))
            throw new InvalidDataException("The diagnostic level preference is invalid.");
        return level;
    }

    internal void Save(DiagnosticLevel level)
    {
        using var folder = PinFolder();
        string temporary = Path.Combine(Folder, $"level-{Guid.NewGuid():N}.tmp");
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                file.Write(System.Text.Encoding.ASCII.GetBytes(Name(level)));
                file.Flush(flushToDisk: true);
            }
            File.Move(temporary, _levelFile, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }

    internal static string Name(DiagnosticLevel level) => level.ToString().ToUpperInvariant();

    internal static bool TryParse(string value, out DiagnosticLevel level)
    {
        foreach (DiagnosticLevel candidate in Enum.GetValues<DiagnosticLevel>())
        {
            if (value.Equals(Name(candidate), StringComparison.OrdinalIgnoreCase))
            {
                level = candidate;
                return true;
            }
        }
        level = default;
        return false;
    }
}
