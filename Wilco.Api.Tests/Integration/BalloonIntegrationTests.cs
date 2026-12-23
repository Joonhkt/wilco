using System.Net;
using System.Net.Http.Json;
using Entities.Models;

namespace Wilco.Api.Tests.Integration;

/// <summary>Dynamic RAM (balloon) against the fake cluster: state, minimum setting, refusal, balloon forced by the monitor.</summary>
[TestFixture]
public sealed class BalloonIntegrationTests
{
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;
    private DatacenterDto _Datacenter = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory();
        await _Factory.InitializeFakeMetzAsync();
        _Client = _Factory.CreateClient();
        _Datacenter = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
    }

    private string Url(int vmId, string tail = "balloon") => $"/api/datacenters/{_Datacenter.Id}/guests/{vmId}/{tail}";

    private async Task<GuestBalloonDto> ReadAsync(int vmId) => (await _Client.GetFromJsonAsync<ApiResponse<GuestBalloonDto>>(Url(vmId), ApiFactory.Json))!.Data!;

    [Test]
    public async Task Balloon_WhenNoMarginIsSet_ShouldProposeAMinimumThenSetItAndForceIt()
    {
        var before = await ReadAsync(5001);
        var target = Math.Max(BalloonRulesFloor, before.ProposedMb);
        var set = await _Client.PutAsJsonAsync(Url(5001), new GuestBalloonRequest(target), ApiFactory.Json);
        var after = await ReadAsync(5001);
        var forced = await _Client.PostAsJsonAsync(Url(5001, "balloon/now"), new GuestBalloonNowRequest(target), ApiFactory.Json);
        var forcedState = await ReadAsync(5001);

        Assert.Multiple(() =>
        {
            Assert.That(before.State, Is.EqualTo(BalloonState.NoMargin), "sans « balloon » : aucune marge");
            Assert.That(before.ProposedMb, Is.InRange(before.MemoryMb / 4, before.MemoryMb));
            Assert.That(set.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(after.MinimumMb, Is.EqualTo(target));
            Assert.That(after.State, Is.EqualTo(BalloonState.Active), "pilote présent (VM Linux) : actif");
            Assert.That(forced.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(forcedState.ActualMb, Is.EqualTo(target), "RAM donnée à l'invité relue après la commande du moniteur");
        });
    }

    [Test]
    public async Task Balloon_WhenTheGuestIsWindowsWithoutDriver_ShouldReportNoDriverAndRefuseToForce()
    {
        var set = await _Client.PutAsJsonAsync(Url(5000), new GuestBalloonRequest(4096), ApiFactory.Json);
        var state = await ReadAsync(5000);
        var forced = await _Client.PostAsJsonAsync(Url(5000, "balloon/now"), new GuestBalloonNowRequest(4096), ApiFactory.Json);
        Assert.Multiple(() =>
        {
            Assert.That(set.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(state.State, Is.EqualTo(BalloonState.NoDriver), "marge réglée mais aucune statistique remontée");
            Assert.That(forced.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        });
    }

    private const long BalloonRulesFloor = global::Entities.Services.BalloonRules.MinimumFloorMb;
}
