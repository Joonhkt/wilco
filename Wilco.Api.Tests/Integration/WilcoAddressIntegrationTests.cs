using System.Net;
using System.Net.Http.Json;
using Entities.Models;
using Entities.Settings;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Auth;
using Wilco.Api.Services;
using Wilco.FakePve;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Wilco address against the fake Proxmox (SSH key played by it, Wilco:SimulatedNodeShell): "client-ip" read on a reached node
///     whose script is up to date; script too old: nothing read, nothing modified; address forced in the Settings: it prevails.
/// </summary>
[TestFixture]
public sealed class WilcoAddressIntegrationTests
{
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;
    private DatacenterDto _Datacenter = null!;

    [TearDown]
    public async Task TearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
    }

    [Test]
    public async Task Refresh_WhenANodeIsJoinedWithACurrentScript_ShouldReadTheWilcoAddressThroughTheKey()
    {
        await SetUpAsync();
        var reader = _Factory.Services.GetRequiredService<IWilcoAddress>();

        await reader.RefreshAsync(CancellationToken.None);

        Assert.That(reader.Current, Is.EqualTo(FakePveState.WilcoAddress));
    }

    [Test]
    public async Task Refresh_WhenTheScriptIsTooOld_ShouldReadNothingAndNeverUpdateTheScript()
    {
        await SetUpAsync(o => o with { SshScriptVersion = 10 });
        var reader = _Factory.Services.GetRequiredService<IWilcoAddress>();

        await reader.RefreshAsync(CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(reader.Current, Is.Null, "rien d'affiché, pas d'erreur");
            Assert.That(_Factory.FakePveState.Shell("pve-node-01").Version, Is.EqualTo(10), "une lecture ne remplace jamais le script");
        });
    }

    [Test]
    public async Task Current_WhenAnAddressIsForced_ShouldPreferItOverTheReadOne()
    {
        await SetUpAsync();
        var reader = _Factory.Services.GetRequiredService<IWilcoAddress>();
        await reader.RefreshAsync(CancellationToken.None);

        await _Factory.Services.GetRequiredService<ISettingsService>()
            .SetAsync(ServicesSettings.LinksWilcoAddress.Key, "172.21.3.9", AppUser.System, CancellationToken.None);

        Assert.That(reader.Current, Is.EqualTo("172.21.3.9"));
    }

    [Test]
    public async Task TestKey_WhenTheNodeIsNotOneOfTheDatacenter_ShouldAnswerNotFoundAndPinNothing()
    {
        await SetUpAsync();

        var response = await _Client.PostAsync($"/api/node-ssh/test/{_Datacenter.Id}/hote-quelconque.example", null);
        var status = (await _Client.GetFromJsonAsync<ApiResponse<NodeSshStatusDto>>("/api/node-ssh", ApiFactory.Json))!.Data!;

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound), "un nom inconnu n'est jamais pris pour une adresse");
            Assert.That(status.Hosts.Select(h => h.Node), Does.Not.Contain("hote-quelconque.example"));
        });
    }

    // ------------------------------------------------------------------------------------------------

    private async Task SetUpAsync(Func<FakePveOptions, FakePveOptions>? variant = null)
    {
        _Factory = new ApiFactory(settings: new Dictionary<string, string> { ["Wilco:SimulatedNodeShell"] = "true" });
        await _Factory.InitializeFakePveAsync(variant);
        _Client = _Factory.CreateClient();
        _Datacenter = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        Assert.That((await _Client.PostAsync("/api/node-ssh/key", null)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        var join = await _Client.PostAsync($"/api/node-ssh/test/{_Datacenter.Id}/pve-node-01", null);
        Assert.That((await join.Content.ReadFromJsonAsync<ApiResponse<NodeSshTestDto>>(ApiFactory.Json))!.Data!.Success, Is.True);
    }
}
