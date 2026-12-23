using System.Net.Http.Json;
using Entities.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Data;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     "Delete after" when creating a snapshot: the expiry plan follows the fate of the creation task, it does not remain for a
///     snapshot that does not exist.
/// </summary>
[TestFixture]
[Category("Integration")]
public sealed class SnapshotExpiryIntegrationTests
{
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;
    private DatacenterDto _Datacenter = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory();
        await _Factory.InitializeFakePveAsync(seed: 1);
        _Client = _Factory.CreateClient();
        _Datacenter = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        await _Client.ArmAsync(_Datacenter.Id);
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
    }

    private string Guests(int vmId) => $"/api/datacenters/{_Datacenter.Id}/guests/{vmId}";

    private async Task<SnapshotAutoState?> StateOfAsync(int vmId, string snapshot)
    {
        var contexts = _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>();
        await using var db = await contexts.CreateDbContextAsync();
        var rows = await db.SnapshotExpiries.AsNoTracking().Where(s => s.DatacenterId == _Datacenter.Id && s.VmId == vmId && s.Snapshot == snapshot).ToListAsync();
        return rows.Count == 0 ? null : rows.Single().State;
    }

    [Test]
    public async Task CreateSnapshot_WhenTheCreationTaskSucceeds_ShouldKeepThePlannedDeletion()
    {
        const int vmId = 102;
        using var response = await _Client.PostAsJsonAsync($"{Guests(vmId)}/snapshots",
            new SnapshotCreateRequest { Name = "garde-plan", AutoDelete = SnapshotAutoDelete.Day }, ApiFactory.Json);
        response.EnsureSuccessStatusCode();

        await ApiCalls.WaitUntilAsync(async () => (await _Client.GetDataAsync<IReadOnlyList<SnapshotDto>>($"{Guests(vmId)}/snapshots")).Any(s => s.Name == "garde-plan"),
            15 * ApiFactory.SlowMachineFactor, "snapshot jamais créé");

        Assert.That(await StateOfAsync(vmId, "garde-plan"), Is.EqualTo(SnapshotAutoState.Planned), "création réussie : la suppression reste prévue");
    }

    [Test]
    public async Task CreateSnapshot_WhenTheCreationTaskFails_ShouldCancelThePlannedDeletion()
    {
        const int vmId = 103;
        // Proxmox only reports the failure in the creation task, after the launch and the scheduling.
        _Factory.FakePveState.SnapshotCreateFailures.Add("echec-plan");
        using var response = await _Client.PostAsJsonAsync($"{Guests(vmId)}/snapshots",
            new SnapshotCreateRequest { Name = "echec-plan", AutoDelete = SnapshotAutoDelete.Day }, ApiFactory.Json);
        Assert.That(response.IsSuccessStatusCode, Is.True, await response.Content.ReadAsStringAsync());

        // The plan is written at launch; it is cancelled when the creation task ends in failure.
        await ApiCalls.WaitUntilAsync(async () => await StateOfAsync(vmId, "echec-plan") is SnapshotAutoState.Cancelled,
            15 * ApiFactory.SlowMachineFactor, "plan d'expiration jamais annulé");
        Assert.That((await _Client.GetDataAsync<IReadOnlyList<SnapshotDto>>($"{Guests(vmId)}/snapshots")).Select(s => s.Name), Does.Not.Contain("echec-plan"), "le snapshot n'existe pas");
    }
}
