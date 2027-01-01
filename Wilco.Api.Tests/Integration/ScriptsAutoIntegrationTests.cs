using System.Net;
using Entities.Models;
using Entities.Services;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Services;
using Wilco.FakePve;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Server scripts updated at startup (<c>WILCO_SCRIPTS_AUTO</c>) against the fake Proxmox (key played by it): four
///     nodes with the old script; two updated, one in HA maintenance ignored, one failed; each server audited under its number, summary in the
///     bell.
/// </summary>
[TestFixture]
public sealed class ScriptsAutoIntegrationTests
{
    private readonly SharedApiHosts _Hosts = new();

    [OneTimeTearDown]
    public async Task OneTimeTearDown() => await _Hosts.DisposeAsync();

    [Test]
    public async Task RunAsync_WhenNodesHaveAnOlderScript_ShouldUpdateThemSkipMaintenanceAndAuditAndRingTheFailure()
    {
        var factory = await _Hosts.GetAsync(settings: new Dictionary<string, string> { ["Wilco:SimulatedNodeShell"] = "true" });
        await factory.InitializeFakePveAsync(Old, Old);
        using var client = factory.CreateClient();
        var dc = await client.PostDataAsync<DatacenterDto>("/api/datacenters", ApiFactory.FakeDatacenter("DC " + Guid.NewGuid().ToString("N")[..6], DatacenterProtection.Test));
        await ApiFactory.AllowAutomaticTasksAsync(client, dc.Id);
        Assert.That((await client.PostAsync("/api/node-ssh/key", null)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        foreach (var node in new[] { "pve-node-01", "pve-node-02", "pve-node-03", "pve-node-04" })
            Assert.That((await client.PostDataAsync<NodeSshTestDto>($"/api/node-ssh/test/{dc.Id}/{node}")).Success, Is.True);
        factory.FakePveState.Shell("pve-node-04").SelfUpdateFails = true;

        var line = await factory.Services.GetRequiredService<ScriptsAutoService>().RunAsync(CancellationToken.None);
        var audit = await client.GetDataAsync<AuditPage>($"/api/audit?action={AuditActions.NodeSshScriptAuto}");
        var bell = await client.GetDataAsync<BellDto>("/api/bell");

        var perNode = audit.Items.Where(e => e.EntityType == AuditEntityTypes.Node).ToList();
        Assert.Multiple(() =>
        {
            Assert.That(line, Does.StartWith("SCRIPTS-AUTO: updated=2 skipped=1 failed=1"));
            Assert.That(line, Does.Contain($"{dc.Name}/pve-node-03 (maintenance)"));
            Assert.That(factory.FakePveState.Shell("pve-node-01").Version, Is.EqualTo(NodeSshRules.ScriptVersion));
            Assert.That(factory.FakePveState.Shell("pve-node-02").Version, Is.EqualTo(NodeSshRules.ScriptVersion));
            Assert.That(factory.FakePveState.Shell("pve-node-03").SelfUpdates, Is.Zero, "nœud en maintenance : rien n'est envoyé");
            Assert.That(perNode.Select(e => (e.EntityId, e.Success)).Order(),
                Is.EqualTo(new[] { ("pve-node-01", true), ("pve-node-02", true), ("pve-node-04", false) }));
            Assert.That(perNode.Select(e => e.UserEmail).Distinct(), Is.EqualTo(new[] { ScriptsAutoService.User.Email }));
            Assert.That(perNode.Select(e => e.OperationNumber), Is.All.StartsWith("2388"), "son propre n° d'opération");
            Assert.That(audit.Items.Single(e => e.EntityType == AuditEntityTypes.Setting).Success, Is.False, "bilan en échec");
            Assert.That(bell.Items.Single(i => i.Key.StartsWith("admin:scripts-auto:", StringComparison.Ordinal)),
                Has.Property(nameof(BellItemDto.Tone)).EqualTo(BellTone.Warning)
                    .And.Property(nameof(BellItemDto.Link)).EqualTo(BellRules.ScriptsAutoLink)
                    .And.Property(nameof(BellItemDto.Title)).Contains("2 mis à jour, 1 ignorés, 1 en échec").And.Property(nameof(BellItemDto.Title)).Contains("pve-node-04"));
        });
    }

    /// <summary>Four nodes with an old script (complete, able to update itself), the third in HA maintenance.</summary>
    private static FakePveOptions Old(FakePveOptions o) => o with { NodeCount = 4, SshScriptVersion = 73, HaMaintenanceNodes = ["pve-node-03"] };
}
