namespace TeleVault.Worker.Storage;

public sealed record ArchiveIdentity
{
    public ArchiveIdentity(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (value.Length != 32 || value.Any(character => character is not (>= '0' and <= '9' or >= 'a' and <= 'f')))
            throw new ArgumentException("An archive identity must contain 32 lowercase hexadecimal characters.", nameof(value));

        Value = value;
    }

    public string Value { get; }
}
