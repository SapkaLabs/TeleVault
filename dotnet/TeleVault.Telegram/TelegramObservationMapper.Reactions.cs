using System.Globalization;
using TeleVault.Worker.Storage;
using TL;

namespace TeleVault.Worker.Telegram;

internal sealed partial class TelegramObservationMapper
{
    private static ArchiveReactionSet? ReadReactions(MessageReactions? source)
    {
        // Without an explicit set, the reply provides no evidence that previous reactions were withdrawn.
        if (source?.results is not { Length: <= ArchiveReactionSet.MaximumKinds } counts)
            return null;
        var result = new List<ArchivedReactionCount>(counts.Length);
        foreach (var item in counts)
        {
            switch (item.reaction)
            {
                case ReactionEmoji emoji:
                    result.Add(new(ArchivedReactionKind.Emoji, emoji.emoticon, item.count));
                    break;
                case ReactionCustomEmoji custom:
                    result.Add(new(ArchivedReactionKind.CustomEmoji, custom.document_id.ToString(CultureInfo.InvariantCulture), item.count));
                    break;
                case ReactionPaid:
                    result.Add(new(ArchivedReactionKind.Paid, "star", item.count));
                    break;
                default:
                    return null;
            }
        }
        try { return new(result); }
        catch (ArgumentException) { return null; }
    }
}
