using TeleVault.Platform.Windows;
using System.Collections.Immutable;
using System.Runtime.Versioning;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using TeleVault.Worker;
using TeleVault.Worker.Storage;
using TeleVault.Worker.Telegram;

namespace TeleVault.ReaderBrowserFixture;

[SupportedOSPlatform("windows")]
internal static partial class Program
{
    private static async Task<int> Main(string[] args)
    {
        if (args is ["media-agent", .. var report])
            return await RunMediaAgentAsync(report);
        if (args is ["service-contract"])
            return await RunServiceContractAsync();
        if (args is ["benchmark", ..])
            return await RunBenchmarkAsync(args[1..]);

        bool preview = args is ["own-message-preview", _];
        if (preview)
            args = args[1..];
        if (args is not [string assets] || !File.Exists(Path.Combine(assets, "index.html")))
        {
            Console.Error.WriteLine("Pass the reader asset directory from the packaged candidate.");
            return 2;
        }

        var root = Directory.CreateTempSubdirectory("TeleVault-reader-browser-");
        try
        {
            var profile = new LocalArchive(Path.Combine(root.FullName, "profile"), new DpapiSecretProtector(), new WindowsArchiveFiles(), new WindowsArchiveWriterLease());
            await using var host = new ArchiveWorkerHost(services =>
            {
                profile.RegisterArchive(services);
                if (preview)
                    services.AddSingleton<TimeProvider>(new PreviewClock());
                services.RemoveAll<TelegramAccounts>();
                services.AddSingleton(provider =>
                {
                    var mounted = provider.GetRequiredService<LocalArchive.MountedArchive>();
                    if (preview)
                        SeedOwnMessagePreview(mounted.Metadata);
                    return new TelegramAccounts(mounted.Metadata, (owner, _) => new SyntheticSource(owner.Account.AccountId),
                        media: new ArchiveMediaDownloader(mounted.Metadata, mounted.BinaryStore,
                            downloadService: provider.GetRequiredService<DownloadService>()));
                });
                profile.RegisterBrowser(services, assets);
            });
            await host.StartAsync();
            await SendLaunchAsync(host);
            while (await Console.In.ReadLineAsync() is { } command)
            {
                switch (command)
                {
                    case "open":
                        await SendLaunchAsync(host);
                        break;
                    case "restart":
                        await host.StopAsync();
                        await host.StartAsync();
                        await SendLaunchAsync(host);
                        break;
                    case "exit":
                        return 0;
                    default:
                        return 2;
                }
            }
            return 0;
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    private static async Task SendLaunchAsync(ArchiveWorkerHost host)
    {
        var launch = await host.MintBrowserLaunchAsync() ?? throw new InvalidOperationException("The synthetic reader did not start.");
        Console.WriteLine("TV_READER " + JsonSerializer.Serialize(new { url = launch.AbsoluteUri }));
    }

    private sealed partial class SyntheticSource(long account) : ITelegramAccountClient, ITelegramLiveSource, ITelegramHistorySource,
        ITelegramOriginalSource, IOwnMessagePreviewSource, IOwnMessageCleanupSource
    {
        private static readonly TelegramPeer Group = new(TelegramPeerKind.Group, 555);
        private static readonly DateTime SourceDate = DateTime.UnixEpoch.AddDays(3);
        private static readonly byte[] Png = Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR4nGNgaPj/HwAEggJ/59habAAAAABJRU5ErkJggg==");

        public Task<TelegramLoginReply> SendCodeAsync(string phone) => Reply(new TelegramLoginReply.Code(
            new TelegramCodePrompt(TelegramCodeDelivery.Telegram, 5, TelegramCodeDelivery.Sms, DateTimeOffset.UnixEpoch)));

        public Task<TelegramLoginReply> ResendCodeAsync() => Reply(new TelegramLoginReply.Code(
            new TelegramCodePrompt(TelegramCodeDelivery.Sms, 6, null, null)));

        public Task<TelegramLoginReply> SubmitCodeAsync(string code) => Reply(code switch
        {
            "00000" => new TelegramLoginReply.Failed(TelegramLoginProblem.CodeExpired),
            "111111" => new TelegramLoginReply.Password(),
            "22222" => new TelegramLoginReply.Authorized(700 + account),
            _ => new TelegramLoginReply.Failed(TelegramLoginProblem.InvalidCode),
        });

        public Task<TelegramLoginReply> SubmitPasswordAsync(string password) => Reply(password == "synthetic fixture only"
            ? new TelegramLoginReply.Authorized(700 + account) : new TelegramLoginReply.Failed(TelegramLoginProblem.WrongPassword));

        public Task<TelegramLoginReply> VerifyAsync() => Reply(new TelegramLoginReply.Authorized(700 + account));
        public Task<TelegramLoginReply> RevokeAsync(bool unconfirmedLogin) => Reply(new TelegramLoginReply.Revoked());
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        public Task<bool> DiscoverAsync(bool restart, Func<IReadOnlyList<DiscoveredTelegramChat>, bool> publish)
        {
            if (restart)
            {
                publish([new DiscoveredTelegramChat(Group, "Sketchbook"),
                    new DiscoveredTelegramChat(new TelegramPeer(TelegramPeerKind.User, 556), "Sketchbook")]);
                return Task.FromResult(true);
            }
            publish([new DiscoveredTelegramChat(new TelegramPeer(TelegramPeerKind.Group, 557), "Later discovery")]);
            return Task.FromResult(false);
        }

        public Task<TelegramCommonPosition> ReadCommonPositionAsync() => Task.FromResult(new TelegramCommonPosition(10, 0, 1, SourceDate));

        public Task<TelegramDifferencePage<TelegramCommonPosition>> ReadCommonDifferenceAsync(TelegramCommonPosition saved)
        {
            if (saved.Pts >= 11)
                return Task.FromResult(new TelegramDifferencePage<TelegramCommonPosition>(saved, [], false));

            var media = new CapturedMedia(CapturedMediaKind.Photo, 301, "image/png", "Synthetic.png", Png.Length, [1]);
            var present = new PresentMessage(account == 1 ? "Pebble from Fixture A" : "Pebble from Fixture B",
                [media], SentAt: 259200);
            var observation = new MessageObservation(Group, 17, new SourceTransition(0, 11), [11], present);
            return Task.FromResult(new TelegramDifferencePage<TelegramCommonPosition>(saved with { Pts = 11 }, [observation], false));
        }

        public Task<TelegramChannelRead?> ReadChannelAsync(TelegramPeer channel, int? saved, ImmutableArray<byte> peers) =>
            Task.FromResult<TelegramChannelRead?>(null);

        public Task<TelegramHistoryPage> ReadHistoryAsync(TelegramHistoryRequest request, ImmutableArray<byte> protectedPeers)
        {
            if (request.Before != 0 || request.Peer != Group)
                return Task.FromResult(new TelegramHistoryPage(request, 0, request.UpperBound, []));
            var older = new MessageObservation(Group, 16, null, [16], new PresentMessage("Earlier fixture message", []));
            return Task.FromResult(new TelegramHistoryPage(request, 16, 17, [older]));
        }

        public Task<TelegramOriginalChunk> ReadOriginalChunkAsync(TelegramOriginalRequest request, long offset) =>
            Task.FromResult(new TelegramOriginalChunk(Png, true, [1]));

        private static Task<TelegramLoginReply> Reply(TelegramLoginReply reply) => Task.FromResult(reply);
    }
}
