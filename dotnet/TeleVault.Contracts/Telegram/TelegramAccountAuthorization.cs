using System.Text.Json;
using System.Text.Json.Serialization;
using TeleVault.Worker.Storage;

namespace TeleVault.Worker.Telegram;

internal sealed record TelegramAccountSnapshot(AccountArchive Scope, string Name, TelegramAccountAuthorization Authorization,
    bool ErasurePending = false);

internal sealed record TelegramAccountAuthorization(
    long Generation, Guid? Attempt, Guid? Registration, long? TelegramUser, bool WasPaused,
    bool UnconfirmedLogin, TelegramAccountPhase Phase, long Revision = 0)
{
    internal static TelegramAccountAuthorization Initial { get; } =
        new(0, null, null, null, false, false, new TelegramAccountPhase.Disconnected());
}

internal sealed record TelegramAccountProblem(
    TelegramLoginProblem Kind,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? RetryAt = null);

[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(TelegramAccountPhase.Disconnected), "disconnected")]
[JsonDerivedType(typeof(TelegramAccountPhase.Requesting), "requesting")]
[JsonDerivedType(typeof(TelegramAccountPhase.Code), "code")]
[JsonDerivedType(typeof(TelegramAccountPhase.Password), "password")]
[JsonDerivedType(typeof(TelegramAccountPhase.Checking), "checking")]
[JsonDerivedType(typeof(TelegramAccountPhase.Connected), "connected")]
[JsonDerivedType(typeof(TelegramAccountPhase.Interrupted), "interrupted")]
[JsonDerivedType(typeof(TelegramAccountPhase.Revoking), "revoking")]
internal abstract record TelegramAccountPhase
{
    internal sealed record Disconnected : TelegramAccountPhase;
    internal sealed record Requesting : TelegramAccountPhase;
    internal sealed record Code(TelegramCodePrompt Prompt, TelegramAccountProblem? Problem = null) : TelegramAccountPhase;
    internal sealed record Password(TelegramAccountProblem? Problem = null) : TelegramAccountPhase;
    internal sealed record Checking : TelegramAccountPhase;
    internal sealed record Connected(bool Paused,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? CaptureRetryAt = null) : TelegramAccountPhase;
    internal sealed record Interrupted(TelegramAccountProblem Problem) : TelegramAccountPhase;
    internal sealed record Revoking(TelegramAccountProblem? Problem = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool IdentityMismatch = false) : TelegramAccountPhase;
}

/// <summary>Encodes the structured login phase for storage and browser delivery.</summary>
internal static class TelegramAuthorizationJson
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        Converters =
        {
            new JsonStringEnumConverter<TelegramLoginProblem>(JsonNamingPolicy.SnakeCaseLower, allowIntegerValues: false),
            new JsonStringEnumConverter<TelegramCodeDelivery>(JsonNamingPolicy.SnakeCaseLower, allowIntegerValues: false),
            new UnixSeconds(),
        },
    };

    internal static JsonElement WritePhase(TelegramAccountPhase phase) => JsonSerializer.SerializeToElement(phase, Options);

    internal static TelegramAccountPhase ReadPhase(string encoded)
    {
        try
        {
            return JsonSerializer.Deserialize<TelegramAccountPhase>(encoded, Options)
                ?? throw new InvalidDataException("The archive contains an invalid Telegram authorization phase.");
        }
        catch (JsonException error)
        {
            throw new InvalidDataException("The archive contains an invalid Telegram authorization phase.", error);
        }
    }

    private sealed class UnixSeconds : JsonConverter<DateTimeOffset>
    {
        public override DateTimeOffset Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            reader.TokenType == JsonTokenType.Number && reader.TryGetInt64(out long seconds) &&
            seconds is >= 0 and <= 253402300799
                ? DateTimeOffset.FromUnixTimeSeconds(seconds) : throw new JsonException("Expected a UTC timestamp in seconds.");

        public override void Write(Utf8JsonWriter writer, DateTimeOffset value, JsonSerializerOptions options) =>
            writer.WriteNumberValue(value.ToUnixTimeSeconds());
    }
}
