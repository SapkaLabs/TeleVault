using System.Collections.Concurrent;
using System.Net.Sockets;
using System.Security.Cryptography;
using TeleVault.Worker.Storage;
using TL;
using WTelegram;
using static TeleVault.Worker.Telegram.TelegramObservationMapper;

namespace TeleVault.Worker.Telegram;

internal sealed partial class WTelegramAccountClient
{
    private const int DialogPageSize = 64;
    private DialogPosition? _discoveryPosition;
    private bool _discoveryComplete;
    private IReadOnlyList<DialogFilterBase>? _discoveryFolders;
    private readonly ConcurrentDictionary<long, long> _channelAccess = new();
    private readonly ConcurrentDictionary<long, long> _userAccess = new();

    public IReadOnlyList<DiscoveredTelegramFolder>? DiscoveredFolders => _discoveryFolders?
        .Select(folder => new DiscoveredTelegramFolder(folder.ID, folder.Title.text, folder.Emoticon)).ToArray();

    public async Task<bool> DiscoverAsync(bool restart, Func<IReadOnlyList<DiscoveredTelegramChat>, bool> publish)
    {
        if (!restart && _discoveryComplete)
            return false;

        var previous = restart ? null : _discoveryPosition;
        if (restart)
            _discoveryFolders = null;
        CheckDiscoverySession();
        Messages_DialogsBase response;
        try
        {
            await _client.ConnectAsync();
            response = await _client.Messages_GetDialogs(previous?.Date ?? default, previous?.MessageId ?? 0,
                previous?.Input, DialogPageSize, exclude_pinned: previous is not null);
        }
        catch (RpcException error)
        {
            throw ClassifyDiscoveryRpc(error);
        }
        catch (Exception error) when (error is IOException or SocketException or TimeoutException)
        {
            throw new TelegramDiscoveryUnavailableException(TelegramDiscoveryProblem.Transport);
        }
        catch (Exception error) when (error is WTException or InvalidDataException or CryptographicException)
        {
            throw new TelegramDiscoveryUnavailableException(TelegramDiscoveryProblem.ClientFailure);
        }

        CheckDiscoverySession();
        if (_diagnostics is { } diagnostics)
            TelegramReplyDiagnostics.Dialogs(diagnostics, response);
        if (response is not Messages_Dialogs)
            throw new TelegramDiscoveryUnavailableException(TelegramDiscoveryProblem.UnexpectedReply);

        if (previous is null)
            _discoveryFolders = await ReadFoldersAsync();
        CheckDiscoverySession();
        var chats = ReadDiscoveredChats(response, _discoveryFolders, DateTime.UtcNow);
        var pictures = new Dictionary<TelegramPeer, DiscoveredPeerPhoto>();
        foreach (var dialog in response.Dialogs.OfType<Dialog>())
        {
            if (ReadPeer(dialog.Peer) is not { } peer || response.UserOrChat(dialog.Peer) is not { } entity)
                continue;
            if (await ReadEmbeddedAvatarAsync(entity) is { } picture)
                pictures[peer] = picture;
        }
        var discovered = chats.Select(chat => chat with { Photo = pictures.GetValueOrDefault(chat.Peer) }).ToArray();
        if (!publish(discovered))
            throw new TelegramAccountConflictException();
        CachePeerAccess(response);
        // Keep a valid page even when Telegram did not supply a usable continuation.
        var next = AdvanceDialogs(response, previous);
        _discoveryPosition = next;
        _discoveryComplete = next is null;
        return !_discoveryComplete;
    }

    private async Task<DiscoveredPeerPhoto?> ReadEmbeddedAvatarAsync(IPeerInfo entity)
    {
        long? photo = entity switch
        {
            User { photo: UserProfilePhoto image } => image.photo_id,
            Channel { photo: ChatPhoto image } => image.photo_id,
            Chat { photo: ChatPhoto image } => image.photo_id,
            User user when !user.flags.HasFlag(User.Flags.min) => 0,
            Channel channel when !channel.flags.HasFlag(Channel.Flags.min) => 0,
            Chat => 0,
            _ => null,
        };
        if (photo is null || photo < 0)
            return null;
        if (photo == 0)
            return new DiscoveredPeerPhoto(0, null);
        using var output = new MemoryStream();
        try
        {
            await _client.DownloadProfilePhotoAsync(entity, output, miniThumb: true);
            byte[] bytes = output.ToArray();
            return new(photo.Value, bytes.Length is > 4 and <= 8192 && OriginalPreviewTypes.FromPrefix(bytes) == OriginalPreviewType.Jpeg
                ? bytes : null);
        }
        catch (Exception failure) when (failure is IOException or ArgumentException)
        {
            return new DiscoveredPeerPhoto(photo.Value, null);
        }
    }

    private async Task<IReadOnlyList<DialogFilterBase>?> ReadFoldersAsync()
    {
        try
        {
            var reply = await _client.Messages_GetDialogFilters();
            return reply.filters.OfType<DialogFilterBase>().Where(folder => folder.ID > 0 &&
                !string.IsNullOrWhiteSpace(folder.Title?.text)).ToArray();
        }
        catch (Exception error) when (error is RpcException or IOException or SocketException or TimeoutException or WTException)
        {
            // Folder metadata is optional. Keep the previous capture and publish the dialog page.
            return null;
        }
    }

    private void CheckDiscoverySession()
    {
        try { _session.ThrowIfSaveFailed(); }
        catch (IOException)
        {
            throw new TelegramDiscoveryUnavailableException(TelegramDiscoveryProblem.SessionStorage);
        }
    }

    internal static TelegramDiscoveryUnavailableException ClassifyDiscoveryRpc(RpcException error) => error switch
    {
        _ when IsFloodWait(error) => new(TelegramDiscoveryProblem.RateLimited, error.Code, error.X),
        _ when IsRevoked(error) || error.Code == 401 => new(TelegramDiscoveryProblem.SessionExpired, error.Code),
        { Message: "OFFSET_PEER_ID_INVALID" } => new(TelegramDiscoveryProblem.CursorUnavailable, error.Code),
        _ => new(TelegramDiscoveryProblem.RpcRejected, error.Code),
    };

    private static DialogPosition? AdvanceDialogs(Messages_DialogsBase response, DialogPosition? previous)
    {
        if (response is not Messages_DialogsSlice)
            return null;
        foreach (var last in response.Dialogs.OfType<Dialog>().Reverse())
        {
            var peer = ReadPeer(last.Peer);
            var message = response.Messages.FirstOrDefault(candidate => candidate.ID == last.TopMessage && ReadPeer(candidate.Peer) == peer);
            var input = response.UserOrChat(last.Peer)?.ToInputPeer();
            if (peer is not null && input is not null && message is not null && message.Date != default && last.TopMessage > 0 &&
                (previous is null || previous.Peer != peer || previous.MessageId != last.TopMessage))
                return new DialogPosition(peer, input, last.TopMessage, message.Date);
        }
        if (response.Dialogs.Length == 0)
            return null;
        throw new TelegramDiscoveryUnavailableException(TelegramDiscoveryProblem.CursorUnavailable);
    }

    private void CachePeerAccess(Messages_DialogsBase response)
    {
        if (response is not Messages_Dialogs dialogs)
            return;
        foreach (var channel in dialogs.chats.Values.OfType<Channel>())
        {
            if (channel.id > 0 && channel.access_hash != 0 && !channel.flags.HasFlag(Channel.Flags.min))
                _channelAccess[channel.id] = channel.access_hash;
        }
        foreach (var user in dialogs.users.Values)
        {
            if (user.id > 0 && user.access_hash != 0 && !user.flags.HasFlag(User.Flags.min))
                _userAccess[user.id] = user.access_hash;
        }
    }

    internal static IReadOnlyList<DiscoveredTelegramChat> ReadDiscoveredChats(Messages_DialogsBase response,
        IReadOnlyList<DialogFilterBase>? folders = null, DateTime now = default)
    {
        var chats = new List<DiscoveredTelegramChat>();
        foreach (var dialog in response.Dialogs.OfType<Dialog>())
        {
            if (ReadPeer(dialog.Peer) is not { } peer)
                continue;
            var entity = response.UserOrChat(dialog.Peer);
            string? name = entity switch
            {
                User { IsActive: true } user => UserName(user),
                ChatBase { IsActive: true } chat => chat.Title,
                _ => null,
            };
            if (string.IsNullOrWhiteSpace(name))
                continue;
            var username = entity switch
            {
                User user => user.MainUsername,
                Channel channel => channel.MainUsername,
                _ => null,
            };
            bool archived = dialog.folder_id == 1;
            var membership = folders?.Where(folder => InFolder(folder, peer, dialog, entity, archived, now))
                .Select(folder => folder.ID).ToArray();
            bool? forum = entity is Channel channelInfo && !channelInfo.flags.HasFlag(Channel.Flags.min)
                ? channelInfo.flags.HasFlag(Channel.Flags.forum) : null;
            int? count = entity switch
            {
                Chat group when group.participants_count >= 0 => group.participants_count,
                Channel channelCount when channelCount.flags.HasFlag(Channel.Flags.has_participants_count) &&
                    channelCount.participants_count >= 0 => channelCount.participants_count,
                _ => null,
            };
            bool? broadcast = entity is Channel channelKind && !channelKind.flags.HasFlag(Channel.Flags.min)
                ? channelKind.flags.HasFlag(Channel.Flags.broadcast) : null;
            chats.Add(new DiscoveredTelegramChat(peer, name, username, archived, membership, forum, count, broadcast));
        }
        return chats;
    }

    private static bool InFolder(DialogFilterBase folder, TelegramPeer peer, Dialog dialog, IPeerInfo? entity, bool archived, DateTime now)
    {
        bool HasPeer(IEnumerable<InputPeer>? peers) => peers?.Any(item => item switch
        {
            InputPeerUser user => peer.Kind == TelegramPeerKind.User && peer.Id == user.user_id,
            InputPeerChat chat => peer.Kind == TelegramPeerKind.Group && peer.Id == chat.chat_id,
            InputPeerChannel channel => peer.Kind == TelegramPeerKind.Channel && peer.Id == channel.channel_id,
            _ => false,
        }) == true;
        if (folder is DialogFilter filter && HasPeer(filter.exclude_peers))
            return false;
        if (HasPeer(folder.PinnedPeers) || HasPeer(folder.IncludePeers))
            return true;
        if (folder is not DialogFilter dynamic)
            return false;
        var flags = dynamic.flags;
        if (flags.HasFlag(DialogFilter.Flags.exclude_archived) && archived ||
            flags.HasFlag(DialogFilter.Flags.exclude_read) && dialog.unread_count == 0 && !dialog.flags.HasFlag(Dialog.Flags.unread_mark) ||
            flags.HasFlag(DialogFilter.Flags.exclude_muted) && dialog.notify_settings is PeerNotifySettings settings && settings.mute_until > now)
            return false;
        return entity switch
        {
            User user when user.flags.HasFlag(User.Flags.bot) => flags.HasFlag(DialogFilter.Flags.bots),
            User user when user.flags.HasFlag(User.Flags.contact) => flags.HasFlag(DialogFilter.Flags.contacts),
            User => flags.HasFlag(DialogFilter.Flags.non_contacts),
            Channel channel when channel.flags.HasFlag(Channel.Flags.broadcast) => flags.HasFlag(DialogFilter.Flags.broadcasts),
            ChatBase => flags.HasFlag(DialogFilter.Flags.groups),
            _ => false,
        };
    }

    private static string? UserName(User user)
    {
        string name = $"{user.first_name} {user.last_name}".Trim();
        return name.Length == 0 ? user.MainUsername : name;
    }

    private sealed record DialogPosition(TelegramPeer Peer, InputPeer Input, int MessageId, DateTime Date);
}
