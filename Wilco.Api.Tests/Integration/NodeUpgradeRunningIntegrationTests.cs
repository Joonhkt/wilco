using System.Net;
using Entities.Models;
using Entities.Services;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Update of a node already running (wilco-upgrade unit started by a previous job): with an old script, its end was awaited
///     then reported successful whatever happened; with the up-to-date script (installed first by self-update), its real outcome is returned.
/// </summary>
[TestFixture]
public sealed class NodeUpgradeRunningIntegrationTests
{
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;
    private DatacenterDto _Datacenter = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory(settings: new Dictionary<string, string> { ["Wilco:SimulatedNodeShell"] = "true" });
        await _Factory.InitializeFakePveAsync(pve: o => o with { SshScriptVersion = 27 });
        _Client = _Factory.CreateClient();
        _Datacenter = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        Assert.That((await _Client.PostAsync("/api/node-ssh/key", null)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        foreach (var node in new[] { "pve-node-01", "pve-node-02" })
            await _Client.PostAsync($"/api/node-ssh/test/{_Datacenter.Id}/{node}", null);
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
    }

    [Test]
    public async Task Upgrade_WhenOneIsAlreadyRunningAndFails_ShouldReportTheFailure()
    {
        _Factory.FakePveState.UpgradeAlreadyRunning["pve-node-01"] = true;

        var run = await UpgradeAsync("pve-node-01");

        Assert.Multiple(() =>
        {
            Assert.That(_Factory.FakePveState.Shell("pve-node-01").Version, Is.EqualTo(NodeSshRules.ScriptVersion), "script à jour posé avant");
            Assert.That(run.Success, Is.False, "plus « réussie » quoi qu'il arrive");
            Assert.That(run.Stderr, Does.Contain("journalctl -u wilco-upgrade.service"));
        });
    }

    [Test]
    public async Task Upgrade_WhenOneIsAlreadyRunningAndSucceeds_ShouldSayItWaitedForIt()
    {
        _Factory.FakePveState.UpgradeAlreadyRunning["pve-node-02"] = false;

        var run = await UpgradeAsync("pve-node-02");

        Assert.Multiple(() =>
        {
            Assert.That(run.Success, Is.True, run.Error);
            Assert.That(run.Tail, Does.Contain("mise à jour déjà en cours : fin attendue"));
        });
    }

    private async Task<NodeSshRun> UpgradeAsync(string node)
    {
        var datacenter = await _Factory.Services.GetRequiredService<IInventoryService>().GetDatacenterAsync(_Datacenter.Id, CancellationToken.None);
        return await _Factory.Services.GetRequiredService<NodeSshService>()
            .RunAsync(datacenter, node, NodeSshCommand.Upgrade, AppUser.System, static _ => Task.CompletedTask, CancellationToken.None);
    }
}
