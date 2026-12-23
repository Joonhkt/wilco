using System.Net;
using System.Net.Http.Json;
using Entities.Models;

namespace Wilco.Api.Tests.Integration;

/// <summary>Backup column of a datacenter page: last backup and last vzdump failure of each VM, against the fake Proxmox.</summary>
[TestFixture]
public sealed class DatacenterBackupsIntegrationTests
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
    public async Task GetBackups_WhenStoragesAreReadable_ShouldGiveLastBackupAndLastFailureOfEachVm()
    {
        var body = await _Client.GetFromJsonAsync<ApiResponse<DatacenterBackupsDto>>($"/api/datacenters/{_Datacenter.Id}/backups", ApiFactory.Json);

        Assert.That(body?.Success, Is.True, body?.Error?.Message);
        var backups = body!.Data!;
        var byVm = backups.Guests.ToDictionary(g => g.VmId);
        Assert.Multiple(() =>
        {
            Assert.That(backups.Error, Is.Null);
            Assert.That(byVm.Keys, Does.Contain(100).And.Contain(106).And.Contain(200), "VM et conteneurs");
            Assert.That(byVm.Keys.Where(id => id >= 9000), Is.Empty, "templates exclus");
            Assert.That(byVm[100].Storage, Is.EqualTo("pbs"), "sauvegarde nocturne du faux PBS");
            Assert.That(byVm[100].LastBackup, Is.GreaterThan(DateTimeOffset.UtcNow.AddDays(-2)));
            Assert.That(byVm[106].LastFailure, Is.Not.Null, "vzdump de la nuit en échec");
            Assert.That(byVm[106].FailureMessage, Is.Not.Empty);
            Assert.That(byVm[200].LastBackup, Is.Null, "conteneur jamais sauvegardé");
        });
    }

    [Test]
    public async Task GetBackups_WhenDatacenterIsUnknown_ShouldAnswerNotFound()
    {
        var response = await _Client.GetAsync("/api/datacenters/inconnu/backups");

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
    }
}
