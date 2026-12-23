using Entities.Models;
using Entities.Resources;
using Entities.Settings;
using Wilco.Api.Data;
using Wilco.Api.Services;
using Wilco.Api.Tests.Support;

namespace Wilco.Api.Tests.Services;

/// <summary>Health item of VMs that changed pool: the count states all the VMs concerned, a VM moved twice counts once.</summary>
[TestFixture]
public sealed class PoolChangeHealthContributionTests
{
    private static AuditEntryDto Moved(long id, string vm, bool loses = true) => new()
    {
        Id = id, Timestamp = new DateTimeOffset(2026, 10, 3, 14, 20, 0, TimeSpan.Zero).AddMinutes(id), Action = AuditActions.ObjectGroupPoolChange, EntityName = vm,
        DatacenterName = "Paris", DetailParts = loses ? nameof(Messages.ObjectGroups_PoolChange_Loses) : "autre"
    };

    [Test]
    public async Task Build_WhenMoreThan50VmMoved_ShouldCountAll()
    {
        // 61 VMs on the first page (one of which moved twice), 4 on the next: 65 distinct VMs, 50 lines shown.
        var first = Enumerable.Range(0, 60).Select(i => Moved(500 - i, $"vm-{i}")).Append(Moved(400, "vm-0")).Append(Moved(399, "vm-sans-perte", loses: false)).ToList();
        var second = Enumerable.Range(60, 5).Select(i => Moved(300 - i, $"vm-{i}")).ToList();
        var audit = Substitute.For<IAuditRepository>();
        audit.QueryAsync(Arg.Is<AuditQuery>(q => q.Before == null), Arg.Any<CancellationToken>()).Returns(new AuditPage { Items = first, NextCursor = 250 });
        audit.QueryAsync(Arg.Is<AuditQuery>(q => q.Before == 250), Arg.Any<CancellationToken>()).Returns(new AuditPage { Items = second });
        var datacenters = Substitute.For<IDatacenterRepository>();
        datacenters.GetAllAsync(Arg.Any<CancellationToken>()).Returns([TestData.Datacenter("dc1")]);
        var settings = Substitute.For<ISettingsService>();
        settings.GetInteger(RightsSettings.PoolChangeAlertDays).Returns(7);
        var contribution = new PoolChangeHealthContribution(audit, datacenters, settings, TimeProvider.System);
        string? title = null;
        IReadOnlyList<HealthItemDto>? items = null;

        await contribution.CheckDatacenterAsync(TestData.Datacenter("dc1"), (alert, severity, category, t, detail, target, i, value) =>
        {
            title = t();
            items = i?.Invoke();
        }, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(title, Does.Contain("65"), "toutes les VM, jamais « 50 VM »");
            Assert.That(items, Has.Count.EqualTo(50), "la liste montrée reste bornée");
            Assert.That(items!.Select(x => x.Label).Distinct().Count(), Is.EqualTo(50), "une VM déplacée deux fois n'y est qu'une fois");
        });
    }
}
