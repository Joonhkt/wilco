using System.Net;
using System.Net.Http.Json;
using Entities.Models;

namespace Wilco.Api.Tests.Integration;

/// <summary>Startup order of a VM ("Autostart" card), against the fake Proxmox: read, written, removed, refused out of bounds.</summary>
[TestFixture]
public sealed class GuestStartupIntegrationTests
{
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;
    private DatacenterDto _Datacenter = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory();
        await _Factory.InitializeFakePveAsync();
        _Client = _Factory.CreateClient();
        _Datacenter = await ApiFactory.CreateDatacenterAsync(_Client);
        await _Client.ArmAsync(_Datacenter.Id);
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
    }

    [Test]
    public async Task SetStartup_WhenWrittenThenEmptied_ShouldShowOnTheSheetThenGoBackToProxmoxDefaults()
    {
        var path = $"/api/datacenters/{_Datacenter.Id}/guests/108/startup";
        var node = (await GetGuestAsync(108)).Summary.Node;

        var written = await _Client.PutAsJsonAsync(path, new GuestStartupRequest { Order = 3, Up = 30, Down = 300 });
        var writtenBody = await written.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json);
        var sheet = await GetGuestAsync(108);
        var raw = _Factory.FakePveState.Guest(node, "qemu", 108).Config.GetValueOrDefault("startup");
        var read = (await _Client.GetFromJsonAsync<ApiResponse<GuestStartupDto>>(path, ApiFactory.Json))!.Data!;
        var emptied = await _Client.PutAsJsonAsync(path, new GuestStartupRequest());
        var after = await GetGuestAsync(108);

        Assert.Multiple(() =>
        {
            Assert.That(writtenBody!.Success, Is.True, writtenBody.Error?.Message);
            Assert.That(writtenBody.Data!.OperationNumber, Is.Not.Null.And.Not.Empty);
            Assert.That(raw, Is.EqualTo("order=3,up=30,down=300"));
            Assert.That(sheet.Startup, Is.EqualTo(new GuestStartup(3, 30, 300)));
            Assert.That(read.Node, Is.EqualTo(node));
            Assert.That(read.Sequence.Single(i => i.VmId == 108).Order, Is.EqualTo(3));
            Assert.That(read.Sequence.Select(i => i.VmId), Does.Not.Contain(0));
            Assert.That(emptied.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(after.Startup, Is.EqualTo(GuestStartup.None));
        });
    }

    [Test]
    public async Task SetStartup_WhenThePauseIsOutOfRange_ShouldBeRefusedByTheApi()
    {
        var response = await _Client.PutAsJsonAsync($"/api/datacenters/{_Datacenter.Id}/guests/108/startup", new GuestStartupRequest { Order = 1, Up = 4000 });

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
    }

    private async Task<GuestDetailDto> GetGuestAsync(int vmId)
    {
        var body = await _Client.GetFromJsonAsync<ApiResponse<GuestDetailDto>>($"/api/datacenters/{_Datacenter.Id}/guests/{vmId}", ApiFactory.Json);
        return body!.Data!;
    }
}
