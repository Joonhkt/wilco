using Entities.Constants;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Wall display links, pure core: token (shape, fingerprint), validity, kept scope, wall served to the TV (public blocks only).</summary>
[TestFixture]
public sealed class WallLinkRulesTests
{
    [TestCase("vzdump", null, "db-demo1", "Sauvegarde de db-demo1")]
    [TestCase("qmigrate", null, "217", "Migration de 217")]
    [TestCase("qmigrate", "Migration de db-demo1 vers pve-demo2", "db-demo1", "Migration de db-demo1 vers pve-demo2")]
    [TestCase("aptupdate", null, null, "")]
    [TestCase("typeinconnu", null, " ", "typeinconnu")]
    public void TaskLabel_WhenShownOnTheTv_ShouldNameTheTypeInPlainWords(string type, string? description, string? target, string expected)
    {
        var task = new TaskDto { Upid = "UPID:x", DatacenterId = "dc", DatacenterName = "DC", Node = "n1", Type = type, Description = description };

        if (type == "aptupdate")
            expected = global::Entities.Resources.Messages.TaskType_AptUpdate;
        Assert.That(WallLinkRules.TaskLabel(task, target), Is.EqualTo(expected));
    }

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Generate_WhenCalled_ShouldGiveWellFormed256BitTokenHashedOnly", Generate_WhenCalled_ShouldGiveWellFormed256BitTokenHashedOnly),
            ("IsActive_WhenRevokedOrExpired_ShouldRefuse", IsActive_WhenRevokedOrExpired_ShouldRefuse),
            ("Scope_WhenOwnerReadsPoolOnly_ShouldKeepWholeDatacentersOnly", Scope_WhenOwnerReadsPoolOnly_ShouldKeepWholeDatacentersOnly),
            ("CreatorMayEdit_WhenDisabledBlockedOrRoleLost_ShouldRefuse", CreatorMayEdit_WhenDisabledBlockedOrRoleLost_ShouldRefuse),
            ("ViewScope_WhenCreatorLosesADatacenter_ShouldDropItFromTheTv", ViewScope_WhenCreatorLosesADatacenter_ShouldDropItFromTheTv),
            ("Build_WhenPublicKinds_ShouldServeOnlyThoseBlocksAndTheirFigures", Build_WhenPublicKinds_ShouldServeOnlyThoseBlocksAndTheirFigures),
            ("TvTasks_WhenArchiveHoldsFailuresLaunchedOutsideWilco_ShouldCountThem", TvTasks_WhenArchiveHoldsFailuresLaunchedOutsideWilco_ShouldCountThem),
            ("TvTasks_WhenArchiveTaskOutsideScopeOrWindow_ShouldNotCountIt", TvTasks_WhenArchiveTaskOutsideScopeOrWindow_ShouldNotCountIt));

        void TvTasks_WhenArchiveHoldsFailuresLaunchedOutsideWilco_ShouldCountThem()
        {
            var now = new DateTimeOffset(2026, 11, 10, 12, 0, 0, TimeSpan.Zero);
            var since = now.AddHours(-24);
            var tracked = new[] { Task("dc1", "A", TaskState.Error, now.AddHours(-1)), Task("dc1", "R", TaskState.Running, now.AddMinutes(-5)) };
            var archived = new[]
            {
                Task("dc1", "A", TaskState.Error, now.AddHours(-1)), Task("dc1", "B", TaskState.Error, now.AddHours(-3)), Task("dc1", "C", TaskState.Error, now.AddHours(-20)),
                Task("dc1", "OK", TaskState.Ok, now.AddHours(-2))
            };
            var merged = WallLinkRules.TvTasks(tracked, archived, new HashSet<string> { "dc1" }, since);
            Assert.Multiple(() =>
            {
                Assert.That(OngoingWork.Failures(merged, since), Is.EqualTo(3), "A (suivie et archivée : une fois), B et C lancées hors de wilco");
                Assert.That(merged.Count(t => t.State == TaskState.Running), Is.EqualTo(1), "la tâche en cours suivie reste");
                Assert.That(merged.Any(t => t.State == TaskState.Ok), Is.False, "seuls les échecs viennent de l'archive");
            });
        }

        void TvTasks_WhenArchiveTaskOutsideScopeOrWindow_ShouldNotCountIt()
        {
            var now = new DateTimeOffset(2026, 11, 10, 12, 0, 0, TimeSpan.Zero);
            var since = now.AddHours(-24);
            var archived = new[]
            {
                Task("dc1", "in", TaskState.Error, now.AddHours(-2)), Task("dc2", "autre", TaskState.Error, now.AddHours(-2)),
                Task("dc1", "vieille", TaskState.Error, now.AddHours(-30))
            };
            var merged = WallLinkRules.TvTasks([Task("dc2", "suivie", TaskState.Error, now.AddHours(-1))], archived, new HashSet<string> { "dc1" }, since);
            Assert.Multiple(() =>
            {
                Assert.That(merged.Select(t => t.Upid), Is.EqualTo(new[] { "in" }), "dc2 hors du périmètre du lien, tâche de 30 h hors de la fenêtre de 24 h");
                Assert.That(OngoingWork.Failures(merged, since), Is.EqualTo(1));
            });
        }

        static TaskDto Task(string datacenter, string upid, TaskState state, DateTimeOffset ended) => new()
        {
            Upid = upid, DatacenterId = datacenter, DatacenterName = datacenter, Node = "n1", Type = "vzdump", State = state, StartedAt = ended.AddMinutes(-2),
            EndedAt = state == TaskState.Running ? null : ended
        };

        void ViewScope_WhenCreatorLosesADatacenter_ShouldDropItFromTheTv()
        {
            var onlyDc1 = AccessScope.Of([new AccessGrant(Capabilities.Infrastructure, ScopeType.Datacenter, "dc1", null)], Capabilities.Infrastructure);
            var poolOfDc2 = AccessScope.Of([new AccessGrant(Capabilities.Infrastructure, ScopeType.Datacenter, "dc1", null),
                new AccessGrant(Capabilities.Infrastructure, ScopeType.Pool, "dc2/web", null)], Capabilities.Infrastructure);
            Assert.Multiple(() =>
            {
                Assert.That(WallLinkRules.ViewScope(AccountKind.Local, ["dc1", "dc2"], onlyDc1), Is.EqualTo(new[] { "dc1" }));
                Assert.That(WallLinkRules.ViewScope(AccountKind.Local, ["dc1", "dc2"], poolOfDc2), Is.EqualTo(new[] { "dc1" }), "un pool ne rend pas le datacenter");
                Assert.That(WallLinkRules.ViewScope(AccountKind.Local, ["dc2"], AccessScope.Nothing), Is.Empty);
                Assert.That(WallLinkRules.ViewScope(AccountKind.Local, ["dc1", "dc2"], AccessScope.Everything), Is.EqualTo(new[] { "dc1", "dc2" }));
                Assert.That(WallLinkRules.ViewScope(AccountKind.Entra, ["dc1", "dc2"], AccessScope.Nothing), Is.EqualTo(new[] { "dc1", "dc2" }),
                    "droits du jeton inconnus de la base : portée de la création");
                Assert.That(WallLinkRules.ViewScope(AccountKind.Local, ["dc3", "dc1"], AccessScope.Everything), Is.EqualTo(new[] { "dc1", "dc3" }),
                    "jamais plus que la création");
            });
        }

        void Generate_WhenCalled_ShouldGiveWellFormed256BitTokenHashedOnly()
        {
            var token = WallLinkRules.Generate();
            var other = WallLinkRules.Generate();
            Assert.Multiple(() =>
            {
                Assert.That(WallLinkRules.IsWellFormed(token), Is.True);
                Assert.That(token, Is.Not.EqualTo(other));
                Assert.That(token, Has.Length.EqualTo(WallLinkRules.Prefix.Length + 43), "32 octets en base64url");
                Assert.That(WallLinkRules.Hash(token), Has.Length.EqualTo(64).And.Not.Contains(token));
                Assert.That(WallLinkRules.IsWellFormed(null), Is.False);
                Assert.That(WallLinkRules.IsWellFormed("wlc_" + token[4..]), Is.False, "jeton d'API refusé");
                Assert.That(WallLinkRules.IsWellFormed(token[..^1] + "%"), Is.False);
                Assert.That(QrCode.Encode("https://wilco.exemple" + WallLinkRules.PublicPath + "#" + token), Is.Not.Null, "le QR tient le lien complet");
            });
        }

        void IsActive_WhenRevokedOrExpired_ShouldRefuse()
        {
            var now = new DateTimeOffset(2026, 11, 4, 10, 0, 0, TimeSpan.Zero);
            Assert.Multiple(() =>
            {
                Assert.That(WallLinkRules.IsActive(now.AddDays(1), null, now), Is.True);
                Assert.That(WallLinkRules.IsActive(now.AddDays(1), now.AddMinutes(-1), now), Is.False);
                Assert.That(WallLinkRules.IsActive(now, null, now), Is.False);
                Assert.That(WallLinkRules.ExpiresAt(now, 90), Is.EqualTo(now.AddDays(90)));
                Assert.That(WallLinkRules.ShouldTouch(now.AddSeconds(-30), now), Is.False);
                Assert.That(WallLinkRules.ShouldTouch(null, now), Is.True);
            });
        }

        void Scope_WhenOwnerReadsPoolOnly_ShouldKeepWholeDatacentersOnly()
        {
            var grants = new[]
            {
                new AccessGrant("infrastructure", ScopeType.Datacenter, "dc-b", "B"), new AccessGrant("infrastructure", ScopeType.Pool, "dc-a/clients", "A")
            };
            Assert.Multiple(() =>
            {
                Assert.That(WallLinkRules.Scope(["dc-a", "dc-b", "dc-c"], AccessScope.Of(grants, "infrastructure")), Is.EqualTo(new[] { "dc-b" }));
                Assert.That(WallLinkRules.Scope(["dc-b", "dc-a"], AccessScope.Everything), Is.EqualTo(new[] { "dc-a", "dc-b" }));
                Assert.That(WallLinkRules.Scope(["dc-a"], AccessScope.Nothing), Is.Empty);
            });
        }

        void CreatorMayEdit_WhenDisabledBlockedOrRoleLost_ShouldRefuse()
        {
            string[] required = [UserRoles.DevOps, UserRoles.IT];
            Assert.Multiple(() =>
            {
                Assert.That(WallLinkRules.CreatorMayEdit(AccountKind.Local, true, false, [UserRoles.IT], [], required), Is.True);
                Assert.That(WallLinkRules.CreatorMayEdit(AccountKind.Local, false, false, [UserRoles.IT], [UserRoles.IT], required), Is.False, "compte désactivé ou supprimé");
                Assert.That(WallLinkRules.CreatorMayEdit(AccountKind.Local, true, true, [UserRoles.IT], [], required), Is.False, "rôle Bloqué");
                Assert.That(WallLinkRules.CreatorMayEdit(AccountKind.Local, true, false, ["Support"], [UserRoles.IT], required), Is.False, "base : le rôle de la création ne compte plus");
                Assert.That(WallLinkRules.CreatorMayEdit(AccountKind.Entra, true, false, [], [UserRoles.IT], required), Is.True, "rôle du jeton : seule trace");
                Assert.That(WallLinkRules.CreatorMayEdit(AccountKind.Entra, true, false, [], ["Support"], required), Is.False);
            });
        }

        void Build_WhenPublicKinds_ShouldServeOnlyThoseBlocksAndTheirFigures()
        {
            var wall = new WallDto(1, "salle", "Salle", false, null, true, WallRules.MainBlocks, DateTimeOffset.UnixEpoch);
            var dc = new DatacenterHealth { Datacenter = new DatacenterRef("dc-b", "B", DatacenterProtection.Test), Reachable = true };
            var inputs = new WallInputs
            {
                Datacenters = [dc], Numbers = new Dictionary<string, int> { ["dc-b"] = 2 },
                Nodes = [new NodeSummary { DatacenterId = "dc-b", DatacenterName = "B", Name = "n1", Status = "online", MemUsed = 9, MemTotal = 10 }],
                Findings = [new HealthFindingDto { Severity = HealthSeverity.Critical, Category = "c", Title = "Ceph dégradé", DatacenterName = "B" }],
                IncidentClients = ["Compta SA"], Kinds = WallLinkRules.PublicKinds
            };
            var view = WallViews.Build(wall, inputs);
            var dcs = view.Blocks.Single(b => b.Kind == WallBlockKind.Datacenters);
            Assert.Multiple(() =>
            {
                Assert.That(view.Blocks.Select(b => b.Kind), Is.SubsetOf(WallLinkRules.PublicKinds));
                Assert.That(view.Blocks.Any(b => b.Kind == WallBlockKind.ClientIncidents), Is.False, "clients jamais servis à la télé");
                Assert.That(dcs.Datacenters.Single().Ram, Is.EqualTo(0.9).Within(1e-9));
                Assert.That(view.Blocks.Single(b => b.Kind == WallBlockKind.HealthAlerts).CriticalTitles, Is.EqualTo(new[] { "Ceph dégradé" }));
                Assert.That(view.RefreshSeconds, Is.EqualTo(30));
            });
        }
    }
}
