using Entities.Constants;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Pure rules of the Clients area: codes that prefix another, texts per language, registry tab, package duplicates.</summary>
[TestFixture]
public sealed class ClientsPageRulesTests
{
    private static ClientDto Client(string code, string name) => new() { Code = code, Name = name, DatacenterId = "metz", Pool = code };

    [TestCase("ACME", "?tab=x", "/clients/acme?tab=x")]
    [TestCase("Acmé", "", "/clients/acm%C3%A9")]
    [TestCase("\u00C9", "#top", "/clients/%C3%A9#top")]
    [TestCase("acme", "", null)]
    [TestCase("acmé", "", null)]
    public void LowercaseCodeTarget_WhenTheCodeHasCapitals_ShouldPointToTheEscapedLowercaseFormOnce(string code, string suffix, string? expected)
    {
        var target = ClientRules.LowercaseCodeTarget(code, suffix);

        Assert.Multiple(() =>
        {
            Assert.That(target, Is.EqualTo(expected));
            if (target is not null)
                Assert.That(ClientRules.LowercaseCodeTarget(Uri.UnescapeDataString(target["/clients/".Length..].Split('?', '#')[0]), ""), Is.Null, "une fois redirigé, plus de redirection");
        });
    }

    [Test]
    public void ConnectionsOfVms_WhenAnotherVmNameExtendsAnAllowedOne_ShouldNotShowItsConnections()
    {
        GuacamoleConnectionDto[] connections =
        [
            new() { Identifier = "1", Name = "acme-db (SSH)" }, new() { Identifier = "2", Name = "acme-db-replica (SSH)" }
        ];

        var shown = ClientRules.ConnectionsOfVms(connections, ["acme-db"], ["acme-db", "acme-db-replica"]);

        Assert.That(shown.Select(c => c.Identifier), Is.EqualTo(new[] { "1" }));
    }

    [Test]
    public void ConnectionsOfVms_WhenTheLongerVmIsAllowedToo_ShouldShowItsConnections()
    {
        GuacamoleConnectionDto[] connections = [new() { Identifier = "2", Name = "acme-db-replica (SSH)" }];

        Assert.That(ClientRules.ConnectionsOfVms(connections, ["acme-db", "acme-db-replica"], ["acme-db", "acme-db-replica"]), Has.Count.EqualTo(1));
    }

    [Test]
    public void MonitorsOfVms_WhenAnotherVmNameExtendsAnAllowedOne_ShouldNotShowItsProbes()
    {
        UptimeMonitorDto[] monitors = [new() { Id = 1, Name = "acme-db · MariaDB" }, new() { Id = 2, Name = "acme-db-replica · MariaDB" }];

        Assert.That(ClientRules.MonitorsOfVms(monitors, ["acme-db"], ["acme-db", "acme-db-replica"]).Select(m => m.Id), Is.EqualTo(new[] { 1 }));
    }

    [Test]
    public void ClientsWithConnections_WhenOtherClientHasLongerCode_ShouldNotCountTheShorterOne()
    {
        var clients = new[] { Client("acme", "ACME"), Client("acme-lyon", "ACME Lyon") };
        GuacamoleConnectionDto[] connections = [new() { Identifier = "1", Name = "acme-lyon-app-01 (RDP)" }];

        Assert.That(ConnectorReadiness.ClientsWithConnections(connections, clients), Is.EqualTo(1), "la connexion d'acme-lyon n'est pas à acme");
    }

    [Test]
    public void Uptime_WhenFullAndEnglish_ShouldUseTheEnglishPercentSign()
    {
        using var _ = new CultureScope("en");

        Assert.Multiple(() =>
        {
            Assert.That(ClientOverview.Uptime(1), Is.EqualTo("100%"));
            Assert.That(ClientOverview.Uptime(0.999), Is.EqualTo("99.90%"));
        });
    }

    [Test]
    public void Uptime_WhenFullAndFrench_ShouldKeepTheSpace()
    {
        using var _ = new CultureScope("fr-FR");

        Assert.That(ClientOverview.Uptime(1), Is.EqualTo("100 %"));
    }

    [Test]
    public void OsEndedMessage_WhenEnglish_ShouldNotPutASpaceBeforeColon()
    {
        using var _ = new CultureScope("en");

        Assert.That(ClientRules.OsEndedMessage("Debian 11", null), Does.StartWith("Debian 11: ").And.Not.Contain(" : "));
    }

    [Test]
    public void OsEndedMessage_WhenFrench_ShouldKeepTheSpaceBeforeColon()
    {
        using var _ = new CultureScope("fr-FR");

        Assert.That(ClientRules.OsEndedMessage("Debian 11", null), Does.StartWith("Debian 11 : "));
    }

    [TestCase("clients/registry", ClientRegistryTab.Clients)]
    [TestCase("clients/partners", ClientRegistryTab.Partners)]
    [TestCase("clients/detected", ClientRegistryTab.Detected)]
    [TestCase("clients/partners?canal=x", ClientRegistryTab.Partners)]
    [TestCase("Clients/Detected#top", ClientRegistryTab.Detected)]
    [TestCase("clients/partners/acme", ClientRegistryTab.Clients)]
    public void TabOfAddress_WhenAddressIsGiven_ShouldFollowIt(string address, ClientRegistryTab expected) =>
        Assert.That(ClientBoard.TabOfAddress(address), Is.EqualTo(expected));

    [Test]
    public void DuplicateChoice_WhenSameMachineAndPackageTwice_ShouldGiveThePair()
    {
        ClientAppChoice[] choices =
        [
            new() { Machine = "acme-app", PackageId = 1 }, new() { Machine = "acme-app", PackageId = 2 }, new() { Machine = "acme-app", PackageId = 1 }
        ];

        Assert.Multiple(() =>
        {
            Assert.That(AppPackageRules.DuplicateChoice(choices), Is.EqualTo(("acme-app", 1L)));
            Assert.That(AppPackageRules.DuplicateChoice(choices.Take(2)), Is.Null);
        });
    }

    [Test]
    public void CollisionCc_WhenTheOwnerIsHidden_ShouldNotNameIt()
    {
        var plan = ClientNetworkDeployRules.Plan(ClientNetworkPlan.Default, new DatacenterRef("metz", "Metz", DatacenterProtection.Test), "alu", "Alu", 10, 13,
            new ClientNetworkTaken(new Dictionary<int, string> { [10] = "" }, [], [], []));

        Assert.That(plan.Collisions, Has.Some.Contains("10").And.None.Contains("()"));
    }

    [Test]
    public void Plan_WhenCcTakenByOutOfScopeClient_ShouldNotRevealItsName()
    {
        var grants = AccessRules.Grants([new AssignmentDto { PrincipalId = "p", Profile = Profiles.OperateurClient, ScopeType = ScopeType.Datacenter, ScopeId = "metz" }]);
        (int, string, string, string?)[] owners = [(10, "Client de Paris", "paris", "paris-1"), (11, "Client de Metz", "metz", null), (10, "Autre", "metz", null)];

        var ccs = ClientNetworkDeployRules.TakenCcs(owners, grants);

        Assert.Multiple(() =>
        {
            Assert.That(ccs[10], Is.Empty, "datacenter hors des droits : n° pris, nom caché");
            Assert.That(ccs[11], Is.EqualTo("Client de Metz"));
        });
    }

    [Test]
    public void Plan_WhenCodeIsTakenByOutOfScopeClient_ShouldNotRevealItsName()
    {
        var grants = AccessRules.Grants([new AssignmentDto { PrincipalId = "p", Profile = Profiles.OperateurClient, ScopeType = ScopeType.Datacenter, ScopeId = "metz" }]);
        var registry = new[] { Client("paris-1", "Client de Paris") with { DatacenterId = "paris" }, Client("metz-1", "Client de Metz") };

        var hidden = ClientNetworkDeployRules.HiddenCodes(registry, grants);
        var parisPlan = ClientNetworkDeployRules.Plan(ClientNetworkPlan.Default, new DatacenterRef("metz", "Metz", DatacenterProtection.Test), "paris-1", "X", 20, 20,
            new ClientNetworkTaken(new Dictionary<int, string>(), [], [], registry, hidden));
        var metzPlan = ClientNetworkDeployRules.Plan(ClientNetworkPlan.Default, new DatacenterRef("metz", "Metz", DatacenterProtection.Test), "metz-1", "X", 20, 20,
            new ClientNetworkTaken(new Dictionary<int, string>(), [], [], registry, hidden));

        Assert.Multiple(() =>
        {
            Assert.That(hidden, Is.EqualTo(new[] { "paris-1" }));
            Assert.That(parisPlan.Collisions, Has.Some.Contains("paris-1").And.None.Contains("Client de Paris"));
            Assert.That(metzPlan.Collisions, Has.Some.Contains("Client de Metz"));
        });
    }
}
