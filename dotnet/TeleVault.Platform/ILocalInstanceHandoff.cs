using TeleVault.Worker;

namespace TeleVault.Platform;

public enum ResidentCommand : byte { Activate = 1, ReadLevel = 4, SetLevel = 5 }

public readonly record struct ResidentRequest(ResidentCommand Command, Guid Launch, Guid Request,
    DiagnosticLevel Level = DiagnosticLevel.Trace);

public interface ILocalInstanceHandoff
{
    /// <summary>Acquires local ownership or sends the request to the verified resident instance.</summary>
    ILocalInstance? Open(ResidentRequest? request, out DiagnosticLevel? level);
}

public interface ILocalInstance : IDisposable
{
    void Listen(Func<ResidentRequest, DiagnosticLevel?> handle);
}
