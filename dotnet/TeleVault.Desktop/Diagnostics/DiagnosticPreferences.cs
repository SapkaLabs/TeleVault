using System.Reflection;
using TeleVault.Worker;
using TeleVault.Worker.Storage;

namespace TeleVault.Diagnostics;

/// <summary>The log folder and the saved log level, both kept in the data directory.</summary>
internal sealed class DiagnosticPreferences(DataDirectory data)
{
    private readonly DiagnosticLevel _defaultLevel = typeof(DiagnosticPreferences).Assembly
        .GetCustomAttributes<AssemblyMetadataAttribute>()
        .Any(attribute => attribute.Key == "TeleVaultChannel" && attribute.Value == "stable")
            ? DiagnosticLevel.Info : DiagnosticLevel.Trace;

    internal string Folder => data.Logs;
    internal DiagnosticLevel DefaultLevel => _defaultLevel;

    internal DiagnosticLevel Read()
    {
        if (data.LogLevel is not { } saved)
            return _defaultLevel;
        if (!TryParse(saved, out var level))
            throw new InvalidDataException("The saved log level is invalid.");
        return level;
    }

    internal void Save(DiagnosticLevel level) => data.SaveLogLevel(Name(level));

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
