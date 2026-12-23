using System.Net;
using Entities.Models;
using Entities.Services;
using Wilco.FakePve;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     SSH key script against the fake Proxmox: a node with an older script without sysstat is updated through wilco's
///     path; the new script installs sysstat on the following "check" (only once), or, if apt refuses, the reason is stated plainly rather than
///     "iostat absent". "What the script does" is returned with the key state, generated from the command list.
/// </summary>
[TestFixture]
public sealed class NodeScriptDependenciesIntegrationTests
{
    private readonly SharedApiHosts _Hosts = new();
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;

    [TearDown]
    public void TearDown() => _Client.Dispose();

    [OneTimeTearDown]
    public async Task OneTimeTearDown() => await _Hosts.DisposeAsync();

    [Test]
    public async Task UpdateScript_WhenTheNodeLacksSysstat_ShouldInstallItOnceAndSayItInTheMessage()
    {
        var (dc, node) = await SetUpAsync();
        Assert.That(_Factory.FakePveState.SysstatInstalledOn(node), Is.False, "script plus ancien : rien n'est installé");

        var update = await PostAsync<NodeSshTestDto>($"/api/node-ssh/script/{dc.Id}/{node}", new { });
        var again = await PostAsync<NodeSshTestDto>($"/api/node-ssh/script/{dc.Id}/{node}", new { });
        var status = await GetAsync<NodeSshStatusDto>("/api/node-ssh");

        Assert.Multiple(() =>
        {
            Assert.That(update.Success, Is.True, update.Message);
            Assert.That(update.Message, Does.Contain($"script de maintenance en version {NodeSshRules.ScriptVersionText}").And.Contain("Paquets installés par le script : sysstat."));
            Assert.That(_Factory.FakePveState.SysstatInstalledOn(node), Is.True, "iostat est là : « Disques · IOPS » se remplit");
            Assert.That(again.Success, Is.True);
            Assert.That(status.Hosts.Single(h => h.Node == node).ScriptVersion, Is.EqualTo(NodeSshRules.ScriptVersion));
        });
    }

    [Test]
    public async Task UpdateScript_WhenAptRefusesToInstall_ShouldSayWhyInPlainWordsAndKeepTheNewScript()
    {
        var (dc, node) = await SetUpAsync();
        _Factory.FakePveState.FailSshDependencies(node, "E: Unable to locate package sysstat");

        var update = await PostAsync<NodeSshTestDto>($"/api/node-ssh/script/{dc.Id}/{node}", new { });
        var status = await GetAsync<NodeSshStatusDto>("/api/node-ssh");

        Assert.Multiple(() =>
        {
            Assert.That(update.Success, Is.False);
            Assert.That(update.Message, Does.Contain("l'installation de ses paquets a échoué").And.Contain("sysstat: E: Unable to locate package sysstat").And.Contain("/etc/wilco-maint/deps.log"));
            Assert.That(update.Message, Does.Not.Contain("iostat absent"));
            Assert.That(_Factory.FakePveState.SysstatInstalledOn(node), Is.False);
            Assert.That(status.Hosts.Single(h => h.Node == node).ScriptVersion, Is.EqualTo(NodeSshRules.ScriptVersion), "le script, lui, est à jour");
        });

        // Apt fixed: updating the script again reruns the installation (the version marker is cleared).
        _Factory.FakePveState.FailSshDependencies(node, null);
        var retry = await PostAsync<NodeSshTestDto>($"/api/node-ssh/script/{dc.Id}/{node}", new { });
        Assert.Multiple(() =>
        {
            Assert.That(retry.Success, Is.True, retry.Message);
            Assert.That(_Factory.FakePveState.SysstatInstalledOn(node), Is.True);
        });
    }

    [Test]
    public async Task Status_ShouldCarryWhatTheScriptDoesGeneratedFromItsCommandList()
    {
        var (_, _) = await SetUpAsync();

        var status = await GetAsync<NodeSshStatusDto>("/api/node-ssh");

        Assert.Multiple(() =>
        {
            Assert.That(status.Doc, Is.Not.Null);
            Assert.That(status.Doc!.Commands.Select(c => c.Word), Is.EqualTo(Enum.GetValues<NodeSshCommand>().Select(NodeSshRules.Wire)));
            Assert.That(status.Doc.Commands.Single(c => c.Word == "disk-io").Text, Does.Contain("sysstat"));
            Assert.That(status.Doc.Packages.Select(p => p.Package), Does.Contain("sysstat"));
            Assert.That(status.Doc.Version, Is.EqualTo(status.ScriptVersion));
        });
    }

    // ------------------------------------------------------------------ outils

    /// <summary>A demo node without sysstat, whose script predates the dependencies.</summary>
    private async Task<(DatacenterDto Dc, string Node)> SetUpAsync()
    {
        _Factory = await _Hosts.GetAsync(settings: new Dictionary<string, string> { ["Wilco:SimulatedNodeShell"] = "true" });
        await _Factory.InitializeFakePveAsync(o => o with { SshScriptVersion = 30 }, seed: 1);
        _Client = _Factory.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        Assert.That((await _Client.PostAsync("/api/node-ssh/key", null)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        var node = new[] { "pve-node-01", "pve-node-02", "pve-node-03" }.First(FakePveState.IostatMissingOn);
        Assert.That((await PostAsync<NodeSshTestDto>($"/api/node-ssh/test/{dc.Id}/{node}", new { })).Success, Is.True);
        return (dc, node);
    }

    private Task<T> GetAsync<T>(string url) => _Client.GetDataAsync<T>(url);

    private Task<T> PostAsync<T>(string url, object body) => _Client.PostDataAsync<T>(url, body);
}
