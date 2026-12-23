using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class ClientPartnerRulesTests
{
    private static readonly DateTimeOffset _Now = new(2026, 11, 4, 12, 0, 0, TimeSpan.Zero);

    private sealed record Vm(string Name, ServerEnvironment? Env);

    [Test]
    public void Rules_WhenScenario_ShouldBehave() => Scenarios.Run(
        ("un client chez un seul partenaire : le rattacher ailleurs le retire du premier", () =>
        {
            var current = new Dictionary<string, string> { ["acme"] = "delta", ["beaulieu"] = "omega" };
            var moves = ClientPartnerRules.Attach(current, "delta", ["acme", "beaulieu", "dubois", "dubois"]);
            Assert.That(moves, Is.EqualTo(new[] { new PartnerMove("beaulieu", "omega"), new PartnerMove("dubois", null) }));
        }),
        ("partenaire jetable, 2 clients rattachés sur le même pool, une fiche retirée : comptes justes", () =>
        {
            var members = ClientPartnerRules.Members("jetable", [("b", "jetable"), ("a", "jetable"), ("retiree", "jetable"), ("c", "autre")],
                new HashSet<string> { "a", "b", "c" });
            var (total, byEnv) = ClientPartnerRules.Totals([("labo", 101, ServerEnvironment.Production), ("labo", 102, null), ("labo", 101, ServerEnvironment.Production),
                ("prod", 101, ServerEnvironment.Test)]);
            Assert.That(members, Is.EqualTo(new[] { "a", "b" }));
            Assert.That((total, byEnv[ServerEnvironment.Production], byEnv[ServerEnvironment.Test], byEnv[ServerEnvironment.Staging]), Is.EqualTo((3, 1, 1, 0)));
        }),
        ("blocs par environnement : Production d'abord, sans environnement à la fin", () =>
        {
            Vm[] vms = [new("stg", ServerEnvironment.Staging), new("app", ServerEnvironment.Production), new("x", null), new("t", ServerEnvironment.Test)];
            var groups = ClientPartnerRules.Groups(vms, v => v.Env);
            Assert.That(groups.Select(g => g.Environment), Is.EqualTo(new ServerEnvironment?[] { ServerEnvironment.Production, ServerEnvironment.Test, ServerEnvironment.Staging, null }));
            Assert.That(ClientPartnerRules.ShowHeaders(groups), Is.True);
            Assert.That(ClientPartnerRules.ToRange(vms, v => v.Env).Single().Name, Is.EqualTo("x"));
        }),
        ("aucune machine rangée : la grille d'aujourd'hui, sans en-tête ; tout dans un seul environnement : son en-tête et son crayon restent", () =>
        {
            Assert.That(ClientPartnerRules.ShowHeaders(ClientPartnerRules.Groups([new Vm("a", null), new Vm("b", null)], v => v.Env)), Is.False);
            Assert.That(ClientPartnerRules.ShowHeaders(ClientPartnerRules.Groups([new Vm("a", ServerEnvironment.Test)], v => v.Env)), Is.True);
        }),
        ("Ranger : machine du crayon puis sans environnement d'abord ; le premier choix part tel quel à l'enregistrement", () =>
        {
            ServerRangeRow R(int id, string name, ServerEnvironment? env) => new() { VmId = id, Name = name, Environment = env };
            var rows = ClientPartnerRules.RangeRows([R(1, "b", ServerEnvironment.Production), R(2, "a", ServerEnvironment.Test), R(3, "z", null)], first: 1);
            Assert.That(rows.Select(r => r.VmId), Is.EqualTo(new[] { 1, 3, 2 }));
            rows[1].Environment = ServerEnvironment.Test;
            rows[1].Role = ServerRole.Database;
            var items = ClientPartnerRules.RangeRequest(rows).Items;
            Assert.That(items.Single(i => i.VmId == 3), Is.EqualTo(new ServerClassItem { VmId = 3, Environment = ServerEnvironment.Test, Role = ServerRole.Database }));
            Assert.That(items, Has.Count.EqualTo(3));
        }),
        ("Tout en Production : seules les machines sans environnement le reçoivent, Test et Staging restent", () =>
        {
            ServerRangeRow R(int id, ServerEnvironment? env) => new() { VmId = id, Name = $"vm{id}", Environment = env };
            var rows = new List<ServerRangeRow> { R(1, null), R(2, ServerEnvironment.Test), R(3, ServerEnvironment.Staging), R(4, null) };
            ClientPartnerRules.ProductionForUnset(rows);
            Assert.That(rows.Select(r => r.Environment), Is.EqualTo(new ServerEnvironment?[]
                { ServerEnvironment.Production, ServerEnvironment.Test, ServerEnvironment.Staging, ServerEnvironment.Production }));
        }),
        ("rôle enregistré, sinon celui des tags", () =>
        {
            Assert.That(ClientPartnerRules.Role(null, ClientRules.ApplicationRole), Is.EqualTo(ServerRole.Application));
            Assert.That(ClientPartnerRules.Role(null, "MariaDB"), Is.EqualTo(ServerRole.Database));
            Assert.That(ClientPartnerRules.Role(ServerRole.Firewall, "MariaDB"), Is.EqualTo(ServerRole.Firewall));
            Assert.That(ClientPartnerRules.Role(null, "Web"), Is.Null);
        }),
        ("capacité : maxima sur 24 h et 30 jours, relevés plus vieux ignorés, disques sommés", () =>
        {
            RrdPoint P(double hoursAgo, double cpu, double mem) => new() { Time = _Now.AddHours(-hoursAgo), Cpu = cpu, MemUsed = mem };
            RrdPoint[] day = [P(1, 0.2, 400), P(10, 0.55, 500), P(30, 0.99, 1000)];
            RrdPoint[] month = [P(24 * 3, 0.8, 900), P(24 * 29, 0.4, 950), P(24 * 40, 1, 1000)];
            ClientDiskDto[] disks = [new() { VmId = 1, UsedBytes = 30, TotalBytes = 100 }, new() { VmId = 1, UsedBytes = 10, TotalBytes = 50 }];
            var cap = ClientPartnerRules.Capacity(day, month, 1000, _Now, disks);
            Assert.That(cap with { Day = null, Month = null }, Is.EqualTo(new ServerCapacity(40, 150, 55, 50, 80, 95)));
            Assert.That(ClientPartnerRules.Capacity([], [], 0, _Now, []) with { Day = null, Month = null }, Is.EqualTo(new ServerCapacity(null, null, null, null, null, null)));
            // Bounded curves: one point per half hour (24 h) and per day (30 d), at the time of the peak; nothing outside the period, never an invented 0%.
            Assert.That(cap.Day, Is.EqualTo(new[] { new UsagePoint(_Now.AddHours(-10), 55, 50), new UsagePoint(_Now.AddHours(-1), 20, 40) }));
            Assert.That(cap.Month, Is.EqualTo(new[] { new UsagePoint(_Now.AddHours(-24 * 29), 40, 95), new UsagePoint(_Now.AddHours(-24 * 3), 80, 90) }));
            Assert.That(ClientPartnerRules.Series([P(1.2, 0.2, 400), P(1.3, 0.6, 100), P(1.4, double.NaN, double.NaN)], 1000, _Now.AddHours(-24), TimeSpan.FromMinutes(30)),
                Is.EqualTo(new[] { new UsagePoint(_Now.AddHours(-1.3), 60, 40) }));
        }),
        ("historique du client : action sans libellé propre → celui du journal (« VM créée »), jamais le code brut ; détail du rangement lisible", () =>
        {
            Assert.That(ClientRules.ActionTitle(AuditActions.VmCreate), Is.EqualTo(AuditDisplay.ActionLabel(AuditActions.VmCreate)).And.Not.EqualTo(AuditActions.VmCreate));
            Assert.That(ClientPartnerRules.RoleLabel(ServerRole.Database), Is.EqualTo(global::Entities.Resources.Messages.ServerRole_Database));
            Assert.That(ClientPartnerRules.EnvironmentLabel(null), Is.EqualTo("-"));
        }),
        ("supprimer un partenaire : refusé avec des clients (combien) ou un groupe relié ; nom retapé à l'identique", () =>
        {
            Assert.That(ClientPartnerRules.DeleteBlock("Delta", 1, 0), Does.Contain("1 client"));
            Assert.That(ClientPartnerRules.DeleteBlock("Delta", 3, 0), Does.Contain("3"));
            Assert.That(ClientPartnerRules.DeleteBlock("Delta", 0, 1), Is.Not.Null);
            Assert.That(ClientPartnerRules.DeleteBlock("Delta", 0, 0), Is.Null);
            Assert.That(ClientPartnerRules.DeleteConfirmed("Delta Conseil", " Delta Conseil "), Is.True);
            Assert.That(ClientPartnerRules.DeleteConfirmed("Delta Conseil", "delta conseil"), Is.True, "casse libre, règle commune");
            Assert.That(ClientPartnerRules.DeleteConfirmed("Delta Conseil", null), Is.False);
            Assert.That(ClientPartnerRules.DeleteConfirmed("delta", "DELTA"), Is.True, "on retape le code");
            Assert.That(ClientPartnerRules.DeleteConfirmed("delta", "Delta Conseil"), Is.False, "le nom ne suffit plus");
        }),
        ("partenaire : datacenter et pool vont ensemble, code au format client", () =>
        {
            Assert.That(ClientPartnerRules.Validate(new PartnerUpsertRequest { Code = "delta", Name = "Delta Conseil" }), Is.Null);
            Assert.That(ClientPartnerRules.Validate(new PartnerUpsertRequest { Code = "delta", Name = "Delta", Pool = "delta" }), Is.Not.Null);
            Assert.That(ClientPartnerRules.Validate(new PartnerUpsertRequest { Code = "Delta Conseil", Name = "Delta" }),
                Is.EqualTo(global::Entities.Resources.Messages.Partners_Validation_Code));
        }));

    [TestCase(ServerEnvironment.Production, ServerRole.Database, "Production/Base de données")]
    [TestCase(ServerEnvironment.Production, null, "Production")]
    [TestCase(null, ServerRole.Database, "Base de données")]
    [TestCase(null, null, "-")]
    public void ClassLabel_WhenAPartIsMissing_ShouldNotLeaveADanglingSlash(ServerEnvironment? environment, ServerRole? role, string expected)
    {
        var label = ClientPartnerRules.ClassLabel(environment, role);

        Assert.That(label, Is.EqualTo(expected));
        // What the client history shows of it (ClientHistoryLines.Short): never "= Production/ ".
        Assert.That(ClientHistoryLines.Short($"1 machine(s) rangée(s) : vm-1 = {label}"), Does.Not.EndWith("/"));
    }
}
