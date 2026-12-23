using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Pure core of the MCP actions on clients and partners: inputs read or refused, page reused, preview.</summary>
[TestFixture]
public sealed class InfraMcpRulesSClientsTests
{
    [Test]
    public void ClientEntries_WhenWellOrBadlyWritten_ShouldParseOrRefuseWithoutRepeatingAValue()
    {
        var machines = InfraMcpRules.ClientMachines(["Application/Vm/Debian13/M", "database/lxc/debian12/s"], out var machinesProblem);
        var apps = InfraMcpRules.ClientApplications(["app1:12"], ["app1:12:admin_password=S3cret-Mcp"], out var appsProblem);
        InfraMcpRules.ClientApplications(["app1:12"], ["app2:12:admin_password=S3cret-Mcp"], out var orphanProblem);
        InfraMcpRules.ClientMachines(["Application/Vm/Debian13"], out var shortProblem);
        var servers = InfraMcpRules.ServerClasses(["101=Production/Database", "102=Test/-", "103=-/-"], out var serversProblem);
        InfraMcpRules.ServerClasses(["104=1/Database"], out var numberProblem);

        Assert.Multiple(() =>
        {
            Assert.That(machinesProblem, Is.Null);
            Assert.That(machines![1], Is.EqualTo(new ClientMachineRequest
            {
                Role = ClientMachineRole.Database, Kind = ClientMachineKind.Lxc, System = ClientMachineSystem.Debian12, Size = ClientMachineSize.S
            }));
            Assert.That(appsProblem, Is.Null);
            Assert.That(apps![0].Values["admin_password"], Is.EqualTo("S3cret-Mcp"));
            Assert.That(orphanProblem, Does.Contain("1").And.Not.Contain("S3cret"), "valeur d'une application absente : refusée, jamais recopiée");
            Assert.That(shortProblem, Is.Not.Null);
            Assert.That(serversProblem, Is.Null);
            Assert.That(servers, Is.EqualTo(new[]
            {
                new ServerClassItem { VmId = 101, Environment = ServerEnvironment.Production, Role = ServerRole.Database },
                new ServerClassItem { VmId = 102, Environment = ServerEnvironment.Test }, new ServerClassItem { VmId = 103 }
            }));
            Assert.That(numberProblem, Is.Not.Null, "un nombre n'est jamais pris pour une valeur");
        });
    }

    [Test]
    public void ClientSheet_WhenAClientIsEdited_ShouldKeepEveryFieldItDoesNotChange()
    {
        var current = new ClientDto
        {
            Code = "acme", Name = "Acme", DatacenterId = "dc1", Pool = "acme", SemaphoreProjectId = 3, SemaphoreEnvironmentId = 7, GuacamoleGroup = "g",
            UptimeFilter = "u", Contact = "c", MaintenanceWindow = "m", Notes = "n", Active = false, Version = 42
        };
        // Application version field set without naming it: the reused page keeps it like all the others.
        var version = typeof(ClientUpsertRequest).GetProperties().Single(p => p.Name.EndsWith("Version", StringComparison.Ordinal) && p.Name != nameof(ClientDto.Version));
        typeof(ClientDto).GetProperty(version.Name)!.SetValue(current, "9.1");

        var sheet = InfraMcpRules.ClientSheet(current);
        var shared = typeof(ClientUpsertRequest).GetProperties().Where(p => typeof(ClientDto).GetProperty(p.Name) is not null).ToList();

        Assert.Multiple(() =>
        {
            Assert.That(shared, Has.Count.EqualTo(14));
            foreach (var property in shared)
                Assert.That(property.GetValue(sheet)?.ToString(), Is.EqualTo(typeof(ClientDto).GetProperty(property.Name)!.GetValue(current)?.ToString()), property.Name);
        });
    }

    [Test]
    public void ClientActionsAndPreview_WhenReadByAnAgent_ShouldNameEachButtonOnceAndHideTheValues()
    {
        var plan = "Pool : acme";
        var first = InfraMcpRules.ClientPreviewId("deploy_client_deploy", "dc1", plan, ["password"]);

        Assert.Multiple(() =>
        {
            Assert.That(InfraMcpRules.ClientActions.Values, Is.EquivalentTo(Enum.GetValues<ClientActionKind>()), "chaque gros bouton, une fois");
            Assert.That(InfraMcpRules.ClientActions.Keys, Has.All.Not.Contain("My"), "noms neutres");
            Assert.That(InfraMcpRules.ClientPreviewId("deploy_client_deploy", "dc1", plan, ["password"]), Is.EqualTo(first), "même plan, mêmes noms");
            Assert.That(InfraMcpRules.ClientPreviewId("deploy_client_deploy", "dc1", "Pool : acme2", ["password"]), Is.Not.EqualTo(first), "plan changé");
            Assert.That(InfraMcpRules.ClientPreview(plan, first, "acme", false), Does.Contain(first).And.Contain("acme").And.Contain(plan));
        });
    }
}
