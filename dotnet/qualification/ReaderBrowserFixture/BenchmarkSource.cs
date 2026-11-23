using System.Collections.Immutable;
using TeleVault.Worker.Storage;
using TeleVault.Worker.Telegram;

namespace TeleVault.ReaderBrowserFixture;

internal static partial class Program
{
    private sealed class BenchmarkWorkload
    {
        private int _liveTarget = 1;
        private int _backfill;

        internal int LiveTarget => Volatile.Read(ref _liveTarget);
        internal bool Backfill => Volatile.Read(ref _backfill) != 0;

        internal void EnableBackfill() => Volatile.Write(ref _backfill, 1);
        internal void SendLive() => Interlocked.Increment(ref _liveTarget);
    }

    private sealed class BenchmarkSource(long account, BenchmarkWorkload workload)
        : ITelegramAccountClient, ITelegramLiveSource, ITelegramHistorySource, ITelegramOriginalSource
    {
        internal const int HistoryUpperBound = 100_000;
        internal const int HistoryCount = 4096;
        internal const int FirstLive = 110_000;
        internal const int PeerId = 190_000;
#if MVP_BASELINE
        private const int HistoryPageSize = TelegramHistory.PageSize;
#else
        private const int HistoryPageSize = TelegramHistoryLimits.PageSize;
#endif
        private static readonly TelegramPeer Group = new(TelegramPeerKind.Group, PeerId);
        private static readonly DateTime SourceDate = DateTime.UnixEpoch.AddDays(3);
        private static readonly byte[] Png = Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR4nGNgaPj/HwAEggJ/59habAAAAABJRU5ErkJggg==");

        public Task<TelegramLoginReply> SendCodeAsync(string phone) => Task.FromResult<TelegramLoginReply>(
            new TelegramLoginReply.Code(new(TelegramCodeDelivery.Telegram, 5, null, null)));
        public Task<TelegramLoginReply> ResendCodeAsync() => SendCodeAsync("");
        public Task<TelegramLoginReply> SubmitCodeAsync(string code) => VerifyAsync();
        public Task<TelegramLoginReply> SubmitPasswordAsync(string password) => VerifyAsync();
        public Task<TelegramLoginReply> VerifyAsync() => Task.FromResult<TelegramLoginReply>(new TelegramLoginReply.Authorized(800 + account));
        public Task<TelegramLoginReply> RevokeAsync(bool unconfirmedLogin) => Task.FromResult<TelegramLoginReply>(new TelegramLoginReply.Revoked());
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        public Task<bool> DiscoverAsync(bool restart, Func<IReadOnlyList<DiscoveredTelegramChat>, bool> publish)
        {
            publish([new(Group, "Benchmark capture")]);
            return Task.FromResult(false);
        }

        public Task<TelegramCommonPosition> ReadCommonPositionAsync() => Task.FromResult(new TelegramCommonPosition(10, 0, 1, SourceDate));

        public Task<TelegramDifferencePage<TelegramCommonPosition>> ReadCommonDifferenceAsync(TelegramCommonPosition saved)
        {
            int index = saved.Pts - 10;
            if (index >= (account == 2 ? workload.LiveTarget : 1))
                return Task.FromResult(new TelegramDifferencePage<TelegramCommonPosition>(saved, [], false));

            int id = FirstLive + index;
            var media = new CapturedMedia(CapturedMediaKind.Photo, 301, "image/png", "Benchmark.png", Png.Length, [1]);
            var present = new PresentMessage($"Benchmark live {index}", index == 0 ? [media] : [], SentAt: 259200 + index);
            var observation = new MessageObservation(Group, id, new SourceTransition(0, saved.Pts + 1),
                [.. BitConverter.GetBytes(id)], present);
            return Task.FromResult(new TelegramDifferencePage<TelegramCommonPosition>(saved with { Pts = saved.Pts + 1 }, [observation], false));
        }

        public Task<TelegramChannelRead?> ReadChannelAsync(TelegramPeer channel, int? saved, ImmutableArray<byte> peers) =>
            Task.FromResult<TelegramChannelRead?>(null);

        public async Task<TelegramHistoryPage> ReadHistoryAsync(TelegramHistoryRequest request, ImmutableArray<byte> protectedPeers)
        {
            // Hold the source page until the browser and both account captures are ready.
            while (account == 1 && !workload.Backfill)
                await Task.Delay(20);
            if (account != 1 || request.Peer != Group)
                return new(request, 0, request.UpperBound, []);

            int first = (request.Before == 0 ? HistoryUpperBound + 1 : request.Before) - 1;
            int end = Math.Max(HistoryUpperBound - HistoryCount + 1, first - HistoryPageSize + 1);
            var inputs = ImmutableArray.CreateBuilder<CaptureInput>(Math.Max(0, first - end + 1));
            for (int id = first; id >= end; id--)
                inputs.Add(new MessageObservation(Group, id, null, [.. BitConverter.GetBytes(id)], new PresentMessage(
                    $"Benchmark history {id}", [], SentAt: 130000 + id)));
            int next = inputs.Count == 0 ? 0 : end;
            return new(request, next, HistoryUpperBound, inputs.MoveToImmutable());
        }

        public Task<TelegramOriginalChunk> ReadOriginalChunkAsync(TelegramOriginalRequest request, long offset) =>
            Task.FromResult(new TelegramOriginalChunk(Png, true, [1]));
    }
}
