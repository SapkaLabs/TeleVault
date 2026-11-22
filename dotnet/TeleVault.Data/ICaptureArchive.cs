namespace TeleVault.Worker.Storage;

internal interface ICaptureArchive
{
    LiveResume ReadLiveResume(AccountArchive scope);
    CaptureCommit CommitLive(LiveCaptureBatch batch);
}
