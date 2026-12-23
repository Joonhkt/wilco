using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Read leaks: log alerts and walls seen by a limited reader.</summary>
[TestFixture]
public sealed class ScopedLeaksTests
{
    private static AccessScope Scope(string function, ScopeType type, string id) =>
        AccessScope.Of([new AccessGrant(function, type, id, null)], function);

    [Test]
    public void AlertVisible_WhenAlertTargetsNodesOfOtherDatacenter_ShouldBeHidden()
    {
        var nodes = Scope(Capabilities.NodesMaintenance, ScopeType.Datacenter, "dc1");
        var guests = Scope(Capabilities.VmCommand, ScopeType.Vm, "dc1/105");

        Assert.Multiple(() =>
        {
            Assert.That(LogRules.AlertVisible([LogRules.SourceId(LogSourceKind.Node, "dc2", "pve1")], nodes, guests), Is.False);
            Assert.That(LogRules.AlertVisible([LogRules.SourceId(LogSourceKind.Vm, "dc1", "", 106)], nodes, guests), Is.False);
            Assert.That(LogRules.AlertVisible([LogRules.SourceId(LogSourceKind.Vm, "dc1", "", 105)], nodes, guests), Is.True);
            Assert.That(LogRules.AlertVisible([LogRules.SourceId(LogSourceKind.Node, "dc1", "pve1")], nodes, guests), Is.True);
            Assert.That(LogRules.AlertVisible([], nodes, guests), Is.True, "toutes les sources : montrée, sans déclenchement");
            Assert.That(LogRules.AlertVisible([LogRules.SourceId(LogSourceKind.Node, "dc2", "pve1")], AccessScope.Everything, AccessScope.Everything), Is.True);
        });
    }

    [Test]
    public void Restrict_WhenBlockIsForDatacentersOutOfScope_ShouldDropItAndTrimSharedOnes()
    {
        var wall = new WallDto(1, "principal", "Mur", true, null, false,
            [
                new WallBlockDto(WallBlockKind.Datacenters, 0, 0, 4, 4, [2], null, null, null) { Title = "Secret" },
                new WallBlockDto(WallBlockKind.Datacenters, 4, 0, 4, 4, [1, 2], null, null, null),
                new WallBlockDto(WallBlockKind.Datacenters, 8, 0, 4, 4, null, null, null, null)
            ], DateTimeOffset.UnixEpoch);

        var seen = WallScope.Restrict(wall, new HashSet<int> { 1 });

        Assert.Multiple(() =>
        {
            Assert.That(seen.Blocks, Has.Count.EqualTo(2));
            Assert.That(seen.Blocks[0].DatacenterIds, Is.EqualTo(new[] { 1 }));
            Assert.That(seen.Blocks[1].DatacenterIds, Is.Null);
            Assert.That(WallScope.Restrict(wall, null), Is.SameAs(wall));
        });
    }

    [Test]
    public void Sees_WhenCallerIsLimited_ShouldSeeOnlyMainWallAndHisOwn()
    {
        Assert.Multiple(() =>
        {
            Assert.That(WallScope.Sees(isMain: false, owner: "u2", caller: "u1", limited: true), Is.False, "mur d'un autre");
            Assert.That(WallScope.Sees(isMain: false, owner: null, caller: "u1", limited: true), Is.False, "mur sans auteur connu");
            Assert.That(WallScope.Sees(isMain: false, owner: "u1", caller: "u1", limited: true), Is.True, "son mur");
            Assert.That(WallScope.Sees(isMain: true, owner: null, caller: "u1", limited: true), Is.True, "le principal est à tous");
            Assert.That(WallScope.Sees(isMain: false, owner: "u2", caller: "u1", limited: false), Is.True, "compte qui voit tout");
            Assert.That(WallScope.Sees(isMain: false, owner: "", caller: "", limited: true), Is.False, "identité vide");
        });
    }

    [Test]
    public void Shows_WhenIdleLinkAlertNamesAWallTheReaderDoesNotSee_ShouldDropIt()
    {
        static HealthFindingDto Idle(params string[] walls) => new()
        {
            Category = "Sécurité", Check = HealthCheckIds.WallLinkCreatorIdle, Title = "Liens", Severity = HealthSeverity.Warning,
            Items = [.. walls.Select(w => new HealthItemDto { Label = w, Link = "/reports/walls/" + Uri.EscapeDataString(w) })]
        };
        var mine = new HashSet<string>(StringComparer.Ordinal) { "principal", "mur-alice" };
        var other = new HealthFindingDto { Category = "c", Check = HealthCheckIds.VmLocked, Title = "VM", Severity = HealthSeverity.Warning };

        Assert.Multiple(() =>
        {
            Assert.That(HealthWallScope.Shows(Idle("mur-alice", "principal"), mine.Contains), Is.True, "tous ses murs");
            Assert.That(HealthWallScope.Shows(Idle("mur-alice", "mur-admin"), mine.Contains), Is.False, "un mur d'un autre");
            Assert.That(HealthWallScope.Shows(Idle("mur-admin"), mine.Contains), Is.False);
            Assert.That(HealthWallScope.Shows(other, mine.Contains), Is.True, "autre vérification");
        });
    }

    [Test]
    public void Anonymous_WhenIdleLinkAlertGoesToARecipientWithoutAccount_ShouldNameNoWall()
    {
        var idle = new HealthFindingDto
        {
            Category = "Sécurité", Check = HealthCheckIds.WallLinkCreatorIdle, Title = "1 lien", Severity = HealthSeverity.Warning, Link = "/reports/walls/mur-admin",
            Items = [new HealthItemDto { Label = "Mur admin · TV", Link = "/reports/walls/mur-admin", Note = "créé par a@example.com" }]
        };
        var other = new HealthFindingDto { Category = "c", Check = HealthCheckIds.VmLocked, Title = "VM", Severity = HealthSeverity.Warning, Link = "/vm" };

        var sent = HealthWallScope.Anonymous(idle);

        Assert.Multiple(() =>
        {
            Assert.That(System.Text.Json.JsonSerializer.Serialize(sent), Does.Not.Contain("mur-admin").And.Not.Contain("Mur admin"));
            Assert.That((sent.Title, sent.Severity), Is.EqualTo((idle.Title, idle.Severity)), "le point part quand même");
            Assert.That(HealthWallScope.Anonymous(other), Is.SameAs(other));
        });
    }
}
