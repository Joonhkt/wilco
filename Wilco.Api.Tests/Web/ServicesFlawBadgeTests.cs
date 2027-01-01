extern alias WilcoWeb;

using Entities.Constants;
using Entities.Interfaces;
using Entities.Models;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.JSInterop;
using WilcoWeb::Wilco.Pages.Reports;
using WilcoWeb::Wilco.Pages.Vms;
using WilcoWeb::Wilco.Services;

namespace Wilco.Api.Tests.Web;

/// <summary>Vulnerability badge of Reports › Services, rendered for real: its words, and where a click leads.</summary>
[TestFixture]
public sealed class ServicesFlawBadgeTests
{
    private const string _Sheet = "/datacenters/dcflaws/vms/101?tab=software&flaw=nginx";

    private static readonly FixDto _Fix = new() { Package = "nginx", Version = "1.18.0-0ubuntu1.7", Packages = ["nginx", "nginx-common"], Fixed = 2, Total = 2 };

    private IProxmoxApiClient _Api = null!;

    private sealed class Navigation : NavigationManager
    {
        public Navigation(string address) => Initialize("http://localhost/", "http://localhost" + address);

        protected override void NavigateToCore(string uri, NavigationOptions options)
        {
        }
    }

    [SetUp]
    public void SetUp() => _Api = Substitute.For<IProxmoxApiClient>();

    private Task<ComponentHarness<T>> RenderAsync<T>(string address, Dictionary<string, object>? parameters = null) where T : class, IComponent
    {
        var access = new AccessState(_Api, new ViewAsState());
        var toasts = new ToastService();
        var dialogs = new DialogService();
        var gate = new ArmingGate();
        var settings = new PublicSettingsState(_Api);
        var hub = new HubService(new ConfigurationBuilder().Build(), null!, _Api, settings, NullLogger<HubService>.Instance);
        return ComponentHarness<T>.CreateAsync(new ServiceCollection()
            .AddSingleton(_Api).AddSingleton(access).AddSingleton(Substitute.For<IJSRuntime>()).AddSingleton<IToastService>(toasts).AddSingleton(gate).AddSingleton(hub)
            .AddSingleton(settings).AddSingleton<IDialogService>(dialogs).AddSingleton(new GuestActionRunner(dialogs, toasts, hub, access, gate)).AddSingleton(new UiState())
            .AddSingleton(new OpenRelays()).AddSingleton(new VulnerabilitySortState()).AddSingleton<NavigationManager>(new Navigation(address))
            .AddSupplyValueFromQueryProvider().BuildServiceProvider(), parameters);
    }

    /// <summary>The report on one VM whose website runs on a vulnerable nginx.</summary>
    private Task<ComponentHarness<ServicesReport>> ReportAsync(SoftwareRisk risk = SoftwareRisk.High, FixDto? fix = null, bool right = true)
    {
        var site = new GuestServiceDto { Port = 443, Kind = GuestServiceKind.Web, Family = GuestServiceFamily.Web, Name = "nginx", Url = "https://10.0.0.1" };
        _Api.GetMyAccessAsync(Arg.Any<CancellationToken>()).Returns(ApiResponse<EffectiveAccessDto>.Ok(new EffectiveAccessDto
        {
            PrincipalId = "user:7", Grants = right ? [new AccessGrant(Capabilities.VmConfig, ScopeType.Datacenter, "dcflaws", null)] : []
        }));
        _Api.GetServicesAsync(Arg.Any<DateTimeOffset>(), Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>()).Returns(ApiResponse<IReadOnlyList<DatacenterServicesDto>>.Ok(
            [new DatacenterServicesDto { DatacenterId = "dcflaws", DatacenterName = "Labo", Running = 1, Guests = [new GuestServicesDto { VmId = 101, Name = "web-01", Services = [site] }] }]));
        _Api.GetLinksAsync(Arg.Any<CancellationToken>()).Returns(ApiResponse<LinksDto>.Ok(new LinksDto()));
        _Api.GetPortsSoftwareAsync(Arg.Any<CancellationToken>()).Returns(ApiResponse<IReadOnlyList<GuestPortsSoftwareDto>>.Ok(
            [new GuestPortsSoftwareDto { DatacenterId = "dcflaws", VmId = 101, Ports = [new PortSoftwareDto { Port = 443, Engine = "nginx 1.18.0", Risk = risk, Key = "nginx", Fix = fix }] }]));
        _Api.GetServicesProgressAsync(Arg.Any<CancellationToken>()).Returns(ApiResponse<ServicesProgressDto>.Ok(new ServicesProgressDto()));
        _Api.PlanGuestPackagesAsync(Arg.Any<GuestPackagesPlanRequest>(), Arg.Any<CancellationToken>()).Returns(ApiResponse<GuestPackagesPlanDto>.Fail("X", "illisible"));
        return RenderAsync<ServicesReport>("/reports/services");
    }

    [TestCase("fr-FR", SoftwareRisk.Critical, "Faille critique")]
    [TestCase("fr-FR", SoftwareRisk.High, "Faille haute")]
    [TestCase("fr-FR", SoftwareRisk.EndOfLife, "Fin de support")]
    [TestCase("en-GB", SoftwareRisk.High, "High vulnerability")]
    [TestCase("en-GB", SoftwareRisk.EndOfLife, "End of support")]
    public async Task Badge_WhenShown_ShouldSayWhatItIsAbout(string culture, SoftwareRisk risk, string expected)
    {
        using var _ = new CultureScope(culture);
        await using var page = await ReportAsync(risk);

        Assert.That(page.Html, Does.Contain($">{expected}</a>"));
    }

    [Test]
    public async Task Badge_WhenTheSeverityIsHidden_ShouldOnlySayVulnerabilityAndStillOpenTheWindow()
    {
        using var _ = new CultureScope("fr-FR");
        await using var page = await ReportAsync(fix: _Fix);

        await page.InvokeAsync("ShowSeverityAsync", false);

        Assert.Multiple(() =>
        {
            Assert.That(page.DisabledButtons("Faille"), Is.EqualTo(new[] { false }));
            Assert.That(page.Html, Does.Not.Contain("Faille haute").And.Not.Contain("risk-high"));
        });
    }

    [Test]
    public async Task Badge_WhenClicked_ShouldOpenTheWindowOnThePackagesThatFix()
    {
        using var _ = new CultureScope("fr-FR");
        await using var page = await ReportAsync(fix: _Fix);

        await page.ClickAsync("Faille haute");

        await _Api.Received(1).PlanGuestPackagesAsync(
            Arg.Is<GuestPackagesPlanRequest>(r => r.Targets.Single().DatacenterId == "dcflaws" && r.Targets.Single().VmId == 101 && string.Join(" ", r.Packages) == "nginx nginx-common"),
            Arg.Any<CancellationToken>());
    }

    [TestCase(false, true)]
    [TestCase(true, false)]
    public async Task Badge_WhenNothingCanBeUpdatedHere_ShouldLeadToTheSheetOfTheSoftware(bool hasFix, bool right)
    {
        using var _ = new CultureScope("fr-FR");
        await using var page = await ReportAsync(fix: hasFix ? _Fix : null, right: right);

        Assert.Multiple(() =>
        {
            Assert.That(page.Html, Does.Contain($"href=\"{_Sheet}\""));
            Assert.That(page.DisabledButtons("Faille haute"), Is.Empty);
        });
    }

    [TestCase("nginx", "Failles de nginx")]
    [TestCase("php", "Failles de PHP")]
    public async Task SoftwareTab_WhenOpenedOnASoftware_ShouldUnfoldItsRowOnly(string software, string label)
    {
        using var _ = new CultureScope("fr-FR");
        var datacenter = new DatacenterRef("dcflaws", "Labo", DatacenterProtection.Test);
        await using var tab = await RenderAsync<GuestSoftwareTab>(_Sheet.Replace("nginx", software, StringComparison.Ordinal), new Dictionary<string, object>
        {
            ["Datacenter"] = datacenter,
            ["Guest"] = new GuestDetailDto { Datacenter = datacenter, Summary = new GuestSummary { DatacenterId = "dcflaws", DatacenterName = "Labo", VmId = 101, Type = GuestType.Qemu, Name = "web-01", Node = "pve1", Status = "running" } },
            ["Software"] = new GuestSoftwareDto
            {
                DatacenterId = "dcflaws", VmId = 101,
                Software =
                [
                    new SoftwareDto { Key = "nginx", Category = SoftwareCategory.WebServer, Name = "nginx", Version = "1.18.0", Risk = SoftwareRisk.High, Severity = VulnerabilitySeverity.High, Count = 1,
                        Vulnerabilities = [new VulnerabilityDto { Id = "CVE-2021-23017", Severity = VulnerabilitySeverity.High }] },
                    new SoftwareDto { Key = "php", Category = SoftwareCategory.Language, Name = "PHP", Version = "7.4.3", Risk = SoftwareRisk.EndOfLife, Advice = "Passer à PHP 8.5",
                        Support = new SupportDto { State = SupportState.EndOfLife } }
                ]
            }
        });

        Assert.Multiple(() =>
        {
            Assert.That(tab.Html.Split("class=\"gsw-detail\""), Has.Length.EqualTo(2), "une seule ligne dépliée");
            Assert.That(tab.Html, Does.Match($"id=\"gsw-flaw\"[^>]*>\\s*<td[^>]*>\\s*<button[^>]*aria-expanded=\"true\" aria-label=\"{label}\""));
        });
    }
}
