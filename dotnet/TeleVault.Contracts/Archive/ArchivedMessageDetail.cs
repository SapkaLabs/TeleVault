using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TeleVault.Worker.Storage;

[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(ArchivedMessageDetail.Poll), "poll")]
[JsonDerivedType(typeof(ArchivedMessageDetail.Location), "location")]
[JsonDerivedType(typeof(ArchivedMessageDetail.Contact), "contact")]
[JsonDerivedType(typeof(ArchivedMessageDetail.WebPreview), "web_preview")]
[JsonDerivedType(typeof(ArchivedMessageDetail.Special), "special")]
[JsonDerivedType(typeof(ArchivedMessageDetail.Service), "service")]
internal abstract record ArchivedMessageDetail
{
    internal sealed record Poll(string? Question, bool? Quiz, bool? Closed, IReadOnlyList<PollChoice> Choices,
        PollResultsSnapshot? Results) : ArchivedMessageDetail;

    internal sealed record Location(bool Live, double? Latitude, double? Longitude, int? AccuracyMeters, long? ExpiresAt,
        string? Venue, string? Address, int? MapPosition = null, long? MapPositionAt = null) : ArchivedMessageDetail;

    internal sealed record Contact(string? First, string? Last, string? Phone, string? Vcard) : ArchivedMessageDetail;

    internal sealed record WebPreview(string? Site, string? Title, string? Description, string? Url, int? ImagePosition) : ArchivedMessageDetail;

    internal sealed record Special(ArchivedSpecialMedia Media, string? Title = null, string? Description = null,
        long? Amount = null, string? Unit = null, long? EndsAt = null) : ArchivedMessageDetail;

    internal sealed record Service(ArchivedServiceKind Event, string? Title = null, string? RelatedId = null) : ArchivedMessageDetail;
}

internal sealed record PollChoice(string Key, string Text);
internal sealed record PollVotes(string Key, int? Count, bool? Correct);
internal sealed record PollResultsSnapshot(int? Total, IReadOnlyList<PollVotes> Votes);
internal enum ArchivedSpecialMedia { Dice, Invoice, Story, Giveaway, GiveawayResults, Game, Unknown }
internal enum ArchivedServiceKind { Created, TitleChanged, Joined, Left, PhotoChanged, PhotoRemoved, Pinned, Migration, Other }

internal static class ArchivedDetailJson
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.General)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower, allowIntegerValues: false) },
    };

    internal static string Write(ArchivedMessageDetail detail) => JsonSerializer.Serialize(detail, Options);

    internal static ArchivedMessageDetail? Read(string? detail) => detail is null ? null
        : JsonSerializer.Deserialize<ArchivedMessageDetail>(detail, Options);
}
