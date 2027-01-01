using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>A backup group is given to another owner only when it can belong to nobody else: otherwise a retention would erase the backups of another VM.</summary>
[TestFixture]
public sealed class PbsOwnerContestedTests
{
    private static readonly PbsWriterDto _Paris = new()
    {
        DatacenterId = "par", DatacenterName = "Paris", Storage = "pbs", Datastore = "backups", Username = "paris@pbs", Server = "pbs"
    };

    private static readonly PbsWriterDto _Metz = _Paris with { DatacenterId = "metz", DatacenterName = "Metz", Username = "metz@pbs" };

    private static GuestSummary Vm(string dc, string name) => new()
    {
        DatacenterId = dc, DatacenterName = name, Node = "pve1", VmId = 150, Name = "web", Type = GuestType.Qemu, Status = "running"
    };

    private static PbsOwnerAlertDto? Alert(string owner, IReadOnlyList<PbsWriterDto> writers, IReadOnlyList<GuestSummary> guests, params string[] unread)
    {
        var blind = unread.ToHashSet(StringComparer.Ordinal);
        return PbsContentRules.OwnerAlert("vm", "150", "", owner, PbsContentRules.Match("vm", "150", "", writers, guests, blind), writers, "pbs", unread: blind);
    }

    private static string? Refusal(PbsOwnerAlertDto? alert) =>
        PbsOperationRules.Refusal(PbsGroupAction.ChangeOwner, new PbsGroupDto { BackupType = "vm", BackupId = "150", OwnerAlert = alert });

    [Test]
    public void OwnerAlert_WhenTwoDatacentersHaveTheSameNumberInTheSameSpace_ShouldRefuseTheChangeAndGiveNoCommand()
    {
        var alert = Alert("metz@pbs", [_Paris, _Metz], [Vm("par", "Paris"), Vm("metz", "Metz")]);

        Assert.Multiple(() =>
        {
            Assert.That(alert?.Contested, Does.Contain("Paris").And.Contain("Metz"));
            Assert.That(alert?.ChangeOwnerCommand, Is.Empty);
            Assert.That(Refusal(alert), Is.EqualTo(alert?.Contested));
        });
    }

    [TestCase("metz@pbs", false, TestName = "la VM de Metz n'existe plus, ses sauvegardes sont encore là")]
    [TestCase("root@pam", true, TestName = "l'inventaire de Metz ne se lit pas")]
    public void OwnerAlert_WhenTheGroupMayBeAnotherDatacenters_ShouldRefuseTheChange(string owner, bool unread)
    {
        var alert = Alert(owner, [_Paris, _Metz], [Vm("par", "Paris")], unread ? ["metz"] : []);

        Assert.That(Refusal(alert), Does.Contain("Metz"));
    }

    [Test]
    public void OwnerAlert_WhenTheOtherDatacenterDoesNotHaveThisNumber_ShouldAllowTheChange()
    {
        var alert = Alert("root@pam", [_Paris, _Metz], [Vm("par", "Paris")]);

        Assert.Multiple(() =>
        {
            Assert.That(alert?.ExpectedOwner, Is.EqualTo("paris@pbs"));
            Assert.That(Refusal(alert), Is.Null);
            Assert.That(alert?.ChangeOwnerCommand, Does.Contain("change-owner"));
        });
    }
}
