using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Dialog of the client directory: the 2 s polling stops once the step is finished.</summary>
[TestFixture]
public sealed class ClientDirectoryDialogTests
{
    [Test]
    public void Tick_WhenStateReady_ShouldStopTheTimer() =>
        Assert.Multiple(() =>
        {
            Assert.That(ClientDirectoryRules.PollingDone(new ClientDirectoryStateDto { Ready = true, PortalConnected = true }, false, false), Is.True,
                "annuaire prêt, portail branché");
            Assert.That(ClientDirectoryRules.PollingDone(new ClientDirectoryStateDto { Ready = true }, false, false), Is.False, "en attente du portail");
            Assert.That(ClientDirectoryRules.PollingDone(new ClientDirectoryStateDto(), true, true), Is.True, "secret renouvelé");
            Assert.That(ClientDirectoryRules.PollingDone(new ClientDirectoryStateDto { Ready = true, PortalConnected = true }, true, false), Is.False,
                "renouvellement en cours");
        });
}
