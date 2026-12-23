using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>"Guest agent" tool: classification of VMs from the reading of the Network report, filters, rows, installation procedures.</summary>
[TestFixture]
public sealed class GuestAgentTriageRulesTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Group_WhenTheVmIsRead_ShouldClassItByTheOptionThenItsState", Group_WhenTheVmIsRead_ShouldClassItByTheOptionThenItsState),
            ("Triage_WhenSeveralGroups_ShouldOrderByGroupThenVmId", Triage_WhenSeveralGroups_ShouldOrderByGroupThenVmId),
            ("Rows_WhenTheInventoryHasOtherGuests_ShouldKeepOnlyTheQemuVmsOfTheDatacenterThatHaveAState", Rows_WhenTheInventoryHasOtherGuests_ShouldKeepOnlyTheQemuVmsOfTheDatacenterThatHaveAState),
            ("Filter_WhenSetsAreGiven_ShouldKeepTheRowsInAllOfThem", Filter_WhenSetsAreGiven_ShouldKeepTheRowsInAllOfThem),
            ("Enableable_ShouldKeepOnlyTheVmsWhoseOptionIsOff", Enableable_ShouldKeepOnlyTheVmsWhoseOptionIsOff),
            ("OfGroup_ShouldSortByDatacenterThenName", OfGroup_ShouldSortByDatacenterThenName),
            ("GuidesFor_WhenTheSystemIsKnown_ShouldGiveItsOwnProcedure", GuidesFor_WhenTheSystemIsKnown_ShouldGiveItsOwnProcedure),
            ("GuidesFor_WhenTheSystemIsUnknown_ShouldGiveEveryFamily", GuidesFor_WhenTheSystemIsUnknown_ShouldGiveEveryFamily),
            ("GroupTitle_ShouldNameEveryGroup", GroupTitle_ShouldNameEveryGroup));
    }

    private static NetworkGuestFacts Facts(int vmId, GuestType type = GuestType.Qemu, bool? agent = true, bool running = true, bool silent = false, bool unread = false) =>
        new() { DatacenterId = "dc1", VmId = vmId, Type = type, Running = running, Agent = agent, AgentSilent = silent, ConfigUnread = unread };

    private static GuestSummary Guest(int vmId, string name, string dc = "dc1", GuestType type = GuestType.Qemu, bool template = false, string? osType = "l26",
        string? pool = null) =>
        new() { DatacenterId = dc, DatacenterName = dc == "dc1" ? "Paris" : "Lyon", VmId = vmId, Name = name, Node = "pve1", Type = type, IsTemplate = template, OsType = osType, Pool = pool };

    private static GuestAgentRow Row(int vmId, string group, string dc = "dc1", string name = "vm", OsFamily? family = null, string? client = null)
    {
        var osType = family == OsFamily.Windows ? "win11" : "l26";
        return new GuestAgentRow(dc, dc == "dc1" ? "Paris" : "Lyon", vmId, name, "pve1", group, osType, null, null, client, null);
    }

    private static void Group_WhenTheVmIsRead_ShouldClassItByTheOptionThenItsState()
    {
        Assert.Multiple(() =>
        {
            Assert.That(GuestAgentTriageRules.Group(Facts(1, agent: false)), Is.EqualTo(GuestAgentTriageRules.Absent), "option désactivée");
            Assert.That(GuestAgentTriageRules.Group(Facts(2, agent: false, running: false)), Is.EqualTo(GuestAgentTriageRules.Absent), "désactivée prime sur arrêtée");
            Assert.That(GuestAgentTriageRules.Group(Facts(3, silent: true)), Is.EqualTo(GuestAgentTriageRules.Silent), "activée, en marche, muette");
            Assert.That(GuestAgentTriageRules.Group(Facts(4, running: false)), Is.EqualTo(GuestAgentTriageRules.Stopped), "activée, arrêtée");
            Assert.That(GuestAgentTriageRules.Group(Facts(5)), Is.Null, "l'agent répond");
            Assert.That(GuestAgentTriageRules.Group(Facts(6, GuestType.Lxc, agent: null)), Is.Null, "un conteneur n'a pas d'agent QEMU");
            Assert.That(GuestAgentTriageRules.Group(Facts(7, agent: null, unread: true)), Is.Null, "configuration illisible : on ne devine pas");
        });
    }

    private static void Triage_WhenSeveralGroups_ShouldOrderByGroupThenVmId()
    {
        var facts = new NetworkDatacenterFacts
        {
            Id = "dc1", Name = "Paris",
            Guests = [Facts(30, running: false), Facts(20, silent: true), Facts(40, agent: false), Facts(10, agent: false), Facts(50), Facts(15, silent: true)]
        };

        Assert.That(GuestAgentTriageRules.Triage(facts), Is.EqualTo(new[]
        {
            new GuestAgentStateDto(10, GuestAgentTriageRules.Absent), new GuestAgentStateDto(40, GuestAgentTriageRules.Absent),
            new GuestAgentStateDto(15, GuestAgentTriageRules.Silent), new GuestAgentStateDto(20, GuestAgentTriageRules.Silent),
            new GuestAgentStateDto(30, GuestAgentTriageRules.Stopped)
        }));
    }

    private static void Rows_WhenTheInventoryHasOtherGuests_ShouldKeepOnlyTheQemuVmsOfTheDatacenterThatHaveAState()
    {
        var read = new GuestAgentTriageDto
        {
            ReadAt = new DateTimeOffset(2026, 11, 12, 9, 0, 0, TimeSpan.Zero),
            Guests = [new(1, GuestAgentTriageRules.Absent), new(2, GuestAgentTriageRules.Silent), new(3, GuestAgentTriageRules.Absent), new(4, GuestAgentTriageRules.Absent),
                      new(9, GuestAgentTriageRules.Stopped)]
        };
        var guests = new[]
        {
            Guest(1, "web", pool: "client-a"), Guest(2, "db", pool: " "), Guest(3, "ct", type: GuestType.Lxc), Guest(4, "tpl", template: true),
            Guest(5, "ok"), Guest(1, "autre-dc", dc: "dc2")
        };

        var rows = GuestAgentTriageRules.Rows(guests, "dc1", read);

        Assert.Multiple(() =>
        {
            Assert.That(rows.Select(r => r.VmId), Is.EqualTo(new[] { 1, 2 }), "ni conteneur, ni modèle, ni VM sans état, ni autre datacenter");
            Assert.That(rows[0].Client, Is.EqualTo("client-a"));
            Assert.That(rows[1].Client, Is.Null, "pool vide : pas de client");
            Assert.That(rows[0].ReadAt, Is.EqualTo(read.ReadAt));
            Assert.That(rows[1].Group, Is.EqualTo(GuestAgentTriageRules.Silent));
        });
    }

    private static void Filter_WhenSetsAreGiven_ShouldKeepTheRowsInAllOfThem()
    {
        GuestAgentRow[] rows =
        [
            Row(1, GuestAgentTriageRules.Absent, client: "a"), Row(2, GuestAgentTriageRules.Absent, dc: "dc2", family: OsFamily.Windows),
            Row(3, GuestAgentTriageRules.Silent, client: "b")
        ];
        IReadOnlySet<string> none = new HashSet<string>();

        Assert.Multiple(() =>
        {
            Assert.That(GuestAgentTriageRules.Filter(rows, none, none, none), Has.Count.EqualTo(3), "aucun filtre : tout");
            Assert.That(GuestAgentTriageRules.Filter(rows, new HashSet<string> { "dc2" }, none, none).Select(r => r.VmId), Is.EqualTo(new[] { 2 }));
            Assert.That(GuestAgentTriageRules.Filter(rows, none, new HashSet<string> { OsFamilies.Label(OsFamily.Windows) }, none).Select(r => r.VmId), Is.EqualTo(new[] { 2 }));
            Assert.That(GuestAgentTriageRules.Filter(rows, none, none, new HashSet<string> { "a", "b" }).Select(r => r.VmId), Is.EqualTo(new[] { 1, 3 }));
            Assert.That(GuestAgentTriageRules.Filter(rows, none, none, new HashSet<string> { GuestAgentTriageRules.NoClient }).Select(r => r.VmId), Is.EqualTo(new[] { 2 }), "sans client");
            Assert.That(GuestAgentTriageRules.Filter(rows, new HashSet<string> { "dc1" }, none, new HashSet<string> { "b" }).Select(r => r.VmId), Is.EqualTo(new[] { 3 }), "critères cumulés");
        });
    }

    private static void Enableable_ShouldKeepOnlyTheVmsWhoseOptionIsOff() =>
        Assert.That(GuestAgentTriageRules.Enableable([Row(1, GuestAgentTriageRules.Absent), Row(2, GuestAgentTriageRules.Silent), Row(3, GuestAgentTriageRules.Stopped)])
            .Select(r => r.VmId), Is.EqualTo(new[] { 1 }));

    private static void OfGroup_ShouldSortByDatacenterThenName() =>
        Assert.That(GuestAgentTriageRules.OfGroup([Row(1, GuestAgentTriageRules.Absent, "dc2", "alpha"), Row(2, GuestAgentTriageRules.Absent, "dc1", "zulu"),
            Row(3, GuestAgentTriageRules.Absent, "dc1", "bravo"), Row(4, GuestAgentTriageRules.Silent)], GuestAgentTriageRules.Absent).Select(r => r.VmId),
            Is.EqualTo(new[] { 1, 3, 2 }), "Lyon avant Paris");

    private static void GuidesFor_WhenTheSystemIsKnown_ShouldGiveItsOwnProcedure()
    {
        Assert.Multiple(() =>
        {
            var windows = GuestAgentTriageRules.GuidesFor(OsFamily.Windows).Single();
            Assert.That(windows.Command, Is.Null, "Windows : un assistant, pas de commande");
            Assert.That(windows.Steps.Any(s => s.Contains("virtio-win", StringComparison.Ordinal)), Is.True);
            Assert.That(GuestAgentTriageRules.GuidesFor(OsFamily.Ubuntu).Single().Command, Does.Contain("apt").And.Contain("qemu-guest-agent"));
            Assert.That(GuestAgentTriageRules.GuidesFor(OsFamily.Alma).Single().Command, Does.Contain("dnf install"));
            Assert.That(GuestAgentTriageRules.GuidesFor(OsFamily.Alpine).Single().Command, Does.Contain("apk add"));
        });
    }

    private static void GuidesFor_WhenTheSystemIsUnknown_ShouldGiveEveryFamily() =>
        Assert.That(GuestAgentTriageRules.GuidesFor(OsFamily.Unknown).Select(g => g.Title), Is.EqualTo(new[] { "Debian, Ubuntu", "Alma, Rocky, RHEL, Fedora", "Windows" }));

    private static void GroupTitle_ShouldNameEveryGroup()
    {
        Assert.Multiple(() =>
        {
            Assert.That(GuestAgentTriageRules.Groups.Select(GuestAgentTriageRules.GroupTitle).Distinct().Count(), Is.EqualTo(3));
            Assert.That(GuestAgentTriageRules.Groups.Select(GuestAgentTriageRules.GroupHint).All(h => h.Length > 20), Is.True);
        });
    }
}
