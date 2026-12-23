using System.Net.Http.Json;
using Entities.Models;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>Maintenance area: what only shows through the real API (language of a node's settings).</summary>
[TestFixture]
public sealed class NodeSettingsLanguageIntegrationTests
{
    private ApiFactory _Factory = null!;
    private HttpClient _Admin = null!;
    private DatacenterDto _Dc = null!;
    private string _Node = "";

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory();
        await _Factory.InitializeFakePveAsync();
        _Admin = _Factory.CreateClient();
        _Dc = await ApiFactory.CreateDatacenterAsync(_Admin, DatacenterProtection.Test);
        var inventory = _Factory.Services.GetRequiredService<IInventoryService>();
        _Node = (await inventory.GetNodesAsync(await inventory.GetDatacenterAsync(_Dc.Id, CancellationToken.None), CancellationToken.None))[0].Name;
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Admin.Dispose();
        await _Factory.DisposeAsync();
    }

    // The stored reading of a node ("Set up the host") was served again in the language of the first visit.
    [Test]
    public async Task NodeSettings_WhenReadInFrenchThenInEnglish_ShouldAnswerInEachLanguage()
    {
        async Task<IReadOnlyList<string>> LabelsAsync(string language)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/datacenters/{_Dc.Id}/nodes/{_Node}/settings");
            request.Headers.AcceptLanguage.ParseAdd(language);
            var body = await (await _Admin.SendAsync(request)).Content.ReadFromJsonAsync<ApiResponse<NodeChecksDto>>(ApiFactory.Json);
            Assert.That(body!.Success, Is.True, body.Error?.Message);
            return [.. body.Data!.Checks.Select(c => c.Label)];
        }

        var french = await LabelsAsync("fr-FR");
        var english = await LabelsAsync("en-GB");

        Assert.That(english, Is.Not.Empty.And.Not.EqualTo(french));
    }
}
