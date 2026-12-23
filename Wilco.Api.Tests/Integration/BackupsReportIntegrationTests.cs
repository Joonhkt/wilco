using System.Net;
using System.Net.Http.Json;
using Entities.Models;
using Entities.Settings;

namespace Wilco.Api.Tests.Integration;

/// <summary>Reports › Backups and leftovers of a deleted VM, against the fake Proxmox.</summary>
[TestFixture]
public sealed class BackupsReportIntegrationTests
{
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;
    private DatacenterDto _Datacenter = null!;

    [OneTimeSetUp]
    public async Task SetUp()
    {
        _Factory = new ApiFactory();
        await _Factory.InitializeFakePveAsync();
        _Client = _Factory.CreateClient();
        _Datacenter = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
    }

    [OneTimeTearDown]
    public async Task TearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
    }

    [Test]
    public async Task GetBackupsReport_WhenRefreshed_ShouldCountGuestsWithoutTemplatesAndListLateOnes()
    {
        var response = await _Client.PostAsync("/api/reports/backups/refresh", null);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<BackupsReportDto>>(ApiFactory.Json);

        Assert.That(body?.Success, Is.True, body?.Error?.Message);
        var report = body!.Data!;
        Assert.Multiple(() =>
        {
            Assert.That(report.ReadAt, Is.Not.Null, "lu en fond (ici à la demande)");
            Assert.That(report.Guests, Is.GreaterThan(0));
            Assert.That(report.Protected + report.Late + report.Uncovered, Is.EqualTo(report.Guests), "chaque VM dans une seule part du donut");
            Assert.That(report.LateGuests.Select(l => l.VmId), Does.Contain(200), "conteneur jamais sauvegardé");
            Assert.That(report.LateGuests.Select(l => l.VmId).Where(id => id >= 9000), Is.Empty, "modèles exclus");
            Assert.That(report.Days, Has.Count.EqualTo(7));
            Assert.That(report.NoBackupHours, Is.EqualTo(24));
        });
    }

    [Test]
    public async Task GetBackupsReport_WhenAPrefixIsLeftOut_ShouldNoLongerListItsVms()
    {
        // Gateway VM (199): running, in no scheduled backup. A VM excluded but taken by a backup stays covered.
        await using var factory = new ApiFactory();
        await factory.InitializeFakePveAsync(o => o with { GatewayVm = true });
        using var client = factory.CreateClient();
        var datacenter = await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Test);

        var before = await RefreshAsync(client);
        var gateway = before.LateGuests.Single(l => l.VmId == 199);
        var prefix = gateway.Name[..Math.Min(4, gateway.Name.Length)];
        var put = await client.PutAsJsonAsync("/api/settings/" + CouvertureSauvegardeSettings.SkippedPrefixes.Key, new SettingUpdateRequest { Value = prefix + ", tmp-" });
        Assert.That(put.IsSuccessStatusCode, Is.True, await put.Content.ReadAsStringAsync());

        var after = await RefreshAsync(client);
        var jobs = await client.GetFromJsonAsync<ApiResponse<BackupJobsDto>>($"/api/datacenters/{datacenter.Id}/cluster-config/backup-jobs", ApiFactory.Json);
        var statuses = await client.GetFromJsonAsync<ApiResponse<DatacenterBackupsDto>>($"/api/datacenters/{datacenter.Id}/backups", ApiFactory.Json);
        Assert.Multiple(() =>
        {
            Assert.That(before.Uncovered, Is.GreaterThan(0), "base neutre : aucune VM écartée d'office");
            Assert.That(after.LateGuests.Select(l => l.VmId), Does.Not.Contain(199), "VM au préfixe écarté");
            Assert.That((after.Guests, after.Uncovered), Is.EqualTo((before.Guests - 1, before.Uncovered - 1)), "plus comptée dans la couverture");
            Assert.That(jobs?.Data?.SkippedPrefixes, Is.EqualTo(new[] { prefix, "tmp-" }), "fiche VM et fiche datacenter : avec les sauvegardes programmées");
            Assert.That(statuses?.Data?.SkippedPrefixes, Is.EqualTo(new[] { prefix, "tmp-" }), "en-tête de la fiche datacenter et inventaire");
        });
    }

    private static async Task<BackupsReportDto> RefreshAsync(HttpClient client)
    {
        var response = await client.PostAsync("/api/reports/backups/refresh", null);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<BackupsReportDto>>(ApiFactory.Json);
        Assert.That(body?.Success, Is.True, body?.Error?.Message);
        return body!.Data!;
    }

    [Test]
    public async Task GetRemains_WhenVmStillExists_ShouldAnswerConflict()
    {
        var response = await _Client.GetAsync($"/api/datacenters/{_Datacenter.Id}/remains/100");

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
    }

    [Test]
    public async Task GetRemains_WhenVmNeverExisted_ShouldFindNothingToClean()
    {
        var body = await _Client.GetFromJsonAsync<ApiResponse<GuestRemainsDto>>($"/api/datacenters/{_Datacenter.Id}/remains/4242", ApiFactory.Json);

        Assert.That(body?.Success, Is.True, body?.Error?.Message);
        Assert.Multiple(() =>
        {
            Assert.That(body!.Data!.Backups, Is.Empty);
            Assert.That(body.Data.Jobs, Is.Empty);
            Assert.That(body.Data.HaSid, Is.Null);
            Assert.That(body.Data.Client, Is.Null);
        });
    }

    [Test]
    public async Task RemoveLeftoverHa_WhenNoResourceRemains_ShouldAnswerConflict()
    {
        var response = await _Client.DeleteAsync($"/api/datacenters/{_Datacenter.Id}/remains/4242/ha");

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
    }
}
