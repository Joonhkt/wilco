using System.Net;
using System.Net.Http.Json;
using Entities.Models;
using Entities.Resources;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Data;
using Wilco.Api.Services;
using Wilco.FakePve;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Versions and vulnerabilities end to end: software read by "listen" on the fake Proxmox, vulnerabilities from the fake OSV and end-of-life
///     dates from the fake endoflife.date (addresses set by the demo), report, VM page, ports, package search; database down: last
///     reading kept, dated; without fake services, no database is ever contacted.
/// </summary>
[TestFixture]
public sealed class VulnerabilitiesIntegrationTests
{
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;
    private WebApplication? _Services;

    [TearDown]
    public async Task TearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
        if (_Services is not null)
            await _Services.DisposeAsync();
    }

    private async Task<DatacenterDto> ReadAllAsync()
    {
        await _Factory.InitializeFakePveAsync();
        _Client = _Factory.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        Assert.That((await _Client.PostAsync("/api/node-ssh/key", null)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        foreach (var node in new[] { "pve-node-01", "pve-node-02", "pve-node-03" })
            await _Client.PostAsync($"/api/node-ssh/test/{dc.Id}/{node}", null);
        await _Factory.Services.GetRequiredService<IGuestServicesService>().RefreshAllAsync(onlyNew: false, CancellationToken.None);
        await _Factory.Services.GetRequiredService<IVulnerabilityService>().RefreshAsync(all: true, CancellationToken.None);
        return dc;
    }

    private async Task<T> GetAsync<T>(string url) => (await _Client.GetFromJsonAsync<ApiResponse<T>>(url, ApiFactory.Json))!.Data!;

    [Test]
    public async Task Report_WhenFakeBases_ShouldListSoftwareAtRiskGuestsPortsAndPackages()
    {
        _Factory = new ApiFactory(settings: new Dictionary<string, string>
        {
            ["Wilco:SimulatedNodeShell"] = "true", ["Wilco:DemoVulnerabilities:OsvUrl"] = "http://fake-services.test/osv",
            ["Wilco:DemoVulnerabilities:EndOfLifeUrl"] = "http://fake-services.test/endoflife"
        }) { FakeServices = () => _Services!.GetTestServer() };
        _Services = FakeServicesApp.Build(new FakeServicesOptions { SmtpPort = -1 }, configure: builder => builder.WebHost.UseTestServer());
        await _Services.StartAsync();
        var dc = await ReadAllAsync();

        var report = await GetAsync<VulnerabilityReportDto>("/api/vulnerabilities");
        var php = report.Software.FirstOrDefault(s => s.Key == "php");
        var guest = php?.Guests[0];

        Assert.Multiple(() =>
        {
            Assert.That(report.Read, Is.GreaterThan(0));
            Assert.That(report.Osv.LastSuccess, Is.Not.Null, "faux OSV joint (adresse posée par la démo)");
            Assert.That(report.EndOfLife.LastSuccess, Is.Not.Null);
            Assert.That(php, Is.Not.Null, "PHP 7.4 d'Ubuntu 20.04 sur une VM simulée");
            Assert.That((php?.Risk, php?.Support.State), Is.EqualTo(((SoftwareRisk?)SoftwareRisk.Critical, (SupportState?)SupportState.EndOfLife)));
            Assert.That(report.Software.Where(s => s.Category == SoftwareCategory.Package).Select(s => s.Name), Does.Contain("sudo"), "paquet haut");
            Assert.That(report.Software.Select(s => s.Name), Does.Not.Contain("curl"), "paquet à faille basse : dans Installé seulement");
            Assert.That(report.Guests.Select(g => g.Guest.Name), Does.Contain(guest?.Name));
        });

        var software = await GetAsync<GuestSoftwareDto>($"/api/datacenters/{dc.Id}/guests/{guest!.VmId}/software");
        var ports = await GetAsync<IReadOnlyList<GuestPortsSoftwareDto>>("/api/vulnerabilities/ports");
        var installed = await GetAsync<InstalledSearchDto>("/api/installed?q=openssl");
        Assert.Multiple(() =>
        {
            Assert.That(software.Software.Select(s => s.Key), Does.Contain("php").And.Contain("ubuntu"));
            Assert.That(software.Packages[0].Count, Is.GreaterThan(0), "paquets avec faille en tête");
            Assert.That((software.Manager, software.VulnerabilitiesAt), Is.EqualTo(("dpkg", report.Osv.LastSuccess)));
            Assert.That(ports.Single(p => p.VmId == guest.VmId).Ports.Any(p => p.Engine == "nginx 1.18.0 · PHP 7.4.3"), Is.True);
            Assert.That(installed.Versions.Select(v => v.Version), Does.Contain("1.1.1f-1ubuntu2.20"));
            Assert.That(installed.ToUpdate, Is.GreaterThan(0));
        });

        // Snapshot: packages updated (VM read again), Installed shows the new version right away, without waiting for the background read.
        var softwareStore = _Factory.Services.GetRequiredService<IGuestSoftwareStore>();
        var host = installed.Versions.First(v => v.Version == "1.1.1f-1ubuntu2.20").Guests[0];
        var record = softwareStore.Get(host.DatacenterId, host.VmId)!;
        softwareStore.Record(record with
        {
            Read = record.Read! with { Packages = [.. record.Read.Packages.Select(p => p.Name == "openssl" ? p with { Version = "1.1.1f-1ubuntu2.99" } : p)] }
        });
        var afterUpdate = await GetAsync<InstalledSearchDto>("/api/installed?q=openssl");
        Assert.That(afterUpdate.Versions.Single(v => v.Version == "1.1.1f-1ubuntu2.99").Guests.Select(g => g.VmId), Does.Contain(host.VmId));

        // Detail on click: all the vulnerabilities, the fixing version and the command, the links; unchecked packages and why.
        await using var db = await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync();
        var row = await db.OsvVulnerabilities.SingleAsync(r => r.Id == "UBUNTU-CVE-2024-2756");
        Assert.Multiple(() =>
        {
            Assert.That(php!.Vulnerabilities, Has.Count.EqualTo(6));
            Assert.That((php.Fix?.Version, php.Fix?.Fixed, php.Target), Is.EqualTo(("7.4.3-4ubuntu2.26", (int?)4, "PHP 8.3")));
            Assert.That(php.Fix?.Command, Does.StartWith("apt install --only-upgrade php7.4-"));
            Assert.That(php.Vulnerabilities[0].Links.Select(l => l.Label), Is.EqualTo(new[] { "OSV", "NVD", "Ubuntu" }));
            Assert.That(row.Fixed, Is.EqualTo("Ubuntu:20.04:LTS\tphp7.4\t7.4.3-4ubuntu2.26"), "versions corrigées gardées en base");
            Assert.That(row.Details, Does.StartWith("Due to an incomplete fix"));
            Assert.That(report.Unchecked.Select(u => u.Reason), Does.Contain(Messages.Software_PackagesSelinux), "AlmaLinux confinée par SELinux (faux Proxmox)");
            Assert.That(report.Unread.Select(u => u.Reason), Does.Contain(Messages.Software_PackagesSelinux), "paquets illisibles : non lue, avec sa raison");
            Assert.That(report.ReadGuests.Select(g => g.VmId).Intersect(report.Unchecked.Select(u => u.Guest.VmId)), Is.Empty, "« lue » = paquets lus");
        });
    }

    [Test]
    public async Task Scan_WhenStarted_ShouldReadEveryVisibleGuestOneStepPerDatacenterThenAskTheBases()
    {
        _Factory = new ApiFactory(settings: new Dictionary<string, string>
        {
            ["Wilco:SimulatedNodeShell"] = "true", ["Wilco:DemoVulnerabilities:OsvUrl"] = "http://fake-services.test/osv",
            ["Wilco:DemoVulnerabilities:EndOfLifeUrl"] = "http://fake-services.test/endoflife"
        }) { FakeServices = () => _Services!.GetTestServer() };
        _Services = FakeServicesApp.Build(new FakeServicesOptions { SmtpPort = -1 }, configure: builder => builder.WebHost.UseTestServer());
        await _Services.StartAsync();
        await _Factory.InitializeFakePveAsync();
        _Client = _Factory.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        Assert.That((await _Client.PostAsync("/api/node-ssh/key", null)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        foreach (var node in new[] { "pve-node-01", "pve-node-02", "pve-node-03" })
            await _Client.PostAsync($"/api/node-ssh/test/{dc.Id}/{node}", null);
        var before = await GetAsync<VulnerabilityReportDto>("/api/vulnerabilities");

        var response = await _Client.PostAsync("/api/vulnerabilities/scan", null);
        var started = (await response.Content.ReadFromJsonAsync<ApiResponse<VulnerabilityScanStartDto>>(ApiFactory.Json))!.Data!;
        var report = await GetAsync<VulnerabilityReportDto>("/api/vulnerabilities");
        for (var i = 0; i < 600 && report.ScanBlocked is not null; i++)
        {
            await Task.Delay(100);
            report = await GetAsync<VulnerabilityReportDto>("/api/vulnerabilities");
        }

        var jobs = _Factory.Services.GetRequiredService<IJobRunner>();
        // Default view of Tasks (without "Report reads"): the scan started by the person is there, like their other jobs.
        var page = await jobs.SearchAsync(new JobQuery(), CancellationToken.None);
        var job = await jobs.GetAsync(page.Items.First(j => j.Title == Messages.Vuln_Scan_Title).Id, CancellationToken.None);
        Assert.Multiple(() =>
        {
            Assert.That((response.StatusCode, before.Read, before.ScanBlocked), Is.EqualTo((HttpStatusCode.OK, 0, (string?)null)), "rien de lu avant le scan");
            Assert.That((started.Count, started.JobId), Is.EqualTo((started.Count, job?.Id)), "n° du job rendu au lancement");
            Assert.That(started.Count, Is.GreaterThan(0));
            Assert.That(report.ScanBlocked, Is.Null, "scan fini : le bouton se libère");
            Assert.That(report.Read, Is.GreaterThan(0), "logiciels relus");
            Assert.That(report.Osv.LastSuccess, Is.Not.Null, "bases interrogées ensuite");
            Assert.That(job?.Steps.Select(s => s.Label), Is.EqualTo(new[]
            {
                string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Vuln_Scan_Step, dc.Name, started.Count),
                // Host vulnerabilities: the three fake nodes online, separate from the announced number of VMs and LXCs.
                string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Vuln_Scan_NodesStep, dc.Name, 3), Messages.ReportRead_VulnerabilitiesStep
            }), "une étape par datacenter, puis les bases");
            Assert.That((job?.State, job?.Tool), Is.EqualTo((JobState.Ok, ToolIds.VulnerabilityScan)));
        });
    }

    [Test]
    public async Task Refresh_WhenOsvFails_ShouldKeepTheLastReadDatedWithTheReason()
    {
        _Factory = new ApiFactory(settings: new Dictionary<string, string>
        {
            ["Wilco:SimulatedNodeShell"] = "true", ["Wilco:DemoVulnerabilities:OsvUrl"] = "http://fake-services.test/osv",
            ["Wilco:DemoVulnerabilities:EndOfLifeUrl"] = "http://fake-services.test/endoflife"
        }) { FakeServices = () => _Services!.GetTestServer() };
        _Services = FakeServicesApp.Build(new FakeServicesOptions { SmtpPort = -1 }, configure: builder => builder.WebHost.UseTestServer());
        await _Services.StartAsync();
        await ReadAllAsync();
        var before = await GetAsync<VulnerabilityReportDto>("/api/vulnerabilities");
        using var fake = _Services.GetTestClient();
        await fake.GetAsync("/osv/fail?on=1");

        var response = await _Client.PostAsync("/api/vulnerabilities/refresh", null);
        var after = (await response.Content.ReadFromJsonAsync<ApiResponse<VulnerabilityReportDto>>(ApiFactory.Json))!.Data!;

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(after.Osv.LastSuccess, Is.EqualTo(before.Osv.LastSuccess), "dernière lecture gardée");
            Assert.That(after.Osv.Error, Is.EqualTo(string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Vulnerabilities_Http, 503)));
            Assert.That(after.Osv.FailedAt, Is.Not.Null);
            Assert.That(after.Software.Select(s => s.Key), Is.EqualTo(before.Software.Select(s => s.Key)), "failles connues à cette date");
        });
    }

    [Test]
    public async Task Report_WhenBasesNeverReached_ShouldKeepVersionsAndSayWhy()
    {
        _Factory = new ApiFactory(settings: new Dictionary<string, string> { ["Wilco:SimulatedNodeShell"] = "true" });
        var dc = await ReadAllAsync();

        var report = await GetAsync<VulnerabilityReportDto>("/api/vulnerabilities");
        var guest = (await GetAsync<DatacenterServicesDto>($"/api/datacenters/{dc.Id}/services")).Guests.First(g => g.Error is null);
        var software = await GetAsync<GuestSoftwareDto>($"/api/datacenters/{dc.Id}/guests/{guest.VmId}/software");

        Assert.Multiple(() =>
        {
            Assert.That((report.Osv.LastSuccess, report.Osv.Error), Is.EqualTo(((DateTimeOffset?)null, Messages.Vulnerabilities_Unreachable)), "jamais la vraie base en test");
            Assert.That(report.Software.All(s => s.Count == 0), Is.True, "failles inconnues");
            Assert.That(software.Software, Is.Not.Empty, "versions lues quand même");
            Assert.That(software.VulnerabilitiesAt, Is.Null);
        });
    }

    [Test]
    public async Task Mine_WhenTheAuditLogNamesTheCreator_ShouldListOnlyMyVisibleGuestsAndForgetDeletedOnes()
    {
        _Factory = new ApiFactory(settings: new Dictionary<string, string> { ["Wilco:SimulatedNodeShell"] = "true" });
        var dc = await ReadAllAsync();
        var running = (await GetAsync<DatacenterServicesDto>($"/api/datacenters/{dc.Id}/services")).Guests.Where(g => g.Error is null).Select(g => g.VmId).Take(3).ToList();
        Assert.That(running, Has.Count.EqualTo(3), "trois VM lues sur le faux Proxmox");
        var nothing = await GetAsync<MyGuestsDto>("/api/vulnerabilities/mine");
        var audit = _Factory.Services.GetRequiredService<IAuditRepository>();
        const string me = "dev-tester@example.com";
        // 0: created by me (New VM); 1: cloned by me (the source carries the entry, the copy is in the detail); 2: created by another person.
        await audit.InsertAsync(Entry(AuditActions.VmCreate, me, dc.Id, running[0]), CancellationToken.None);
        await audit.InsertAsync(Entry(AuditActions.Clone, me, dc.Id, 9000, $"9000 → {running[1]} « copie »; lié"), CancellationToken.None);
        await audit.InsertAsync(Entry(AuditActions.VmCreate, "autre", dc.Id, running[2]), CancellationToken.None);

        var before = await GetAsync<MyGuestsDto>("/api/vulnerabilities/mine");
        // VM 0 is deleted then made again by another person: it is no longer mine.
        await audit.InsertAsync(Entry(AuditActions.Destroy, "autre", dc.Id, running[0]), CancellationToken.None);
        await audit.InsertAsync(Entry(AuditActions.VmCreate, "autre", dc.Id, running[0]), CancellationToken.None);
        var after = await GetAsync<MyGuestsDto>("/api/vulnerabilities/mine");

        Assert.Multiple(() =>
        {
            Assert.That(nothing.Guests, Is.Empty, "aucune création au journal : aucun créateur connu");
            Assert.That(before.Guests.Select(g => g.VmId), Is.EquivalentTo(new[] { running[0], running[1] }));
            Assert.That(after.Guests.Select(g => g.VmId).ToList(), Is.EqualTo(new[] { running[1] }));
        });
    }

    private static AuditRecord Entry(string action, string userId, string datacenterId, int entityId, string? details = null) => new()
    {
        Timestamp = DateTimeOffset.UtcNow, UserId = userId, UserEmail = userId, Action = action, EntityType = AuditEntityTypes.VirtualMachine,
        EntityId = entityId.ToString(System.Globalization.CultureInfo.InvariantCulture), EntityName = "vm", DatacenterId = datacenterId, DatacenterName = "Paris",
        Details = details, Success = true
    };
}
