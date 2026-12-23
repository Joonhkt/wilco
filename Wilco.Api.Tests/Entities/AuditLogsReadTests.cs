using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class AuditLogsReadTests
{
    private static long _Id;

    private static AuditEntryDto Vm(string correlation, int vm, bool ok = true, string user = "u1") => new()
    {
        Id = ++_Id, Timestamp = DateTimeOffset.UnixEpoch.AddSeconds(_Id), UserId = user, UserEmail = user, Action = AuditActions.GuestCommand,
        EntityType = AuditEntityTypes.VirtualMachine, EntityId = vm.ToString(System.Globalization.CultureInfo.InvariantCulture), DatacenterId = "dc1", Success = ok, CorrelationId = correlation
    };

    private static AuditEntryDto Container(string correlation, string name) => Vm(correlation, 100) with { Action = AuditActions.DockerTerminal, EntityName = name };

    [Test]
    public void Rows_WhenOneReadWroteManyEntries_ShouldGiveOneLineWithItsCounts()
    {
        var id = AuditLogsRead.NewId(Guid.NewGuid());
        var entries = Enumerable.Range(1, 20).Select(i => Vm(id, i)).Concat([Container(id, "web"), Container(id, "db"), Container(id, "app")]).ToList();

        var rows = AuditDisplay.Rows(entries, true);

        Assert.Multiple(() =>
        {
            Assert.That(rows, Has.Count.EqualTo(1));
            Assert.That(rows[0].Grouped, Has.Count.EqualTo(23));
            Assert.That(rows[0].LogsRead, Is.EqualTo(new AuditLogsReadSummary(20, 3, 0)));
        });
    }

    [Test]
    public void Rows_WhenSomeEntriesFailed_ShouldCountTheFailures()
    {
        var id = AuditLogsRead.NewId(Guid.NewGuid());
        var rows = AuditDisplay.Rows([Vm(id, 1), Vm(id, 2, false), Vm(id, 3, false)], true);

        Assert.That(rows.Single().LogsRead, Is.EqualTo(new AuditLogsReadSummary(3, 0, 2)));
    }

    [Test]
    public void Rows_WhenEntriesHaveNoReadIdentifier_ShouldStayAlone()
    {
        var rows = AuditDisplay.Rows([Vm("request-1", 1), Vm("request-1", 2), Vm(null!, 3)], true);

        Assert.Multiple(() =>
        {
            Assert.That(rows, Has.Count.EqualTo(3));
            Assert.That(rows.All(r => r.LogsRead is null), Is.True);
        });
    }

    [Test]
    public void Rows_WhenFilterKeepsOneEntryOfTheRead_ShouldShowTheGroupOfThatEntry()
    {
        var id = AuditLogsRead.NewId(Guid.NewGuid());
        var rows = AuditDisplay.Rows([Vm(id, 7, false)], true);

        Assert.That(rows.Single().LogsRead, Is.EqualTo(new AuditLogsReadSummary(1, 0, 1)));
    }

    [Test]
    public void Rows_WhenSameUserReadsTwice_ShouldGiveTwoGroups()
    {
        var first = AuditLogsRead.NewId(Guid.NewGuid());
        var second = AuditLogsRead.NewId(Guid.NewGuid());

        var rows = AuditDisplay.Rows([Vm(second, 1), Vm(second, 2), Vm(first, 1), Vm(first, 2)], true);

        Assert.That(rows.Select(r => r.Grouped.Count), Is.EqualTo(new[] { 2, 2 }));
    }

    [Test]
    public void Rows_WhenGroupingIsOff_ShouldKeepOneLinePerEntry()
    {
        var id = AuditLogsRead.NewId(Guid.NewGuid());

        Assert.That(AuditDisplay.Rows([Vm(id, 1), Vm(id, 2)], false), Has.Count.EqualTo(2));
    }
}
