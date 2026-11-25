using TeleVault.Worker.Storage;

namespace TeleVault.Data;

internal sealed partial class ArchiveOperations
{
    public ReaderWallpaper ReadWallpaper(long workspace, long user) => _database.Read(db =>
        PersonalSettings(db, new(workspace), new(user)).Select(row => new ReaderWallpaper(row.Wallpaper, row.WallpaperMime, row.WallpaperImage))
            .SingleOrDefault() ?? ReaderWallpaper.Plain);

    public void WriteWallpaper(long workspace, long user, ReaderWallpaper value) => Write(db =>
    {
        var row = EnsurePersonalSettings(db, new(workspace), new(user));
        row.Wallpaper = value.Kind;
        row.WallpaperMime = value.Mime;
        row.WallpaperImage = value.Image;
    });

    public bool ReadNotifications(long workspace, long user) => _database.Read(db =>
        PersonalSettings(db, new(workspace), new(user)).Select(row => row.Notifications).SingleOrDefault());

    public void WriteNotifications(long workspace, long user, bool enabled) => Write(db =>
        EnsurePersonalSettings(db, new(workspace), new(user)).Notifications = enabled);

    public ReaderStatisticsPreference ReadStatisticsPreference(long workspace, long user) => _database.Read(db =>
        PersonalSettings(db, new(workspace), new(user))
            .Select(row => new ReaderStatisticsPreference(row.StatisticsMenuHidden, row.StatisticsRefreshMinutes)).SingleOrDefault() ?? new());

    public void WriteStatisticsPreference(long workspace, long user, ReaderStatisticsPreferenceChange value) => Write(db =>
    {
        var row = EnsurePersonalSettings(db, new(workspace), new(user));
        if (value.HideMenu is { } hidden)
            row.StatisticsMenuHidden = hidden;
        if (value.RefreshMinutes is { } minutes)
            row.StatisticsRefreshMinutes = minutes;
    });

    private static ReaderPersonalSettings EnsurePersonalSettings(ArchiveDbContext db, WorkspaceId workspace, ApplicationUserId user) =>
        PersonalSettings(db, workspace, user).SingleOrDefault() ??
        db.Add(new ReaderPersonalSettings { WorkspaceId = workspace, UserId = user }).Entity;

    private static IQueryable<ReaderPersonalSettings> PersonalSettings(ArchiveDbContext db, WorkspaceId workspace, ApplicationUserId user) =>
        db.InWorkspace<ReaderPersonalSettings>(workspace).Where(row => row.UserId == user);
}
