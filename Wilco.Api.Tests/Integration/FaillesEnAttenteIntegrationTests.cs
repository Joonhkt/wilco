using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Entities.Models;
using Entities.Services;
using Wilco.Api.Data;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Services;
using Wilco.FakePve;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Vulnerabilities without a published fix end to end: fake OSV and fake Debian tracker (addresses set by the demo), Debian 12 VMs of the fake
///     Proxmox; "Up to date, awaiting a fix", minor one aside, unaffected one excluded; audited mute; fix released: "fix
///     released on", bell and notification (webhook of the rule "Fix released for a waiting vulnerability"), only once.
/// </summary>
[TestFixture]
public sealed class FaillesEnAttenteIntegrationTests
{
    private const string Cve = "CVE-2025-53859";

    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;
    private WebApplication _Services = null!;
    private FakeServicesState _State = null!;

    [SetUp]
    public async Task SetUp()
    {
        _Services = FakeServicesApp.Build(new FakeServicesOptions { SmtpPort = -1 }, configure: builder => builder.WebHost.UseTestServer());
        await _Services.StartAsync();
        _State = _Services.Services.GetRequiredService<FakeServicesState>();
        _Factory = new ApiFactory(settings: new Dictionary<string, string>
        {
            ["Wilco:SimulatedNodeShell"] = "true", ["Wilco:DemoVulnerabilities:OsvUrl"] = "http://fake-services.test/osv",
            ["Wilco:DemoVulnerabilities:DebianTrackerUrl"] = "http://fake-services.test/debian-tracker", ["Notifications:PublicUrl"] = "https://wilco.test"
        }) { FakeServices = () => _Services.GetTestServer() };
        await _Factory.InitializeFakePveAsync();
        _Client = _Factory.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        Assert.That((await _Client.PostAsync("/api/node-ssh/key", null)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        foreach (var node in new[] { "pve-node-01", "pve-node-02", "pve-node-03" })
            await _Client.PostAsync($"/api/node-ssh/test/{dc.Id}/{node}", null);
        await _Factory.Services.GetRequiredService<IGuestServicesService>().RefreshAllAsync(onlyNew: false, CancellationToken.None);
        await RefreshAsync();
    }

    [TearDown]
    public async Task TearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
        await _Services.DisposeAsync();
    }

    private Task RefreshAsync() => _Factory.Services.GetRequiredService<IVulnerabilityService>().RefreshAsync(all: true, CancellationToken.None);

    private async Task<T> GetAsync<T>(string url) => (await _Client.GetFromJsonAsync<ApiResponse<T>>(url, ApiFactory.Json))!.Data!;

    private async Task<(HttpStatusCode Status, ApiResponse<T>? Body)> SendAsync<T>(HttpMethod method, string url, object? payload = null)
    {
        using var request = new HttpRequestMessage(method, url);
        if (payload is not null)
            request.Content = JsonContent.Create(payload, payload.GetType(), options: ApiFactory.Json);
        using var response = await _Client.SendAsync(request);
        return (response.StatusCode, await response.Content.ReadFromJsonAsync<ApiResponse<T>>(ApiFactory.Json));
    }

    /// <summary>A Debian 12 VM with nginx (its package has both vulnerabilities of the fake OSV).</summary>
    private async Task<(GuestRefDto Guest, GuestSoftwareDto Read)> NginxGuestAsync()
    {
        // Searched among the VMs read, not in the banner: those of the fake Proxmox have pending packages, never "up to date".
        var report = await GetAsync<VulnerabilityReportDto>("/api/vulnerabilities");
        foreach (var guest in report.ReadGuests.Where(g => g.Node is null))
        {
            var read = await GetAsync<GuestSoftwareDto>($"/api/datacenters/{guest.DatacenterId}/guests/{guest.VmId}/software");
            if (read.Packages.Any(p => p.Name == "nginx") && read.Tally.AwaitingFix)
                return (guest, read);
        }

        Assert.Fail("aucune VM Debian 12 avec nginx sans faille corrigeable, en attente de correctif");
        return default;
    }

    [Test]
    public async Task Guest_WhenDebianVmHasNoFixYet_ShouldBeUpToDateAwaitingAFixWithTheMinorAsideAndTheUnaffectedGone()
    {
        var (guest, read) = await NginxGuestAsync();
        var nginx = read.Packages.Single(p => p.Name == "nginx");
        var report = await GetAsync<VulnerabilityReportDto>("/api/vulnerabilities");

        Assert.Multiple(() =>
        {
            Assert.That(nginx.Vulnerabilities.Select(v => (v.Id, v.State)), Is.EqualTo(new[] { (Cve, VulnerabilityState.Waiting) }));
            Assert.That(nginx.Vulnerabilities[0].Tracker, Is.EqualTo("https://security-tracker.debian.org/tracker/" + Cve));
            Assert.That(nginx.Aside.Select(v => v.Id), Is.EqualTo(new[] { "CVE-2023-44487" }), "mineure selon Debian : repliée");
            Assert.That(read.Packages.Single(p => p.Name == "openssh-server").Count, Is.Zero, "openssh : Debian dit « jamais touchée »");
            Assert.That(read.Tally.AwaitingFix, Is.True);
        });

        // Packages never read (no reading, no agent): unknown, never "up to date".
        var readStore = _Factory.Services.GetRequiredService<IGuestPackageStore>();
        Assert.That(report.Awaiting.Where(a => readStore.Pending(a.Guest.DatacenterId, a.Guest.VmId) is null), Is.Empty, "paquets en attente jamais lus : pas dans « à jour »");

        // Pending packages read without error: never in the banner of up-to-date waiting machines; empty list: it is there.
        var store = _Factory.Services.GetRequiredService<IGuestPackageStore>();
        store.RecordPending(guest.DatacenterId, new PackagePendingRead(guest.VmId, "apt", ["tzdata", "libc6"], 1, false, null, false), DateTimeOffset.UtcNow);
        var withPending = await GetAsync<VulnerabilityReportDto>("/api/vulnerabilities");
        store.RecordPending(guest.DatacenterId, new PackagePendingRead(guest.VmId, "apt", [], 0, false, null, false), DateTimeOffset.UtcNow);
        var upToDate = await GetAsync<VulnerabilityReportDto>("/api/vulnerabilities");
        Assert.Multiple(() =>
        {
            Assert.That(withPending.Awaiting.Select(a => a.Guest.VmId), Does.Not.Contain(guest.VmId), "2 paquets en attente : jamais « à jour »");
            Assert.That(upToDate.Awaiting.Single(a => a.Guest.VmId == guest.VmId).Waiting, Is.GreaterThanOrEqualTo(1));
        });
    }

    [Test]
    public async Task Mute_WhenReasonAndReviewGiven_ShouldSetTheVulnerabilityAsideAuditedThenUnmute()
    {
        var (guest, _) = await NginxGuestAsync();
        var today = DateOnly.FromDateTime(DateTime.Now);
        var refused = await SendAsync<VulnerabilityMuteDto>(HttpMethod.Post, "/api/vulnerabilities/mutes",
            new VulnerabilityMuteRequest { Kind = VulnerabilityMuteKind.Vulnerability, Value = Cve, Reason = " ", ReviewOn = today.AddDays(30) });
        var (status, body) = await SendAsync<VulnerabilityMuteDto>(HttpMethod.Post, "/api/vulnerabilities/mutes",
            new VulnerabilityMuteRequest { Kind = VulnerabilityMuteKind.Vulnerability, Value = Cve, Reason = "module mail coupé", ReviewOn = today.AddDays(30) });
        var muted = await GetAsync<GuestSoftwareDto>($"/api/datacenters/{guest.DatacenterId}/guests/{guest.VmId}/software");
        var mutes = await GetAsync<IReadOnlyList<VulnerabilityMuteDto>>("/api/vulnerabilities/mutes");
        await using var scope = _Factory.Services.CreateAsyncScope();
        var audit = (await scope.ServiceProvider.GetRequiredService<IAuditRepository>()
            .QueryAsync(new AuditQuery { EntityType = AuditEntityTypes.VulnerabilityMute, PageSize = 50 }, CancellationToken.None)).Items;

        Assert.Multiple(() =>
        {
            Assert.That(refused.Status, Is.EqualTo(HttpStatusCode.BadRequest), "raison obligatoire");
            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body?.Error?.Message);
            Assert.That(muted.Packages.Single(p => p.Name == "nginx").Count, Is.Zero);
            Assert.That(muted.Packages.Single(p => p.Name == "nginx").Aside.Single(v => v.Id == Cve).Mute?.Reason, Is.EqualTo("module mail coupé"));
            Assert.That(mutes.Single().Value, Is.EqualTo(Cve));
            Assert.That(audit.Single(a => a.Action == AuditActions.VulnerabilityMute).EntityName, Is.EqualTo(Cve), "auditée");
        });

        var (unmuted, _) = await SendAsync<VulnerabilityMuteDto>(HttpMethod.Delete, $"/api/vulnerabilities/mutes/{body!.Data!.Id}");
        var back = await GetAsync<GuestSoftwareDto>($"/api/datacenters/{guest.DatacenterId}/guests/{guest.VmId}/software");
        var (again, _) = await SendAsync<VulnerabilityMuteDto>(HttpMethod.Delete, $"/api/vulnerabilities/mutes/{body.Data.Id}");
        Assert.Multiple(() =>
        {
            Assert.That(unmuted, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(back.Packages.Single(p => p.Name == "nginx").Count, Is.EqualTo(1));
            Assert.That(again, Is.EqualTo(HttpStatusCode.NotFound));
        });
    }

    [Test]
    public async Task Refresh_WhenDebianPublishesTheFix_ShouldMarkItRingTheBellAndNotifyOnce()
    {
        var (guest, _) = await NginxGuestAsync();
        var hook = (await SendAsync<WebhookDto>(HttpMethod.Post, "/api/webhooks",
            new WebhookRequest { Name = "Failles", Format = WebhookFormat.Json, Url = "http://fake-services.test/webhook/correctif" })).Body!.Data!;
        var rule = (await GetAsync<NotificationRulesDto>("/api/notification-rules")).Rules.Single(r => r.EventId == NotificationCatalog.VulnerabilityFixAvailable)
            with { Immediate = true, Systems = [], Webhooks = [hook.Id] };
        Assert.That((await SendAsync<NotificationRulesDto>(HttpMethod.Put, "/api/notification-rules", new NotificationRulesUpdate { Rules = [rule] })).Status,
            Is.EqualTo(HttpStatusCode.OK));

        using var fake = _Services.GetTestClient();
        await fake.GetStringAsync("/debian-tracker/fix?on=1");
        await RefreshAsync();
        await RefreshAsync();
        var read = await GetAsync<GuestSoftwareDto>($"/api/datacenters/{guest.DatacenterId}/guests/{guest.VmId}/software");
        var report = await GetAsync<VulnerabilityReportDto>("/api/vulnerabilities");
        var bell = await GetAsync<BellDto>("/api/bell");
        // The send goes in the background (the reread does not wait for the webhook): waited here until it arrives.
        for (var i = 0; i < 100 && !_State.WebhookCalls.Any(c => c.Path == "correctif"); i++)
            await Task.Delay(100);
        var calls = _State.WebhookCalls.Where(c => c.Path == "correctif" && c.Event == NotificationCatalog.VulnerabilityFixAvailable).ToList();
        var vulnerability = read.Packages.Single(p => p.Name == "nginx").Vulnerabilities.Single();

        Assert.Multiple(() =>
        {
            Assert.That(vulnerability.Fixed, Is.EqualTo(FakeDebianTrackerApi.NginxFix), "corrigeable : Résoudre actif");
            Assert.That(vulnerability.FixSeenAt, Is.Not.Null, "correctif paru le");
            Assert.That(read.Tally.AwaitingFix, Is.False);
            Assert.That(report.FixesAppeared.Any(f => f.Id == Cve && f.Guest.VmId == guest.VmId), Is.True);
            Assert.That(bell.Items.Any(i => i.Family == BellFamily.Vulnerabilities && i.Key.StartsWith("vuln:fix", StringComparison.Ordinal)), Is.True);
            Assert.That(calls.Count(c => JsonDocument.Parse(c.Raw).RootElement.ToString().Contains(guest.Name, StringComparison.Ordinal)), Is.EqualTo(1),
                "un envoi par VM, une seule fois sur deux relectures");
            Assert.That(calls.Any(c => c.Raw.Contains(Cve, StringComparison.Ordinal)), Is.True);
        });
    }
}
