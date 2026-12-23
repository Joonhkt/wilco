using System.Net;
using Entities.Models;
using Entities.Services;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Retained script version outdated: the database said a version for pve-demo3 whose script was older, and "ceph-reset"
///     ended in "command refused". The version is read again, the script updated through the key, then the command replayed; too old
///     to update itself, nothing is started and the reason is stated.
/// </summary>
[TestFixture]
public sealed class StaleScriptVersionIntegrationTests
{
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;
    private DatacenterDto _Datacenter = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory(settings: new Dictionary<string, string> { ["Wilco:SimulatedNodeShell"] = "true" });
        await _Factory.InitializeFakePveAsync();
        _Client = _Factory.CreateClient();
    }

    [SetUp]
    public async Task SetUp()
    {
        await _Factory.ResetAsync();
        _Datacenter = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        Assert.That((await _Client.PostAsync("/api/node-ssh/key", null)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That((await _Client.PostAsync($"/api/node-ssh/test/{_Datacenter.Id}/pve-node-01", null)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
    }

    [Test]
    public async Task Run_WhenTheRetainedVersionIsStaleAndTheScriptCanSelfUpdate_ShouldUpdateThenRunTheCommand()
    {
        _Factory.FakePveState.Shell("pve-node-01").Downgrade(NodeSshRules.MinVersion(NodeSshCommand.CephReset) - 1);

        var run = await RunResetAsync();

        Assert.Multiple(() =>
        {
            Assert.That(run.Success, Is.True, run.Error);
            Assert.That(_Factory.FakePveState.Shell("pve-node-01").Version, Is.EqualTo(NodeSshRules.ScriptVersion), "script mis à jour par la clé");
            Assert.That(_Factory.FakePveState.CephRescues, Does.Contain("pve-node-01/ceph-reset osd.0"));
        });
    }

    [Test]
    public async Task Run_WhenSeveralCommandsStartTogetherOnAStaleScript_ShouldSelfUpdateOnce()
    {
        // Five commands together on an outdated script each sent "self-update"; on the node, the
        // losers failed ("mv: cannot stat …new.body", shared temporary file). A single update, the others wait.
        var shell = _Factory.FakePveState.Shell("pve-node-01");
        shell.Downgrade(NodeSshRules.MinVersion(NodeSshCommand.CephReset) - 1);
        var before = shell.SelfUpdates;

        var runs = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => Task.Run(RunResetAsync)));

        Assert.Multiple(() =>
        {
            Assert.That(runs.Select(r => r.Error), Is.All.Null);
            Assert.That(shell.SelfUpdates - before, Is.EqualTo(1));
            Assert.That(shell.Version, Is.EqualTo(NodeSshRules.ScriptVersion));
        });
    }

    [Test]
    public async Task Run_WhenTheRetainedVersionIsStaleAndTheScriptIsTooOld_ShouldRunNothingAndSayTheScriptIsOutdated()
    {
        _Factory.FakePveState.Shell("pve-node-01").Downgrade(1);

        var run = await RunResetAsync();

        Assert.Multiple(() =>
        {
            Assert.That(run.Success, Is.False);
            Assert.That(run.Error, Does.Not.Contain("commande refusée"));
            Assert.That(run.Error, Does.Contain("version 1").And.Contain(NodeSshRules.MinVersion(NodeSshCommand.CephReset).ToString(System.Globalization.CultureInfo.InvariantCulture)));
            Assert.That(_Factory.FakePveState.CephRescues, Is.Empty);
        });
    }

    [Test]
    public async Task Run_WhenAScriptOfTheAppVersionDoesNotKnowAReadCommand_ShouldSayToUpdateItAndCountItAsLateUntilUpdated()
    {
        // Same version as Wilco, older content (node installed before "ceph-space" was added): Health said it was up to date and the
        // "Make room" window showed a raw "code 2".
        var shell = _Factory.FakePveState.Shell("pve-node-01");
        shell.Unknown.Add(NodeSshRules.Wire(NodeSshCommand.CephSpace));

        var first = await RunAsync(NodeSshCommand.CephSpace);
        var late = await StateAsync();
        var again = await RunAsync(NodeSshCommand.CephSpace);
        var update = await _Client.PostAsync($"/api/node-ssh/script/{_Datacenter.Id}/pve-node-01", null);
        var after = await RunAsync(NodeSshCommand.CephSpace);

        Assert.Multiple(() =>
        {
            Assert.That(first.Success, Is.False);
            Assert.That(first.Error, Does.Contain("trop ancien").And.Not.Contain("code 2"));
            Assert.That(first.Reason, Is.EqualTo(NodeSshVerifyReason.ScriptOld));
            Assert.That(late, Is.EqualTo(NodeSshScriptState.SelfUpdate), "compté par « Script de la clé SSH ancien »");
            Assert.That(again.Error, Does.Contain("trop ancien"), "un « check » du vieux script ne le remet pas à jour");
            Assert.That(update.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(after.Success, Is.True, after.Error);
        });
        Assert.That(await StateAsync(), Is.EqualTo(NodeSshScriptState.Current));
    }

    private async Task<NodeSshScriptState> StateAsync() =>
        (await _Factory.Services.GetRequiredService<NodeSshService>().GetStatusAsync(CancellationToken.None)).Hosts
        .Single(h => h.DatacenterId == _Datacenter.Id && h.Node == "pve-node-01").ScriptState;

    private async Task<NodeSshRun> RunAsync(NodeSshCommand command)
    {
        var datacenter = await _Factory.Services.GetRequiredService<IInventoryService>().GetDatacenterAsync(_Datacenter.Id, CancellationToken.None);
        return await _Factory.Services.GetRequiredService<NodeSshService>().RunAsync(datacenter, "pve-node-01", command, AppUser.System,
            static _ => Task.CompletedTask, CancellationToken.None);
    }

    private async Task<NodeSshRun> RunResetAsync()
    {
        var datacenter = await _Factory.Services.GetRequiredService<IInventoryService>().GetDatacenterAsync(_Datacenter.Id, CancellationToken.None);
        return await _Factory.Services.GetRequiredService<NodeSshService>().RunAsync(datacenter, "pve-node-01", NodeSshCommand.CephReset, AppUser.System,
            static _ => Task.CompletedTask, CancellationToken.None, "osd.0");
    }
}
