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

    public bool ReadStatisticsMenuHidden(long workspace, long user) => _database.Read(db =>
        PersonalSettings(db, new(workspace), new(user)).Select(row => row.StatisticsMenuHidden).SingleOrDefault());

    public void WriteStatisticsMenuHidden(long workspace, long user, bool hidden) => Write(db =>
        EnsurePersonalSettings(db, new(workspace), new(user)).StatisticsMenuHidden = hidden);

    private static ReaderPersonalSettings EnsurePersonalSettings(ArchiveDbContext db, WorkspaceId workspace, ApplicationUserId user) =>
        PersonalSettings(db, workspace, user).SingleOrDefault() ??
        db.Add(new ReaderPersonalSettings { WorkspaceId = workspace, UserId = user }).Entity;

    private static IQueryable<ReaderPersonalSettings> PersonalSettings(ArchiveDbContext db, WorkspaceId workspace, ApplicationUserId user) =>
        db.InWorkspace<ReaderPersonalSettings>(workspace).Where(row => row.UserId == user);
}
