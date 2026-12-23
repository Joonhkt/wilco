using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Entities.Constants;
using Entities.Models;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     /metrics page outside Dev mode (where the token is ignored): without a key or with a wrong key, 401; with the scrape key, 200; never a secret
///     in the text.
/// </summary>
[TestFixture]
public sealed class MetricsKeyIntegrationTests
{
    private static readonly byte[] _Key = RandomNumberGenerator.GetBytes(48);

    [Test]
    public async Task Metrics_WhenKeyMissingWrongOrRight_ShouldAnswer401401Then200WithoutAnySecret()
    {
        // Scrape key created from the Settings page (Dev mode: an administrator); it is only shown here. Then the same database, outside Dev mode.
        await using var dev = new ApiFactory();
        using var devClient = dev.CreateClient();
        await RightsSeed.GrantAsync(dev.Services, PrincipalType.User, "dev-tester@example.com", Profiles.AdminInfra);
        using var created = await devClient.PostAsync("/api/prometheus/collect", null);
        var collect = (await created.Content.ReadFromJsonAsync<ApiResponse<PrometheusCollectCreatedDto>>(ApiFactory.Json))!.Data!;
        await using var factory = new ApiFactory(settings: new Dictionary<string, string>
        {
            ["ConnectionStrings:Wilco"] = dev.ConnectionString, ["Authentication:Mode"] = "Local", ["Authentication:LocalSigningKey"] = Convert.ToBase64String(_Key)
        });

        using var anonymous = factory.CreateClient();
        using var wrong = factory.CreateClient();
        wrong.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "wlc_" + new string('x', 40));
        using var right = factory.CreateClient();
        right.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", collect.Token);
        using var noKey = await anonymous.GetAsync("/metrics");
        using var wrongKey = await wrong.GetAsync("/metrics");
        using var rightKey = await right.GetAsync("/metrics");
        var text = await rightKey.Content.ReadAsStringAsync();

        Assert.Multiple(() =>
        {
            Assert.That(noKey.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That(wrongKey.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That(created.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(rightKey.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(text, Does.Contain("# HELP"));
            Assert.That(text, Does.Not.Contain(collect.Token).And.Not.Contain(Convert.ToBase64String(_Key)));
            Assert.That(text, Does.Not.Match("(?i)secret|password|passwd|ticket|token"));
        });
    }
}
