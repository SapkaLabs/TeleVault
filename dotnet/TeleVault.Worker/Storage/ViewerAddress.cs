namespace TeleVault.Worker.Storage;

internal sealed record ViewerAddress
{
    internal const string DefaultHost = "televault.localhost";
    internal const int DefaultPort = 50905;

    private ViewerAddress(string host, int port) => (Host, Port) = (host, port);

    internal string Host { get; }
    internal int Port { get; }

    internal static ViewerAddress Parse(string host, int port)
    {
        var normalized = host.Trim().ToLowerInvariant();
        if (normalized != "localhost" && (!normalized.EndsWith(".localhost", StringComparison.Ordinal) ||
            normalized.Length > 253 || !normalized.Split('.').All(IsDnsLabel)))
            throw new InvalidDataException("Enter localhost or a hostname such as televault.localhost.");
        if (port is < 1024 or > 65535)
            throw new InvalidDataException("Enter a port from 1024 to 65535.");
        return new ViewerAddress(normalized, port);
    }

    private static bool IsDnsLabel(string label) =>
        label.Length is >= 1 and <= 63 &&
        char.IsAsciiLetterOrDigit(label[0]) && char.IsAsciiLetterOrDigit(label[^1]) &&
        label.All(character => char.IsAsciiLetterOrDigit(character) || character == '-');
}
