using System.Net;
using System.Net.Http.Json;
using Entities.Models;
using Entities.Resources;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Boot and kernels against the fake Proxmox (script played by it, pve-node-02 short of room): dot "no more room for a
///     new kernel", "Purge old kernels" refused without arming, done once armed, audited 2360, dot gone on the next reading.
/// </summary>
[TestFixture]
[Category("Integration")]
[NonParallelizable]
public sealed class NodeBootIntegrationTests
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
    public async Task Health_WhenANodeHasNoRoomForAKernel_ShouldShowThePointAndPurgeOnlyWhenArmed()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Production);
        var withoutKey = await HealthAsync();
        Assert.That((await _Client.PostAsync("/api/node-ssh/key", null)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        foreach (var node in new[] { "pve-node-01", Short, "pve-node-03" })
            await _Client.PostAsync($"/api/node-ssh/test/{dc.Id}/{node}", null);
        var before = await HealthAsync();
        var url = $"/api/health/fix/{HealthCheckIds.NodeBootSpace}/{Short}?target={dc.Id}";
        var read = await _Client.GetAsync(url);
        Assert.That(read.IsSuccessStatusCode, Is.True, await read.Content.ReadAsStringAsync());
        var diagnosis = (await read.Content.ReadFromJsonAsync<ApiResponse<HealthFixDto>>(ApiFactory.Json))!.Data!;
        var locked = await _Client.PostAsJsonAsync(url, new HealthFixRequest(), ApiFactory.Json);
        await _Client.ArmAsync(dc.Id);
        var unseen = await _Client.PostAsJsonAsync(url, new HealthFixRequest(), ApiFactory.Json);
        var done = await _Client.PostAsJsonAsync(url, new HealthFixRequest { Shown = diagnosis.Shown }, ApiFactory.Json);
        var audit = (await _Client.GetFromJsonAsync<ApiResponse<AuditPage>>($"/api/audit?datacenterId={dc.Id}&action={AuditActions.NodeDiskClean}&pageSize=50",
            ApiFactory.Json))!.Data!;
        var after = await HealthAsync();
        Assert.Multiple(() =>
        {
            Assert.That(withoutKey.Findings.Where(f => f.Check is HealthCheckIds.NodeBootSpace or HealthCheckIds.NodeKernels), Is.Empty, "sans clé : pas de point");
            Assert.That(withoutKey.Skipped, Has.None.Contains(Messages.Sante_Check_Boot), "sans clé : pas de vérification non faite");
            var point = before.Findings.SingleOrDefault(f => f.Check == HealthCheckIds.NodeBootSpace);
            Assert.That(point?.Subject, Is.EqualTo(Short), string.Join(" ; ", before.Skipped));
            Assert.That(point?.Items.Count, Is.GreaterThan(0), "un noyau à purger par ligne");
            Assert.That((diagnosis.Gesture, diagnosis.Blocker), Is.EqualTo((Messages.Sante_Fix_Kernels_Gesture, (string?)null)), diagnosis.Cause);
            Assert.That(locked.IsSuccessStatusCode, Is.False, "non armé : veto");
            Assert.That(unseen.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "noyaux pas montrés : rien n'est purgé");
            Assert.That(done.StatusCode, Is.EqualTo(HttpStatusCode.OK), done.Content.ReadAsStringAsync().Result);
            Assert.That(audit.Items.Select(e => e.Success), Is.EqualTo(new[] { true }), "purge auditée 2360, une fois");
            Assert.That(after.Findings.Where(f => f.Check == HealthCheckIds.NodeBootSpace), Is.Empty, "point parti à la lecture suivante");
        });
    }

    private async Task<HealthReportDto> HealthAsync() =>
        (await _Client.GetFromJsonAsync<ApiResponse<HealthReportDto>>("/api/health?refresh=true", ApiFactory.Json))!.Data!;
}
