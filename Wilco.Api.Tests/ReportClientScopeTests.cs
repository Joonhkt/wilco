using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests;

[TestFixture]
public sealed class ReportClientScopeTests
{
    private static readonly IReadOnlySet<(string DatacenterId, int VmId)> Scope = new HashSet<(string, int)> { ("dc1", 100), ("dc1", 101) };

    [Test]
    public void Keeps_WhenNoClient_ShouldKeepEverything() => Assert.That(ReportClientScope.Keeps(null, "dc2", 5), Is.True);

    [Test]
    public void Keeps_WhenClientChosen_ShouldKeepOnlyItsVms()
    {
        Assert.That(ReportClientScope.Keeps(Scope, "dc1", 100), Is.True);
        Assert.That(ReportClientScope.Keeps(Scope, "dc2", 100), Is.False);
        Assert.That(ReportClientScope.Keeps(Scope, "dc1", 7), Is.False);
    }

    [Test]
    public void Services_WhenClientChosen_ShouldDropOtherVmsAndEmptyDatacenters()
    {
        var shown = ReportClientScope.Services(
        [
            new DatacenterServicesDto { DatacenterId = "dc1", Guests = [new GuestServicesDto { VmId = 100 }, new GuestServicesDto { VmId = 7 }] },
            new DatacenterServicesDto { DatacenterId = "dc2", Guests = [new GuestServicesDto { VmId = 100 }] }
        ], Scope);

        Assert.That(shown, Has.Count.EqualTo(1));
        Assert.That(shown[0].Guests.Select(g => g.VmId), Is.EqualTo(new[] { 100 }));
    }

    [Test]
    public void Links_WhenClientChosen_ShouldKeepOnlyLinksTouchingItsVms()
    {
        static LinkEndDto Vm(string dc, int id) => new() { Kind = LinkEndKind.Vm, DatacenterId = dc, VmId = id, Name = $"vm{id}" };
        var links = new LinksDto
        {
            Links =
            [
                new GuestLinkDto { From = Vm("dc1", 100), To = Vm("dc1", 7), Port = 5432 },
                new GuestLinkDto { From = Vm("dc1", 7), To = Vm("dc1", 101), Port = 443 },
                new GuestLinkDto { From = Vm("dc1", 7), To = Vm("dc2", 8), Port = 80 }
            ]
        };

        Assert.Multiple(() =>
        {
            Assert.That(ReportClientScope.Links(links, Scope).Links.Select(l => l.Port), Is.EqualTo(new[] { 5432, 443 }));
            Assert.That(ReportClientScope.Links(links, null).Links, Has.Count.EqualTo(3));
            Assert.That(ReportClientScope.Links(links, new HashSet<(string, int)>()).Links, Is.Empty);
        });
    }

    [Test]
    public void Backups_WhenClientChosen_ShouldCountOnlyItsVms()
    {
        var report = new BackupsReportDto
        {
            Guests = 50,
            LateGuests =
            [
                new BackupLateGuestDto { DatacenterId = "dc1", DatacenterName = "dc1", VmId = 100, Name = "a", Job = "nuit" },
                new BackupLateGuestDto { DatacenterId = "dc1", DatacenterName = "dc1", VmId = 7, Name = "b", Job = null }
            ]
        };

        var scoped = ReportClientScope.Backups(report, Scope);

        Assert.That(scoped.Guests, Is.EqualTo(2));
        Assert.That(scoped.LateGuests, Has.Count.EqualTo(1));
        Assert.That(scoped.Late, Is.EqualTo(1));
        Assert.That(scoped.Uncovered, Is.EqualTo(0));
        Assert.That(scoped.Protected, Is.EqualTo(1));
    }

    [Test]
    public void Backups_WhenThePoolHoldsVmsTheReportDoesNotCount_ShouldNotCountThemProtected()
    {
        // The client's pool: dc1/100 (late) and dc1/101 (template or outside backup: not counted by the report).
        var report = new BackupsReportDto
        {
            Guests = 50, Counted = [new BackupGuestKeyDto("dc1", 100), new BackupGuestKeyDto("dc9", 1)],
            LateGuests = [new BackupLateGuestDto { DatacenterId = "dc1", DatacenterName = "dc1", VmId = 100, Name = "a", Job = "nuit" }]
        };

        var scoped = ReportClientScope.Backups(report, Scope);

        Assert.Multiple(() =>
        {
            Assert.That(scoped.Guests, Is.EqualTo(1));
            Assert.That(scoped.Protected, Is.EqualTo(0), "la VM non comptée n'est pas « protégée »");
        });
    }
}
