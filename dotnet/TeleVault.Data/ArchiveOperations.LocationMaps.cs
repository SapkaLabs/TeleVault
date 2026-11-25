using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using TeleVault.Worker.Storage;

namespace TeleVault.Data;

internal sealed partial class ArchiveOperations
{
    private static Dictionary<long, ReaderLocationMap> ReadEarlierLocationMaps(ArchiveDbContext db, AccountArchive scope,
        IReadOnlyList<ReaderMessage> rows, Dictionary<ObservationId, IReadOnlyList<ReaderMedia>> media)
    {
        var requested = rows.Where(row => !row.Deleted && row.Detail is ArchivedMessageDetail.Location { Live: true } location &&
            (location.MapPosition is not >= 0 || media.GetValueOrDefault(new(row.Observation))?.Any(asset =>
                asset.Position == location.MapPosition && asset.State == ReaderMediaAvailability.Available &&
                asset.Preview is "image/jpeg" or "image/png" or "image/webp") != true))
            .Select(row => row.Observation).Distinct().ToArray();
        if (requested.Length == 0)
            return [];

        // Look up the closest earlier observation through the account/message/observation index.
        // Its own detail record identifies the exact attachment position.
        return db.Database.SqlQuery<EarlierLocationMap>($"""
            SELECT current.Id AS CurrentObservation, asset.Id AS Media,
                json_extract(previous.Detail, '$.latitude') AS Latitude,
                json_extract(previous.Detail, '$.longitude') AS Longitude,
                json_extract(previous.Detail, '$.map_position_at') AS PositionAt, batch.ObservedAt,
                COALESCE(asset.Width, verified.VerifiedWidth) AS Width,
                COALESCE(asset.Height, verified.VerifiedHeight) AS Height
            FROM json_each({JsonSerializer.Serialize(requested)}) AS requested
            JOIN MessageObservationRow AS current ON current.WorkspaceId = {scope.WorkspaceId}
                AND current.AccountId = {scope.AccountId} AND current.Id = requested.value
            JOIN MediaRevision AS asset ON asset.WorkspaceId = current.WorkspaceId AND asset.AccountId = current.AccountId
                AND asset.Id = (
                    SELECT image.Id FROM MessageObservationRow AS old
                    JOIN MediaRevision AS image ON image.WorkspaceId = old.WorkspaceId AND image.AccountId = old.AccountId
                        AND image.ObservationId = old.Id AND image.Position = json_extract(old.Detail, '$.map_position')
                    JOIN MediaAcquisition AS available ON available.WorkspaceId = image.WorkspaceId AND available.AccountId = image.AccountId
                        AND available.MediaId = image.Id
                    WHERE old.WorkspaceId = current.WorkspaceId AND old.AccountId = current.AccountId
                        AND old.MessageId = current.MessageId AND old.Id < current.Id AND NOT old.Deleted
                        AND old.Disposition = {(int)ObservationDisposition.Current}
                        AND json_extract(old.Detail, '$.kind') = 'location'
                        AND json_extract(old.Detail, '$.latitude') BETWEEN -90 AND 90
                        AND json_extract(old.Detail, '$.longitude') BETWEEN -180 AND 180
                        AND available.Phase = {(int)MediaRecoveryPhase.Available} AND NOT available.Damaged
                        AND available.Preview IN ({(int)OriginalPreviewType.Jpeg}, {(int)OriginalPreviewType.Png}, {(int)OriginalPreviewType.Webp})
                    ORDER BY old.Id DESC LIMIT 1)
            JOIN MessageObservationRow AS previous ON previous.WorkspaceId = asset.WorkspaceId AND previous.AccountId = asset.AccountId
                AND previous.Id = asset.ObservationId
            JOIN CaptureBatch AS batch ON batch.WorkspaceId = previous.WorkspaceId AND batch.AccountId = previous.AccountId AND batch.Id = previous.BatchId
            JOIN MediaAcquisition AS verified ON verified.WorkspaceId = asset.WorkspaceId AND verified.AccountId = asset.AccountId AND verified.MediaId = asset.Id
            """).AsEnumerable().ToDictionary(row => row.CurrentObservation,
                row => new ReaderLocationMap(row.Media, row.Latitude, row.Longitude, row.PositionAt, row.ObservedAt, row.Width, row.Height));
    }

    private sealed record EarlierLocationMap(long CurrentObservation, long Media, double Latitude, double Longitude,
        long? PositionAt, long ObservedAt, int? Width, int? Height);
}
