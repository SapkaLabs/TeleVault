namespace TeleVault.Platform;

public interface ITrayIcon : IDisposable
{
    bool IsSupported { get; }
    bool Visible { set; }
}

public interface IEndSessionNotification
{
    event Action Ending;
    void ExitMessageLoop();
}
