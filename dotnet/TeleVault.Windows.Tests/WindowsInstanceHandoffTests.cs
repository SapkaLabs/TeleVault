using System.IO.Pipes;
using System.Security.Principal;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TeleVault.Platform;
using TeleVault.Platform.Windows;

namespace TeleVault.Worker.Tests;

[TestClass]
[DoNotParallelize]
public sealed class WindowsInstanceHandoffTests
{
    [TestMethod]
    public void ResidentAcceptsActivationAfterAClientDisconnectsBeforeListening()
    {
        var handoff = new WindowsInstanceHandoff();
        using var resident = handoff.Open(null, out _);
        Assert.IsNotNull(resident);

        using (var identity = WindowsIdentity.GetCurrent())
        using (var early = new NamedPipeClientStream(".", $"TeleVault.DotNet.{identity.User!.Value}.v1",
                   PipeDirection.InOut, PipeOptions.None, TokenImpersonationLevel.Identification))
        {
            early.Connect(2_000);
        }

        var expected = new ResidentRequest(ResidentCommand.Activate, Guid.NewGuid(), Guid.NewGuid(), default);
        ResidentRequest? received = null;
        resident.Listen(command =>
        {
            received = command;
            return null;
        });
        using var duplicate = handoff.Open(expected, out _);
        Assert.IsNull(duplicate);
        Assert.AreEqual(expected, received);
    }
}
