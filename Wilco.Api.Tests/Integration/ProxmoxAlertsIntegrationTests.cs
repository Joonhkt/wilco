using System.Net;
using System.Net.Http.Json;
using Entities.Models;
using Wilco.FakePve;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     "Proxmox alerts" against the fake Proxmox: enabling creates wilco's sendmail target and rule (nothing else), sends the
///     test mail and audits it; a refused test keeps the target and says so; disabling removes them; the Proxmox targets do not move.
/// </summary>
[TestFixture]
public sealed class ProxmoxAlertsIntegrationTests
{
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory();
        await _Factory.InitializeFakePveAsync();
        _Client = _Factory.CreateClient();
    }

    [SetUp]
    public async Task SetUp()
    {
        await _Factory.ResetAsync();
        _Factory.FakePveState.ResetNotifications();
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
    }

    [Test]
    public async Task EnableThenDisable_WhenTheAddressIsValid_ShouldSetOnlyWilcosTargetAndMatcherThenRemoveThem()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        var url = $"/api/datacenters/{dc.Id}/proxmox-alerts";

        var before = await ReadAsync(await _Client.GetAsync(url));
        var on = await ReadAsync(await _Client.PutAsJsonAsync(url, new ProxmoxAlertsRequest { Address = "it@example.org" }, ApiFactory.Json));
        var tests = _Factory.FakePveState.NotificationTests("wilco");
        var targets = _Factory.FakePveState.NotificationList(matchers: false).Select(t => (string?)t["name"]).ToList();
        var off = await ReadAsync(await _Client.DeleteAsync(url));
        var after = _Factory.FakePveState.NotificationList(matchers: false).Select(t => (string?)t["name"]).ToList();
        var audit = await _Client.GetFromJsonAsync<ApiResponse<AuditPage>>($"/api/audit?action={AuditActions.ProxmoxAlertsOn}&datacenterId={dc.Id}", ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(before is { Enabled: false, Error: null }, Is.True);
            Assert.That(on is { Enabled: true, MailTo: "it@example.org", TestError: null }, Is.True);
            Assert.That(tests, Is.EqualTo(1), "mail d'essai envoyé");
            Assert.That(targets, Is.EquivalentTo(new[] { "mail-to-root", "wilco" }));
            Assert.That(off.Enabled, Is.False);
            Assert.That(after, Is.EquivalentTo(new[] { "mail-to-root" }), "la cible de Proxmox reste");
            Assert.That(audit!.Data!.Items.Single() is { Success: true, Details: { } details } && details.Contains("it@example.org", StringComparison.Ordinal), Is.True);
        });
    }

    [Test]
    public async Task Enable_WhenTheRelayRefusesTheTest_ShouldKeepTheTargetAndSayWhy()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        var on = await ReadAsync(await _Client.PutAsJsonAsync($"/api/datacenters/{dc.Id}/proxmox-alerts",
            new ProxmoxAlertsRequest { Address = $"it{FakePveState.RefusedMailDomain}" }, ApiFactory.Json));

        Assert.That(on is { Enabled: true, TestError: { } error } && error.Contains("relay", StringComparison.Ordinal), Is.True);
    }

    [Test]
    public async Task Enable_WhenTheAddressIsInvalid_ShouldRefuseWithoutWriting()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        var refused = await _Client.PutAsJsonAsync($"/api/datacenters/{dc.Id}/proxmox-alerts", new ProxmoxAlertsRequest { Address = "root" }, ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(_Factory.FakePveState.NotificationList(matchers: false).Select(t => (string?)t["name"]), Is.EquivalentTo(new[] { "mail-to-root" }));
        });
    }

    private static async Task<ProxmoxAlertsDto> ReadAsync(HttpResponseMessage response)
    {
        var content = await response.Content.ReadFromJsonAsync<ApiResponse<ProxmoxAlertsDto>>(ApiFactory.Json);
        Assert.That(content?.Success, Is.True, content?.Error?.Message);
        return content!.Data!;
    }
}
