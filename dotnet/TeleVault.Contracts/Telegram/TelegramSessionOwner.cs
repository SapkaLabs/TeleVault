using TeleVault.Worker.Storage;

namespace TeleVault.Worker.Telegram;

internal sealed record TelegramSessionOwner(
    ArchiveIdentity Archive, AccountArchive Account, Guid RegistrationRevision, long Generation);
