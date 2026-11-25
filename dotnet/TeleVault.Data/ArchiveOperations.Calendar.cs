using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using TeleVault.Worker.Storage;

namespace TeleVault.Data;

internal sealed partial class ArchiveOperations
{
    public ReaderCalendar ReadReaderCalendar(AccountArchive scope, long chat, DateOnly month, TimeZoneInfo zone, int? topic,
        long? applicationUser = null)
    {
        var first = new DateOnly(month.Year, month.Month, 1);
        int count = DateTime.DaysInMonth(first.Year, first.Month);
        var boundaries = Enumerable.Range(0, count + 1).Select(i => DayStart(first.AddDays(i), zone)).ToArray();
        var days = JsonSerializer.Serialize(Enumerable.Range(0, count).Select(i => new[]
        {
            boundaries[i], boundaries[i + 1],
        }));
        return _database.Read(db =>
        {
            RequireChat(db, scope, chat);
            var route = ReadRoute(db, scope, chat, PermittedPeers(db, scope, applicationUser));
            int? selected = ResolveTopic(db, scope, chat, topic);
            long nearby = selected is null ? route.Other?.Value ?? chat : chat;
            // Probe the scoped timestamp index once per day in a single read transaction.
            var captured = db.Database.SqlQuery<int>($"""
                SELECT day.key + 1 AS Value
                FROM json_each({days}) AS day
                WHERE EXISTS (
                    SELECT 1 FROM CurrentConversation AS row
                    WHERE row.WorkspaceId = {scope.WorkspaceId} AND row.AccountId = {scope.AccountId}
                        AND row.PeerId IN ({chat}, {nearby})
                        AND ({selected} IS NULL OR row.TopicId = {selected} OR
                            ({selected} = {CapturedForumTopic.GeneralId} AND row.TopicId IS NULL))
                        AND row.SentAt >= json_extract(day.value, '$[0]')
                        AND row.SentAt < json_extract(day.value, '$[1]'))
                ORDER BY day.key
                """).ToArray();
            return new ReaderCalendar(captured);
        });
    }

    public ReaderCalendarJump FindReaderCalendarAnchor(AccountArchive scope, long chat, DateOnly? day, TimeZoneInfo zone, int? topic,
        long? applicationUser = null) =>
        _database.Read(db =>
        {
            RequireChat(db, scope, chat);
            var route = ReadRoute(db, scope, chat, PermittedPeers(db, scope, applicationUser));
            var conversation = InTopic(Conversation(db, route), chat, ResolveTopic(db, scope, chat, topic));
            if (day is not { } date)
            {
                var oldest = ConversationEdge(conversation, route, oldest: true);
                return new ReaderCalendarJump(oldest?.Anchor, oldest?.SentAt, false);
            }
            var rows = conversation.Where(row => row.SentAt >= DayStart(date, zone)).OrderBy(row => row.SentAt)
                .ThenBy(row => row.PeerId != route.First).ThenBy(row => row.SourceId);
            var result = rows.Select(row => new { row.PeerId, row.SourceId, row.SentAt }).FirstOrDefault();
            return result is null ? new ReaderCalendarJump(null, null, false)
                : new(new ReaderAnchor(result.PeerId.Value, result.SourceId.Value), result.SentAt,
                    result.SentAt >= DayStart(date.AddDays(1), zone));
        });

    private static long DayStart(DateOnly day, TimeZoneInfo zone)
    {
        var local = day.ToDateTime(TimeOnly.MinValue);
        while (zone.IsInvalidTime(local))
            local = local.AddMinutes(1);
        var offset = zone.IsAmbiguousTime(local) ? zone.GetAmbiguousTimeOffsets(local).Max() : zone.GetUtcOffset(local);
        return new DateTimeOffset(local, offset).ToUnixTimeSeconds();
    }
}
