using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

public sealed class GuestIdentityRulesTests
{
    private static readonly DateTimeOffset _Created = new(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);
    private static readonly GuestIdentity _Confirmed = new("dc", 107, "test-vm", _Created);

    private static GuestIdentityVerdict Verdict(GuestIdentity confirmed, string? name, DateTimeOffset? created, string? fingerprint = null) =>
        GuestIdentityRules.Judge(confirmed, new GuestObservation(name, null, created, fingerprint, null), false);

    [Test]
    public void Judge_WhenSameNameAndCreation_ShouldBeSame() =>
        Assert.That(Verdict(_Confirmed, "test-vm", _Created), Is.EqualTo(GuestIdentityVerdict.Same));

    [Test]
    public void Judge_WhenAnotherNameTookTheNumber_ShouldBeDifferent() =>
        Assert.That(Verdict(_Confirmed, "new-vm", _Created.AddDays(1)), Is.EqualTo(GuestIdentityVerdict.Different));

    [Test]
    public void Judge_WhenSameNameButAnotherCreation_ShouldBeDifferent() =>
        Assert.That(Verdict(_Confirmed, "test-vm", _Created.AddDays(1)), Is.EqualTo(GuestIdentityVerdict.Different));

    [Test]
    public void Judge_WhenCreationNoLongerReadable_ShouldBeDifferent() =>
        Assert.That(Verdict(_Confirmed, "test-vm", null), Is.EqualTo(GuestIdentityVerdict.Different));

    [Test]
    public void Judge_WhenContainerWithoutCreation_ShouldCompareTheFingerprint() =>
        Assert.That(Verdict(_Confirmed with { CreatedAt = null, Fingerprint = "net0=BC:24:11:00:00:01" }, "test-vm", null, "net0=BC:24:11:00:00:01"),
            Is.EqualTo(GuestIdentityVerdict.Same));

    private static IReadOnlyList<(string? Type, string? Id, string? Upid, string? Status)> Page(params (string Type, string Status)[] rows) =>
        [.. rows.Select((r, i) => ((string?)r.Type, (string?)"200", (string?)$"UPID:pve-node-01:0:{i}:0:{r.Type}:200:root@pam:", (string?)r.Status))];

    [Test]
    public void HistoryNodes_WhenANodeWasAlreadyOfflineAtTheConfirmation_ShouldSkipItElseBlock()
    {
        (string, bool)[] nodes = [("n1", true), ("n2", false), ("n3", true)];
        Assert.Multiple(() =>
        {
            Assert.That(GuestIdentityRules.HistoryNodes(nodes, ["n2"]), Is.EqualTo((new[] { "n1", "n3" }, (string?)null)).Using<(IReadOnlyList<string>, string?)>(
                (a, b) => a.Item1.SequenceEqual(b.Item1) && a.Item2 == b.Item2));
            Assert.That(GuestIdentityRules.HistoryNodes(nodes, []).Blocker, Is.EqualTo("n2"), "hors ligne depuis la confirmation : aucune preuve");
            Assert.That(GuestIdentityRules.HistoryNodes(nodes, null).Blocker, Is.EqualTo("n2"), "porte d'avant (nœuds non lus) : comme avant");
        });
    }

    [Test]
    public void ReplacedInHistory_WhenARecreateIsInTheNodeHistory_ShouldBeReplaced() =>
        Assert.That(GuestIdentityRules.ReplacedInHistory([], [Page(("vzdump", "OK")), Page(("vzcreate", "OK"))], 500, 200), Is.True);

    [Test]
    public void ReplacedInHistory_WhenOnlyFailedOrHarmlessTasks_ShouldBeClean() =>
        Assert.That(GuestIdentityRules.ReplacedInHistory([], [Page(("vzcreate", "CT 200 already exists"), ("vzstart", "OK")), Page()], 500, 200), Is.False);

    [Test]
    public void ReplacedInHistory_WhenARecreateIsStillRunning_ShouldBeReplaced() =>
        Assert.That(GuestIdentityRules.ReplacedInHistory([], [Page(("qmrestore", "RUNNING"))], 500, 200), Is.True);

    [Test]
    public void ReplacedInHistory_WhenANodeIsUnreadableOrAPageIsFull_ShouldGiveNoProof() =>
        Assert.Multiple(() =>
        {
            Assert.That(GuestIdentityRules.ReplacedInHistory([], [Page(), null], 500, 200), Is.Null, "nœud illisible ou hors ligne");
            Assert.That(GuestIdentityRules.ReplacedInHistory([], [Page(("vzdump", "OK"), ("vzdump", "OK"))], 2, 200), Is.Null, "lot plein : tronqué");
            Assert.That(GuestIdentityRules.ReplacedInHistory([], [], 500, 200), Is.Null, "aucun nœud");
        });

    [Test]
    public void ReplacedInHistory_WhenTheRecreateWasAlreadyListedAtTheConfirmation_ShouldBeClean()
    {
        var page = Page(("vzcreate", "OK"));
        Assert.That(GuestIdentityRules.ReplacedInHistory([page[0].Upid!], [page], 500, 200), Is.False);
    }

    private static JobDto Job(string id, string tool, JobState state = JobState.Running) => new()
    {
        Id = id, Tool = tool, Title = id, DatacenterId = "dc", DatacenterName = "dc", RequestedBy = "x", State = state
    };

    [Test]
    public void ClusterBusyFor_WhenAMaintenanceStepIsRetriedDuringACephRestart_ShouldNameTheCephJob() =>
        Assert.That(CephSetupRules.ClusterBusyFor([Job("ceph", ToolIds.CephRestart), Job("m", ToolIds.Maintenance, JobState.Error)],
            Job("m", ToolIds.Maintenance, JobState.Error))?.Id, Is.EqualTo("ceph"));

    [Test]
    public void ClusterBusyFor_WhenOnlyItselfOrFinishedJobs_ShouldBeFree() =>
        Assert.That(CephSetupRules.ClusterBusyFor([Job("m", ToolIds.Maintenance), Job("old", ToolIds.CephRestart, JobState.Ok)],
            Job("m", ToolIds.Maintenance)), Is.Null);
}
