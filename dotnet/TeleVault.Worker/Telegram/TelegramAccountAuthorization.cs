using System.Text.Json;
using System.Text.Json.Serialization;
using TeleVault.Worker.Storage;

namespace TeleVault.Worker.Telegram;

internal sealed record TelegramAccountSnapshot(AccountArchive Scope, string Name, TelegramAccountAuthorization Authorization);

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
    internal sealed record Connected(bool Paused) : TelegramAccountPhase;
    internal sealed record Interrupted(TelegramAccountProblem Problem) : TelegramAccountPhase;
    internal sealed record Revoking(TelegramAccountProblem? Problem = null) : TelegramAccountPhase;
}

/// <summary>The durable record format also reads the state written by the Rust executable.</summary>
internal static class TelegramAuthorizationJson
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        AllowOutOfOrderMetadataProperties = true,
        Converters =
        {
            new JsonStringEnumConverter<TelegramLoginProblem>(JsonNamingPolicy.SnakeCaseLower, allowIntegerValues: false),
            new JsonStringEnumConverter<TelegramCodeDelivery>(JsonNamingPolicy.SnakeCaseLower, allowIntegerValues: false),
            new CompactGuid(),
            new UnixSeconds(),
        },
    };

    internal static string Write(TelegramAccountAuthorization authorization) => JsonSerializer.Serialize(authorization, Options);

    internal static JsonElement WritePhase(TelegramAccountPhase phase) => JsonSerializer.SerializeToElement(phase, Options);

    internal static TelegramAccountAuthorization Read(string encoded)
    {
        try
        {
            var record = JsonSerializer.Deserialize<TelegramAccountAuthorization>(encoded, Options);
            return record is { Phase: not null, Generation: >= 0, Revision: >= 0 }
                ? record
                : throw new InvalidDataException("The archive contains an invalid Telegram authorization record.");
        }
        catch (JsonException error)
        {
            throw new InvalidDataException("The archive contains an invalid Telegram authorization record.", error);
        }
    }

    private sealed class CompactGuid : JsonConverter<Guid>
    {
        public override Guid Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            reader.TokenType == JsonTokenType.String && Guid.TryParseExact(reader.GetString(), "N", out Guid value)
                ? value : throw new JsonException("Expected a compact authorization identifier.");

        public override void Write(Utf8JsonWriter writer, Guid value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value.ToString("N"));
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
