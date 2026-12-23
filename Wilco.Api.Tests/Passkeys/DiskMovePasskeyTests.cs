using Entities.Models;
using Entities.Services;
using Wilco.Connecteur.Zone.Passkeys;

namespace Wilco.Api.Tests.Passkeys;

/// <summary>Moving disks in production: the passkey signed by the window allows the job to start, for a VM as for a container.</summary>
[TestFixture]
public sealed class DiskMovePasskeyTests
{
    private const string Alice = "oid-alice";

    [TestCase(GuestType.Qemu, 104, "qemu/104")]
    [TestCase(GuestType.Lxc, 205, "lxc/205")]
    public void Passkey_WhenTheDiskMoveJobStarts_ShouldBindToTheSignedScope(GuestType type, int vmId, string target)
    {
        var plan = DiskMovePlanner.Passkey(type, vmId);
        var jobNumber = OperationCodes.ForTool(ToolIds.DiskMove) + "1.26A-1";
        var registry = new RegistrePortees(TimeProvider.System);
        registry.Enregistrer(new PorteePasskey("local", "dc-prod", Alice, plan.Gestures, plan.Targets, plan.Count, DateTimeOffset.UtcNow.AddMinutes(5), null));

        var bound = registry.LierAuJob(Alice, "dc-prod", jobNumber, "job-1", DateTimeOffset.UtcNow.AddHours(1));

        Assert.Multiple(() =>
        {
            Assert.That(plan.Gestures, Is.EqualTo(new[] { OperationCodes.ForTool(ToolIds.DiskMove).ToString() }), "un seul geste : le job");
            Assert.That(plan.Count, Is.EqualTo(1), "une seule opération");
            Assert.That(plan.Targets, Is.EqualTo(new[] { target }));
            Assert.That(bound, Is.Null, "le job se lie à la portée signée");
        });
    }

    [Test]
    public void PerActionPlan_WhenTheGuestIsAContainer_ShouldNotCoverTheDiskMoveJob()
    {
        var plan = PasskeyPlan.ForGuest(GuestType.Lxc, 205, AuditActions.MoveDisk);
        var registry = new RegistrePortees(TimeProvider.System);
        registry.Enregistrer(new PorteePasskey("local", "dc-prod", Alice, plan.Gestures, plan.Targets, plan.Count, DateTimeOffset.UtcNow.AddMinutes(5), null));

        Assert.That(registry.LierAuJob(Alice, "dc-prod", OperationCodes.ForTool(ToolIds.DiskMove) + "1.26A-1", "job-1", DateTimeOffset.UtcNow.AddHours(1)), Is.Not.Null,
            "un plan par action d'un conteneur porte l'objet conteneur : le job de déplacement n'y est pas lié");
    }
}
