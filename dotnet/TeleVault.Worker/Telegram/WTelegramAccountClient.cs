using System.Globalization;
using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using TL;
using WTelegram;
using static TeleVault.Worker.Telegram.TelegramLoginReply;

namespace TeleVault.Worker.Telegram;

/// <summary>The qualified client for one authorization generation. Its owner serializes login commands.</summary>
[SupportedOSPlatform("windows")]
internal sealed class WTelegramAccountClient : IAsyncDisposable
{
    private readonly Client _client;
    private readonly WindowsTelegramSession _session;
    private readonly TelegramApplicationRegistration _registration;
    private Challenge? _challenge;

    static WTelegramAccountClient()
    {
        // The dependency can log raw RPC and authorization details.
        Helpers.Log = static (_, _) => { };
    }

    internal WTelegramAccountClient(TelegramApplicationRegistration registration, WindowsTelegramSession session)
    {
        _registration = registration;
        _session = session;
        byte[]? saved = session.Load();
        try
        {
            _client = new Client(key => key switch
            {
                "api_id" => registration.ApiId.ToString(CultureInfo.InvariantCulture),
                "api_hash" => registration.ApiHash,
                _ => null,
            }, saved, session.Save)
            {
                FloodRetryThreshold = 0,
            };
        }
        finally
        {
            if (saved is not null)
                CryptographicOperations.ZeroMemory(saved);
        }
    }

    // The application owns the typed challenge and the durable authorization result.
#pragma warning disable CS0618
    internal Task<TelegramLoginReply> SendCodeAsync(string phone) => RunAsync(async () =>
    {
        _challenge = null;
        return ReceiveCode(phone, await _client.Auth_SendCode(phone, _registration.ApiId, _registration.ApiHash, new CodeSettings()));
    }, authorizationPossible: true);

    internal Task<TelegramLoginReply> ResendCodeAsync() => RunAsync(async () =>
    {
        if (_challenge is not CodeChallenge { Prompt.ResendAt: { } resendAt } waiting)
            return new Failed(TelegramLoginProblem.UnsupportedChallenge);
        if (resendAt > DateTimeOffset.UtcNow)
            return new Failed(TelegramLoginProblem.Wait, resendAt);
        return ReceiveCode(waiting.Phone, await _client.Auth_ResendCode(waiting.Phone, waiting.Hash));
    }, authorizationPossible: true);

    internal Task<TelegramLoginReply> SubmitCodeAsync(string code) => RunAsync(async () =>
    {
        if (_challenge is not CodeChallenge waiting)
            return new Failed(TelegramLoginProblem.UnsupportedChallenge);
        try
        {
            return Authorize(await _client.Auth_SignIn(waiting.Phone, waiting.Hash, code));
        }
        catch (RpcException error) when (error.Message == "SESSION_PASSWORD_NEEDED")
        {
            _challenge = new PasswordChallenge(waiting.Phone, waiting.Hash);
            return new Password();
        }
    }, authorizationPossible: true);

    internal Task<TelegramLoginReply> SubmitPasswordAsync(string password) => RunAsync(async () =>
    {
        if (_challenge is not PasswordChallenge)
            return new Failed(TelegramLoginProblem.UnsupportedChallenge);
        var parameters = await _client.Account_GetPassword();
        if (parameters.current_algo is not PasswordKdfAlgoSHA256SHA256PBKDF2HMACSHA512iter100000SHA256ModPow)
            return new Failed(TelegramLoginProblem.UnsupportedChallenge);
        var proof = await Client.InputCheckPassword(parameters, password);
        return Authorize(await _client.Auth_CheckPassword(proof));
    }, authorizationPossible: true);

    internal Task<TelegramLoginReply> VerifyAsync() => RunAsync(async () =>
    {
        if (_client.UserId == 0)
            return new Failed(TelegramLoginProblem.FreshLoginRequired);
        var users = await _client.Users_GetUsers([new InputUserSelf()]);
        return users is [User { id: > 0 } user] && !user.flags.HasFlag(User.Flags.bot)
            ? new Authorized(user.id)
            : new Failed(TelegramLoginProblem.FreshLoginRequired);
    });

    internal async Task<TelegramLoginReply> RevokeAsync(bool unconfirmedLogin)
    {
        // A stale attempt or a lost save cannot authorize capture, but can still need remote revocation.
        bool challengeCancelled = false;
        if (_challenge is { } challenge)
        {
            try
            {
                challengeCancelled = await _client.Auth_CancelCode(challenge.Phone, challenge.Hash);
            }
            catch (RpcException error) when (error.Message is "PHONE_CODE_EXPIRED" or "PHONE_CODE_HASH_INVALID")
            {
                challengeCancelled = !unconfirmedLogin;
            }
            catch (Exception error) when (error is RpcException or WTException or IOException or SocketException)
            {
                // A late login can still be revoked by logging out below.
            }
        }

        try
        {
            await _client.Auth_LogOut();
            ClearChallenge();
            return new Revoked();
        }
        catch (RpcException error) when (IsRevoked(error) && (challengeCancelled || !unconfirmedLogin))
        {
            ClearChallenge();
            return new Revoked();
        }
        catch (RpcException error) when (IsFloodWait(error))
        {
            return ReadRpcFailure(error, DateTimeOffset.UtcNow);
        }
        catch (Exception error) when (error is RpcException or WTException or IOException or SocketException)
        {
            return new Failed(TelegramLoginProblem.RevocationUnconfirmed);
        }
    }
#pragma warning restore CS0618

    private TelegramLoginReply ReceiveCode(string phone, Auth_SentCodeBase reply)
    {
        if (reply is Auth_SentCodeSuccess success)
            return Authorize(success.authorization);
        if (reply is not Auth_SentCode sent || string.IsNullOrEmpty(sent.phone_code_hash))
            return new Failed(TelegramLoginProblem.UnsupportedChallenge);

        if (ReadPrompt(sent, DateTimeOffset.UtcNow) is { } prompt)
        {
            _challenge = new CodeChallenge(phone, sent.phone_code_hash, prompt);
            return new Code(prompt);
        }

        _challenge = new UnsupportedChallenge(phone, sent.phone_code_hash);
        return new Failed(TelegramLoginProblem.UnsupportedChallenge);
    }

    private TelegramLoginReply Authorize(Auth_AuthorizationBase reply)
    {
        if (reply is not Auth_Authorization { user: User { id: > 0 } user } || user.flags.HasFlag(User.Flags.bot))
            return new Failed(TelegramLoginProblem.UnsupportedChallenge);

        long id = _client.LoginAlreadyDone(reply).id;
        ClearChallenge();
        return new Authorized(id);
    }

    private async Task<TelegramLoginReply> RunAsync(Func<Task<TelegramLoginReply>> command, bool authorizationPossible = false)
    {
        try
        {
            _session.ThrowIfSaveFailed();
            var response = await command();
            _session.ThrowIfSaveFailed();
            return response;
        }
        catch (RpcException error)
        {
            return ReadRpcFailure(error, DateTimeOffset.UtcNow);
        }
        catch (Exception error) when (error is WTException or IOException or SocketException or CryptographicException)
        {
            return new Failed(authorizationPossible ? TelegramLoginProblem.OutcomeUnknown : TelegramLoginProblem.ServiceUnavailable);
        }
    }

    private void ClearChallenge() => _challenge = null;

    internal static TelegramCodePrompt? ReadPrompt(Auth_SentCode sent, DateTimeOffset now)
    {
        (TelegramCodeDelivery delivery, int digits) = sent.type switch
        {
            Auth_SentCodeTypeApp app => (TelegramCodeDelivery.Telegram, app.length),
            Auth_SentCodeTypeSms sms => (TelegramCodeDelivery.Sms, sms.length),
            Auth_SentCodeTypeCall call => (TelegramCodeDelivery.Call, call.length),
            _ => (default, 0),
        };
        if (digits is < 1 or > 12)
            return null;

        TelegramCodeDelivery? next = sent.flags.HasFlag(Auth_SentCode.Flags.has_next_type) ? sent.next_type switch
        {
            Auth_CodeType.Sms => TelegramCodeDelivery.Sms,
            Auth_CodeType.Call => TelegramCodeDelivery.Call,
            _ => null,
        } : null;

        DateTimeOffset? resendAt = next.HasValue && sent.flags.HasFlag(Auth_SentCode.Flags.has_timeout) && sent.timeout >= 0
            ? now.AddSeconds(sent.timeout)
            : null;
        return new TelegramCodePrompt(delivery, digits, next, resendAt);
    }

    internal static Failed ReadRpcFailure(RpcException error, DateTimeOffset now) => error.Message switch
    {
        "PHONE_CODE_INVALID" or "PHONE_CODE_EMPTY" => new(TelegramLoginProblem.InvalidCode),
        "PHONE_CODE_EXPIRED" or "PHONE_CODE_HASH_INVALID" => new(TelegramLoginProblem.CodeExpired),
        "PASSWORD_HASH_INVALID" => new(TelegramLoginProblem.WrongPassword),
        "FLOOD_WAIT_X" or "FLOOD_PREMIUM_WAIT_X" when error.X >= 0 => new(TelegramLoginProblem.Wait, now.AddSeconds(error.X)),
        _ when IsRevoked(error) => new(TelegramLoginProblem.FreshLoginRequired),
        _ => new(TelegramLoginProblem.ServiceUnavailable),
    };

    private static bool IsRevoked(RpcException error) => error.Message is
        "AUTH_KEY_UNREGISTERED" or "AUTH_KEY_INVALID" or "SESSION_REVOKED" or "SESSION_EXPIRED";

    private static bool IsFloodWait(RpcException error) =>
        error.X >= 0 && error.Message is "FLOOD_WAIT_X" or "FLOOD_PREMIUM_WAIT_X";

    public async ValueTask DisposeAsync()
    {
        ClearChallenge();
        await _client.DisposeAsync();
    }

    private abstract class Challenge(string phone, string hash)
    {
        internal string Phone { get; } = phone;
        internal string Hash { get; } = hash;
    }

    private sealed class CodeChallenge(string phone, string hash, TelegramCodePrompt prompt) : Challenge(phone, hash)
    {
        internal TelegramCodePrompt Prompt { get; } = prompt;
    }

    private sealed class PasswordChallenge(string phone, string hash) : Challenge(phone, hash);
    private sealed class UnsupportedChallenge(string phone, string hash) : Challenge(phone, hash);
}
