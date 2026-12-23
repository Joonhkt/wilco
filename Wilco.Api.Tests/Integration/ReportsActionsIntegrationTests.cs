using System.Net;
using System.Net.Http.Json;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Reports, actions against the fake Proxmox: "Ignore…" on a VM of the DR Capacity (Health decision, only once,
///     reason required) and "Apply" the proposed number of PGs of a Ceph pool (value validated again, Proxmox task).
/// </summary>
[TestFixture]
public sealed class ReportsActionsIntegrationTests
{
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;
    private DatacenterDto _Dc = null!;

    [OneTimeSetUp]
    public async Task SetUp()
    {
        _Factory = new ApiFactory();
        // Healthy Ceph (rebuild finished, no flag): "Apply" is refused on a sick Ceph.
        await _Factory.InitializeFakePveAsync(o => o with { CephRecovery = TimeSpan.Zero, CephFlags = [] });
        _Client = _Factory.CreateClient();
        _Dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
    }

    [OneTimeTearDown]
    public async Task TearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
    }

    [Test]
    public async Task IgnorePraRisk_ShouldKeepADecisionOnceAndRequireAReason()
    {
        var capacity = await GetAsync<CapacityReportDto>($"/api/datacenters/{_Dc.Id}/capacity");
        var vmId = capacity.Nodes.SelectMany(n => n.Placements.Select(p => p.VmId).Concat(n.NotRelocatable.Select(g => g.VmId))).First();

        var noReason = await _Client.PostAsJsonAsync("/api/reports/pra/decisions", new PraIgnoreRequest { DatacenterId = _Dc.Id, VmId = vmId, Days = 30 });
        var response = await _Client.PostAsJsonAsync("/api/reports/pra/decisions",
            new PraIgnoreRequest { DatacenterId = _Dc.Id, VmId = vmId, Comment = "VM de dev, pas de PRA", Days = 30 });
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<HealthDecisionDto>>(ApiFactory.Json);
        var again = await _Client.PostAsJsonAsync("/api/reports/pra/decisions",
            new PraIgnoreRequest { DatacenterId = _Dc.Id, VmId = vmId, Comment = "encore", Days = 30 });
        var listed = await GetAsync<IReadOnlyList<HealthDecisionDto>>("/api/health/decisions");

        Assert.Multiple(() =>
        {
            Assert.That(noReason.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(body!.Data is { Check: PraView.Check, Comment: "VM de dev, pas de PRA", ExpiresAt: not null }, Is.True);
            Assert.That(body.Data!.Key, Is.EqualTo(PraView.Key(_Dc.Id, vmId)));
            Assert.That(again.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(listed.Count(d => d.Active && d.Check == PraView.Check), Is.EqualTo(1));
        });
    }

    [Test]
    public async Task ApplyCephPg_ShouldWriteOnlyTheProposedValue()
    {
        var report = await GetAsync<CephReportDto>($"/api/datacenters/{_Dc.Id}/ceph?refresh=true");
        var pool = report.Pools.First(p => CephReportView.PgTarget(p) is not null);
        var target = CephReportView.PgTarget(pool)!.Value;

        var wrong = await _Client.PostAsJsonAsync($"/api/datacenters/{_Dc.Id}/ceph/pools/{pool.Name}/pg", new CephPgRequest { PgNum = target * 4 });
        var unknown = await _Client.PostAsJsonAsync($"/api/datacenters/{_Dc.Id}/ceph/pools/inconnu/pg", new CephPgRequest { PgNum = 64 });
        var response = await _Client.PostAsJsonAsync($"/api/datacenters/{_Dc.Id}/ceph/pools/{pool.Name}/pg", new CephPgRequest { PgNum = target });
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(wrong.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), "seule la valeur proposée s'écrit");
            Assert.That(unknown.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(body!.Data!.Upid, Does.Contain("cephsetpool"));
        });
    }

    private async Task<T> GetAsync<T>(string url)
    {
        var body = await _Client.GetFromJsonAsync<ApiResponse<T>>(url, ApiFactory.Json);
        return body!.Data!;
    }
}
