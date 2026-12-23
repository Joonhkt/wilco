using System.Net.Http.Json;
using Entities.Models;
using Entities.Settings;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Wilco.FakePve;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Clients settings left empty (Semaphore templates, Terrakube organization, rules environment): each launcher says which setting
///     to fill in, by its label, instead of looking for a template without a name.
/// </summary>
[TestFixture]
public sealed class ClientSettingsEmptyIntegrationTests
{
    private const string ServicesUrl = "http://fake-services.test";
    private const string Token = "jeton-terrakube-de-test";
    private const string SemaphoreToken = "jeton-semaphore-de-test";
    private WebApplication _Services = null!;
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Services = FakeServicesApp.Build(new FakeServicesOptions
        {
            SmtpPort = -1, TerrakubeToken = Token, SemaphoreToken = SemaphoreToken, SemaphoreStep = TimeSpan.FromMilliseconds(20)
        }, configure: builder => builder.WebHost.UseTestServer());
        await _Services.StartAsync();
        _Factory = new ApiFactory
        {
            FakeServices = () => _Services.GetTestServer(),
            SavedSettings = new Dictionary<string, string>
            {
                [ClientsSettings.NetworkSemaphoreTemplate.Key] = "", [ClientsSettings.NetworkTerrakubeOrganization.Key] = "",
                [ClientsSettings.DeployEnvironment.Key] = ""
            }
        };
        await _Factory.InitializeFakeMetzAsync(o => o with { ClientVlans = true });
        _Client = _Factory.CreateClient();
        await _Client.PostDataAsync<DatacenterDto>("/api/datacenters", ApiFactory.FakeDatacenter("Metz"));
        foreach (var (type, request) in new[]
                 {
                     (IntegrationType.Terrakube, new IntegrationUpsertRequest { Enabled = true, Url = ServicesUrl + "/terrakube", Secret = Token }),
                     (IntegrationType.Semaphore, new IntegrationUpsertRequest
                     {
                         Enabled = true, Url = ServicesUrl + "/semaphore", Secret = SemaphoreToken, Options = new IntegrationOptions { ProjectId = 1 }
                     })
                 })
        {
            var saved = await _Client.PutAsJsonAsync($"/api/integrations/{type}", request, ApiFactory.Json);
            Assert.That(saved.IsSuccessStatusCode, Is.True, await saved.Content.ReadAsStringAsync());
        }
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
        await _Services.DisposeAsync();
    }

    [Test]
    public async Task NetworkSetup_WhenTheLauncherSettingsAreEmpty_ShouldNameTheSettingByItsLabel()
    {
        var setup = await _Client.GetDataAsync<ClientNetworkDeploySetupDto>("/api/clients-network/setup");
        var semaphore = setup.Launchers.Single(l => l.Launcher == OpenTofuLauncher.Semaphore);
        var terrakube = setup.Launchers.Single(l => l.Launcher == OpenTofuLauncher.Terrakube);

        Assert.Multiple(() =>
        {
            Assert.That(semaphore.Ready, Is.False);
            Assert.That(semaphore.Problem, Does.Contain(ClientsSettings.NetworkSemaphoreTemplate.Label).And.Not.Contain("«  »"));
            Assert.That(terrakube.Ready, Is.False);
            Assert.That(terrakube.Problem, Does.Contain(ClientsSettings.NetworkTerrakubeOrganization.Label).And.Not.Contain("«  »"));
        });
    }

    [Test]
    public async Task DeploySetup_WhenTheRulesEnvironmentSettingIsEmpty_ShouldNameTheSettingByItsLabel()
    {
        var setup = await _Client.GetDataAsync<ClientDeploySetupDto>("/api/clients-deploy/setup");

        Assert.That(setup.Error, Does.Contain(ClientsSettings.DeployEnvironment.Label).And.Not.Contain("«  »"));
    }
}
