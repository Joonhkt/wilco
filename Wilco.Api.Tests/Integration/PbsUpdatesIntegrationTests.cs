using System.Net.Http.Json;
using Entities.Models;
using Wilco.FakePve;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Updates of a PBS server (Reports › Updates, after the datacenters) against the fake PBS 4: pending apt packages,
///     new kernel, running version and kernel; a token without rights gives the reason instead of an empty list.
/// </summary>
[TestFixture]
public sealed class PbsUpdatesIntegrationTests
{
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUpAsync()
    {
        _Factory = new ApiFactory();
        await _Factory.InitializeFakePveAsync();
        _Client = _Factory.CreateClient();
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDownAsync()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
    }

    [Test]
    public async Task GetUpdates_WhenTokenReadsTheServer_ShouldGivePackagesKernelAndVersion()
    {
        var server = await CreatePbsAsync("PBS à jour", ApiFactory.FakePbsToken);

        var updates = await GetUpdatesAsync(server.Id);

        Assert.Multiple(() =>
        {
            Assert.That(updates.Server.Id, Is.EqualTo(server.Id));
            Assert.That(updates.Version, Is.EqualTo("4.2.1"));
            Assert.That(updates.RunningKernel, Is.EqualTo("6.14.8-2-pve"));
            Assert.That(updates.Error, Is.Null);
            Assert.That(updates.Packages.Select(p => p.Package),
                Is.EqualTo(new[] { "proxmox-backup-client", "proxmox-backup-server", "proxmox-kernel-6.14.11-2-pve-signed" }));
            Assert.That(updates.Packages[1].OldVersion, Is.EqualTo("4.2.1-1"));
            Assert.That(updates.KernelUpdatePending, Is.True);
        });
    }

    [Test]
    public async Task GetUpdates_WhenTokenHasNoRights_ShouldGiveTheReason()
    {
        var server = await CreatePbsAsync("PBS sans droits", FakePbsState.RestrictedTokenId);

        var updates = await GetUpdatesAsync(server.Id);

        Assert.Multiple(() =>
        {
            Assert.That(updates.Packages, Is.Empty);
            Assert.That(updates.Error, Does.Contain("permission check failed"));
            Assert.That(updates.RunningKernel, Is.Null, "état du serveur refusé");
            Assert.That(updates.Version, Is.EqualTo("4.2.1"));
        });
    }

    private async Task<DatacenterDto> CreatePbsAsync(string name, string tokenId)
    {
        var response = await _Client.PostAsJsonAsync("/api/pbs", ApiFactory.FakePbsServer(name) with { TokenId = tokenId });
        var body = (await response.Content.ReadFromJsonAsync<ApiResponse<DatacenterDto>>(ApiFactory.Json))!;
        Assert.That(body.Success, Is.True, body.Error?.Message);
        return body.Data!;
    }

    private async Task<PbsUpdatesDto> GetUpdatesAsync(string id)
    {
        var body = await _Client.GetFromJsonAsync<ApiResponse<PbsUpdatesDto>>($"/api/pbs/{id}/updates", ApiFactory.Json);
        Assert.That(body!.Success, Is.True, body.Error?.Message);
        return body.Data!;
    }
}
