using System.Net.Http.Json;
using Entities.Models;
using Entities.Resources;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Data;
using Wilco.Api.Services;
using Wilco.FakePve;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Windows vulnerabilities end to end: build and KB read by "listen" on the Windows VMs of the fake Proxmox, October 2026 document
///     of the fake MSRC (address set by the demo), kept in the database; Vulnerabilities report and VM page; without fake services, MSRC is
///     never contacted.
/// </summary>
[TestFixture]
public sealed class MsrcIntegrationTests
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
        // Additional VMs: 1003 is a running Windows Server 2022 (FakeSoftware).
        await _Factory.InitializeFakePveAsync(o => o with { ExtraVms = 4 });
        _Client = _Factory.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        await _Client.PostAsync("/api/node-ssh/key", null);
        foreach (var node in new[] { "pve-node-01", "pve-node-02", "pve-node-03" })
            await _Client.PostAsync($"/api/node-ssh/test/{dc.Id}/{node}", null);
        await _Factory.Services.GetRequiredService<IGuestServicesService>().RefreshAllAsync(onlyNew: false, CancellationToken.None);
        await _Factory.Services.GetRequiredService<IVulnerabilityService>().RefreshAsync(all: true, CancellationToken.None);
        return dc;
    }

    private async Task<T> GetAsync<T>(string url) => (await _Client.GetFromJsonAsync<ApiResponse<T>>(url, ApiFactory.Json))!.Data!;

    [Test]
    public async Task Report_WhenFakeMsrc_ShouldListWindowsCvesWithTheMissingKb()
    {
        _Factory = new ApiFactory(settings: new Dictionary<string, string>
        {
            ["Wilco:SimulatedNodeShell"] = "true", ["Wilco:DemoVulnerabilities:MsrcUrl"] = "http://fake-services.test/msrc"
        }) { FakeServices = () => _Services!.GetTestServer() };
        _Services = FakeServicesApp.Build(new FakeServicesOptions { SmtpPort = -1 }, configure: builder => builder.WebHost.UseTestServer());
        await _Services.StartAsync();
        var dc = await ReadAllAsync();

        var report = await GetAsync<VulnerabilityReportDto>("/api/vulnerabilities");
        // One group per system, the build in the VM's line.
        var windows = report.Software.FirstOrDefault(s => s is { Key: "windows-server", Version: "2022" });
        await using var db = await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync();
        Assert.Multiple(() =>
        {
            Assert.That(report.Msrc.LastSuccess, Is.Not.Null, "faux MSRC joint (adresse posée par la démo)");
            Assert.That(windows, Is.Not.Null, "Windows Server 2022 au cumulatif de septembre sur une VM simulée");
            Assert.That((windows?.Risk, windows?.Count, windows?.Worst?.Id), Is.EqualTo(((SoftwareRisk?)SoftwareRisk.Critical, (int?)3, "CVE-2026-100202")));
            Assert.That(windows?.Advice, Is.EqualTo(string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Software_AdviceInstallKb, "KB5126655")));
            Assert.That(windows?.Guests.Select(g => g.Build), Has.All.EqualTo("build 20348.5622"), "VM au cumulatif d'octobre : à jour, absente");
            Assert.That(db.MsrcDocuments.Select(d => d.Id).ToList(), Is.EqualTo(new[] { "2026-Oct" }), "document gardé en base");
        });

        var software = await GetAsync<GuestSoftwareDto>($"/api/datacenters/{dc.Id}/guests/{windows!.Guests[0].VmId}/software");
        var cve = software.Software.Single(s => s.Category == SoftwareCategory.System).Vulnerabilities[0];
        Assert.That((cve.Id, cve.FixedBy, cve.Link), Is.EqualTo(("CVE-2026-100202", "KB5126655", "https://msrc.microsoft.com/update-guide/vulnerability/CVE-2026-100202")));

        // "More detail": all the vulnerabilities, one page filtered by KB and sorted; each line says what "Fix" installs.
        var page = await GetAsync<VulnerabilityPageDto>(
            $"/api/datacenters/{dc.Id}/guests/{windows.Guests[0].VmId}/software/vulnerabilities?package=KB5126655&sort=Id&desc=false&size=10");
        Assert.Multiple(() =>
        {
            Assert.That(page.Total, Is.EqualTo(3));
            Assert.That(page.Items.Select(r => r.Id), Is.Ordered.Ascending);
            Assert.That(page.Items.Select(r => r.Fix?.Packages.Single()), Has.All.EqualTo("KB5126655"));
            Assert.That(page.Items[0].Link?.Label, Is.EqualTo("MSRC"));
            Assert.That(page.Packages, Does.Contain("KB5126655"));
        });
    }

    [Test]
    public async Task Report_WhenMsrcNeverReached_ShouldSayWhyAndKeepTheBuild()
    {
        _Factory = new ApiFactory(settings: new Dictionary<string, string> { ["Wilco:SimulatedNodeShell"] = "true" });
        await ReadAllAsync();

        var report = await GetAsync<VulnerabilityReportDto>("/api/vulnerabilities");

        Assert.That((report.Msrc.LastSuccess, report.Msrc.Error), Is.EqualTo(((DateTimeOffset?)null, Messages.Vulnerabilities_Unreachable)), "jamais la vraie base en test");
    }
}
