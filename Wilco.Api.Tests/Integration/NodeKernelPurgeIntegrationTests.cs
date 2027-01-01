using System.Net;
using System.Net.Http.Json;
using Entities.Models;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     "Purge old kernels" from Health: the action says what it removed, and the dot leaves the current reading of the page
///     (without "refresh") once the background check is done.
/// </summary>
[TestFixture]
[Category("Integration")]
[NonParallelizable]
public sealed class NodeKernelPurgeIntegrationTests
{
    private const string Short = "pve-node-02";

    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory(settings: new Dictionary<string, string> { ["Wilco:SimulatedNodeShell"] = "true" });
        await _Factory.InitializeFakePveAsync(pve: o => o with { BootShortNodes = [Short] });
        _Client = _Factory.CreateClient();
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
    }

    [Test]
    public async Task Purge_WhenDone_ShouldSayWhatWasRemovedAndLeaveThePointOffThePlainRead()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Production);
        await _Client.PostAsync("/api/node-ssh/key", null);
        await _Client.PostAsync($"/api/node-ssh/test/{dc.Id}/{Short}", null);
        await _Client.GetAsync("/api/health?refresh=true");
        await _Client.ArmAsync(dc.Id);
        var url = $"/api/health/fix/{HealthCheckIds.NodeBootSpace}/{Short}?target={dc.Id}";

        var shown = (await _Client.GetFromJsonAsync<ApiResponse<HealthFixDto>>(url, ApiFactory.Json))!.Data!;
        var done = await _Client.PostAsJsonAsync(url, new HealthFixRequest { Shown = shown.Shown }, ApiFactory.Json);
        var result = (await done.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json))!.Data!;

        List<HealthFindingDto> left = [];
        for (var i = 0; i < 40; i++)
        {
            var plain = (await _Client.GetFromJsonAsync<ApiResponse<HealthReportDto>>("/api/health", ApiFactory.Json))!.Data!;
            left = [.. plain.Findings.Where(f => f.Check is HealthCheckIds.NodeBootSpace or HealthCheckIds.NodeKernels && f.Subject == Short)];
            if (left.Count == 0)
                break;
            await Task.Delay(500);
        }

        Assert.Multiple(() =>
        {
            Assert.That(done.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(result.Done, Does.Contain("5"), "le geste dit combien de noyaux sont partis : tous ceux que la fenêtre annonçait");
            Assert.That(left, Is.Empty, "le point ne reste pas affiché après le geste");
        });
    }

    /// <summary>
    ///     Script from 0.25.x (it knows "boot-facts", not yet the purge of series): the window announces the kernels right away and a single
    ///     action purges, the script being updated through the key just before; before, the first click only updated the script and
    ///     returned success without having purged anything.
    /// </summary>
    [Test]
    public async Task Purge_WhenTheNodeScriptIsOlderThanTheSeriesPurge_ShouldUpdateItAndPurgeInOneGesture()
    {
        await using var factory = new ApiFactory(settings: new Dictionary<string, string> { ["Wilco:SimulatedNodeShell"] = "true" });
        await factory.InitializeFakePveAsync(pve: o => o with { BootShortNodes = [Short], SshScriptVersion = global::Entities.Services.NodeSshRules.BootCephSince });
        using var client = factory.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Production);
        await client.PostAsync("/api/node-ssh/key", null);
        await client.PostAsync($"/api/node-ssh/test/{dc.Id}/{Short}", null);
        await client.GetAsync("/api/health?refresh=true");
        await client.ArmAsync(dc.Id);
        var url = $"/api/health/fix/{HealthCheckIds.NodeBootSpace}/{Short}?target={dc.Id}";

        var shown = (await client.GetFromJsonAsync<ApiResponse<HealthFixDto>>(url, ApiFactory.Json))!.Data!;
        var done = await client.PostAsJsonAsync(url, new HealthFixRequest { Shown = shown.Shown }, ApiFactory.Json);
        var result = (await done.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json))!.Data;

        Assert.Multiple(() =>
        {
            Assert.That(global::Entities.Services.NodeSshRules.MinVersion(global::Entities.Services.NodeSshCommand.KernelPurge), Is.GreaterThan(global::Entities.Services.NodeSshRules.BootCephSince),
                "le script du test sait lire, pas purger les séries");
            Assert.That(shown.Icon, Is.EqualTo("bi-trash"), "la fenêtre propose la purge (noyaux annoncés), pas « Mettre à jour le script »");
            Assert.That(done.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(result?.Done, Does.Contain("5"), "un seul geste : script mis à jour par la clé, puis les noyaux purgés");
            Assert.That(result?.Output, Does.Contain("# " + Short + " : kernel-purge").And.Contain("removed=proxmox-kernel-6.8").And.Contain("purged=5"), "console du geste");
        });
    }
}
