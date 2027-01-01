extern alias WilcoWeb;

using System.Reflection;
using System.Security.Claims;
using System.Text.RegularExpressions;
using Entities.Constants;
using Entities.Interfaces;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.JSInterop;
using WilcoWeb::Wilco.Pages.Clients;
using WilcoWeb::Wilco.Pages.Vms;
using WilcoWeb::Wilco.Services;

namespace Wilco.Api.Tests.Web;

/// <summary>
///     Page of a VM and of a client rendered for real, then every tab opened one after the other: a tab that breaks the page
///     (two neighbours with the same key, exception of a tab) fails here, not in front of the user.
/// </summary>
[TestFixture]
public sealed class DetailPageTabsRenderTests
{
    private static readonly DatacenterRef _Datacenter = new("dc1", "Paris", DatacenterProtection.Production);

    [Test]
    public Task VmDetail_WhenEveryTabIsOpened_ShouldStayUp() =>
        OpenEachAsync(VmPageAsync, [.. VmDetailTabRules.Tabs.Select(t => t.Key).Where(t => t != "summary")], "vm-tab-card");

    [TestCase(true)]
    [TestCase(false)]
    public async Task VmDetail_WhenItsCopyIsLeftAfterAReturn_ShouldSayItLockedOrNot(bool locked)
    {
        await using var page = await VmPageAsync();
        var guest = page.Field<GuestDetailDto>("_Guest")!;
        page.SetField("_Guest", guest with { Summary = guest.Summary with { Status = "stopped", Lock = locked ? "migrate" : null } });
        page.SetField("_LockInfo", locked ? new GuestLockDto { What = "lock left", Lock = "migrate", Stale = true } : null);
        page.SetField("_Relocated", new RelocationDto
        {
            Id = 1, SourceId = "dc2", SourceName = "Lyon", DestinationId = "dc1", DestinationName = "Paris", Name = "vm-a", VmId = 101, TargetVmId = 101,
            State = RelocationState.Returned, KeptOnSource = false, JobId = "job-1", ReminderAt = DateTimeOffset.UtcNow.AddDays(7)
        });
        await page.RenderAsync();
        var html = System.Net.WebUtility.HtmlDecode(page.Html);

        Assert.Multiple(() =>
        {
            Assert.That(html, Does.Contain("revenue à Lyon").And.Contain("Supprimer la copie ›").And.Not.Contain("Supprimer ou ramener"));
            Assert.That(html.Contains("Revenue à Lyon, copie gardée arrêtée ici", StringComparison.Ordinal), Is.EqualTo(locked), "why the actions are greyed out");
            Assert.That(html, Does.Not.Contain(GuestLockRules.Tooltip), "no task holds it");
        });
    }

    [TestCase(false)]
    [TestCase(true)]
    public Task ClientDetail_WhenEveryTabIsOpened_ShouldStayUp(bool deployFailed) =>
        OpenEachAsync(() => ClientPageAsync(deployFailed), ["controles", "network", "sondes", "operations", "history"], "cs-head-compact");

    /// <summary>A VM left halfway: the page says it and greys out what could only fail.</summary>
    [TestCase(false)]
    [TestCase(true)]
    public async Task VmDetail_WhenTheVmWasLeftHalfway_ShouldGreyOutWhatCannotSucceed(bool restore)
    {
        await using var page = await VmPageAsync();
        page.SetField("_Guest", new GuestDetailDto
        {
            Datacenter = _Datacenter, Cores = 2, MemoryMb = 2048, QmpStatus = restore ? null : GuestStatuses.InMigrate, Functions = Capabilities.All,
            AllowedActions = restore ? [PowerAction.Start] : [PowerAction.Stop],
            Summary = new GuestSummary { DatacenterId = "dc1", DatacenterName = "Paris", VmId = 101, Name = "vm-a", Status = restore ? "stopped" : "running", Node = "pve-1", Type = GuestType.Qemu }
        });
        if (restore)
        {
            page.SetField("_RecentTasks", (IReadOnlyList<TaskDto>)[new TaskDto
            {
                Upid = "u", DatacenterId = "dc1", DatacenterName = "Paris", Node = "pve-1", Type = "qmrestore", TargetId = "101", State = TaskState.Error,
                StartedAt = DateTimeOffset.UtcNow.AddMinutes(-5), EndedAt = DateTimeOffset.UtcNow.AddMinutes(-4)
            }]);
        }

        await page.RenderAsync();

        var html = System.Net.WebUtility.HtmlDecode(page.Html);
        if (restore)
            Assert.That(html, Does.Contain("Restauration inachevée ›").And.Contain("Sa restauration n'est pas allée au bout"));
        else
            Assert.That(html, Does.Contain(Messages.Ui_Guest_HalfCopyTooltip).And.Not.Contain("Restauration inachevée"));
        Assert.That(Regex.IsMatch(html, $"<button[^>]*disabled[^>]*>(?:(?!</button>).)*{(restore ? "Démarrer" : "Migrer")}", RegexOptions.Singleline), Is.True, "greyed out");
    }

    /// <summary>Unlocked after a rollback that stopped halfway: the page still says it, "Start" stays possible (it asks first).</summary>
    [Test]
    public async Task VmDetail_WhenTheRollbackDidNotFinish_ShouldSayItAndKeepStart()
    {
        await using var page = await VmPageAsync();
        page.SetField("_Guest", new GuestDetailDto
        {
            Datacenter = _Datacenter, Cores = 2, MemoryMb = 2048, Functions = Capabilities.All, AllowedActions = [PowerAction.Start],
            Summary = new GuestSummary { DatacenterId = "dc1", DatacenterName = "Paris", VmId = 101, Name = "vm-a", Status = "stopped", Node = "pve-1", Type = GuestType.Qemu }
        });
        page.SetField("_RecentTasks", (IReadOnlyList<TaskDto>)[new TaskDto
        {
            Upid = "u", DatacenterId = "dc1", DatacenterName = "Paris", Node = "pve-1", Type = "qmrollback", TargetId = "101", State = TaskState.Error,
            StartedAt = DateTimeOffset.UtcNow.AddMinutes(-5), EndedAt = DateTimeOffset.UtcNow.AddMinutes(-4)
        }]);

        await page.RenderAsync();

        var html = System.Net.WebUtility.HtmlDecode(page.Html);
        Assert.That(html, Does.Contain("Retour inachevé ›").And.Contain(Messages.Guest_RollbackHalfway));
        Assert.That(Regex.IsMatch(html, "<button[^>]*disabled[^>]*>(?:(?!</button>).)*Démarrer", RegexOptions.Singleline), Is.False, "still possible");
    }

    private static async Task<ComponentHarness<VmDetail>> VmPageAsync()
    {
        var page = await RenderAsync<VmDetail>(new Dictionary<string, object> { ["DatacenterId"] = "dc1", ["VmId"] = 101 });
        page.SetField("_Datacenter", new DatacenterDto { Id = "dc1", Name = "Paris", ApiUrl = "https://pve.test:8006", TokenId = "wilco@pve!t", Protection = DatacenterProtection.Production });
        page.SetField("_DatacenterRef", _Datacenter);
        page.SetField("_Guest", new GuestDetailDto
        {
            Datacenter = _Datacenter, Cores = 2, MemoryMb = 2048, FirewallEnabled = true, FirewallRules = 1,
            Summary = new GuestSummary { DatacenterId = "dc1", DatacenterName = "Paris", VmId = 101, Name = "vm-a", Status = "running", Node = "pve-1", Type = GuestType.Qemu }
        });
        return page;
    }

    private static async Task<ComponentHarness<ClientDetail>> ClientPageAsync(bool deployFailed)
    {
        var page = await RenderAsync<ClientDetail>(new Dictionary<string, object> { ["Code"] = "acme" });
        page.SetField("_CanProbes", true);
        page.SetField("_Detail", new ClientDetailDto
        {
            Client = new ClientDto
            {
                Code = "acme", Name = "Acme", DatacenterId = "dc1", Pool = "acme", Active = !deployFailed,
                DeployState = deployFailed ? ClientDeployState.Failed : ClientDeployState.None
            },
            Datacenter = _Datacenter, CanOperate = true, CanRunOperations = true, CanLevel2 = true, CanEdit = true, CanRecoverDeploy = deployFailed,
            UpdateOperation = new ClientOperationDto { Id = 1, ProjectId = 1, TemplateId = 1, TemplateName = "client-update", Label = "Mettre à jour", Category = ClientOperationCategory.Update }
        });
        return page;
    }

    /// <summary>From the summary to each tab and back, then from tab to tab: the page only breaks on a change. A broken page is never read again.</summary>
    private static async Task OpenEachAsync<T>(Func<Task<ComponentHarness<T>>> open, IReadOnlyList<string> tabs, string shown) where T : class, IComponent
    {
        Assert.That(tabs, Has.Count.GreaterThan(4));
        List<string> broken = [];
        foreach (var path in tabs.Select(t => new[] { null, t, null }).Append([.. tabs, null]))
        {
            await using var page = await open();
            foreach (var tab in path)
            {
                try
                {
                    await OpenAsync(page, tab);
                    if (page.Html.Contains(shown, StringComparison.Ordinal) != tab is not null)
                        broken.Add($"{tab ?? "summary"}: not shown");
                }
                catch (Exception exception)
                {
                    broken.Add($"{tab ?? "summary"}: {exception.GetBaseException().Message}");
                    break;
                }
            }
        }

        Assert.That(broken, Is.Empty);
    }

    private static Task OpenAsync<T>(ComponentHarness<T> page, string? tab) where T : class, IComponent
    {
        page.Instance.GetType().GetProperty("Tab")!.SetValue(page.Instance, tab);
        return page.RenderAsync();
    }

    private static Task<ComponentHarness<T>> RenderAsync<T>(Dictionary<string, object> parameters) where T : class, IComponent
    {
        var services = new ServiceCollection().AddLogging().AddAuthorizationCore().AddCascadingAuthenticationState()
            .AddSingleton<AuthenticationStateProvider>(new SignedIn()).AddSingleton<IConfiguration>(new ConfigurationBuilder().Build())
            .AddSingleton(SilentApi.Create()).AddSingleton(Substitute.For<IJSRuntime>()).AddSingleton<NavigationManager>(new Navigation()).AddSingleton(TimeProvider.System)
            .AddSingleton<IToastService, ToastService>().AddSingleton<IDialogService, DialogService>().AddSingleton<ArmingGate>().AddSingleton<ViewAsState>().AddSingleton<AccessState>()
            .AddSingleton<PublicSettingsState>().AddSingleton<UiState>().AddSingleton<RouteResolver>().AddSingleton<PageHistory>().AddSingleton<InventoryReturnState>()
            .AddSingleton<GuestActionRunner>().AddSingleton<DockerActionRunner>().AddSingleton<DockerReturnState>().AddSingleton<ContextMenuService>().AddSingleton<ModuleOrderSigner>()
            .AddSingleton<VulnerabilitySortState>().AddSingleton<OperationsState>().AddSingleton<AiSolutionRunner>().AddSingleton<AiTerminalHandoff>().AddSingleton<AiStatusState>()
            .AddSingleton<BulkBarPlacement>().AddSingleton<MyPreferencesState>().AddSingleton<HiddenOperationsState>().AddSingleton<LiveClient>().AddSingleton<LiveStore>()
            .AddSingleton<LiveDetailService>().AddSingleton(new WebConfigurationState(_ => null, false))
            .AddSingleton(s => new HubService(s.GetRequiredService<IConfiguration>(), null!, s.GetRequiredService<IProxmoxApiClient>(), s.GetRequiredService<PublicSettingsState>(), NullLogger<HubService>.Instance));
        return ComponentHarness<T>.CreateAsync(services.BuildServiceProvider(), parameters);
    }

    /// <summary>API that answers every reading by a clean refusal: the tabs show their error, none of them receives an empty response.</summary>
    private class SilentApi : DispatchProxy
    {
        public static IProxmoxApiClient Create() => Create<IProxmoxApiClient, SilentApi>();

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            var type = method!.ReturnType;
            if (!type.IsGenericType || type.GetGenericTypeDefinition() != typeof(Task<>))
                return type == typeof(Task) ? Task.CompletedTask : type.IsValueType && type != typeof(void) ? Activator.CreateInstance(type) : null;
            var answer = type.GetGenericArguments()[0];
            var value = answer.IsGenericType && answer.GetGenericTypeDefinition() == typeof(ApiResponse<>)
                ? answer.GetMethods(BindingFlags.Public | BindingFlags.Static).First(m => m.Name == "Fail" && m.GetParameters() is [{ ParameterType: var code }, { ParameterType: var text }, ..]
                    && code == typeof(string) && text == typeof(string)) is var fail
                    ? fail.Invoke(null, [.. fail.GetParameters().Select((p, i) => i == 0 ? "TEST" : i == 1 ? "muet" : p.HasDefaultValue ? p.DefaultValue : null)])
                    : null
                : answer.IsValueType ? Activator.CreateInstance(answer) : null;
            return typeof(Task).GetMethod(nameof(Task.FromResult))!.MakeGenericMethod(answer).Invoke(null, [value]);
        }
    }

    private sealed class Navigation : NavigationManager
    {
        public Navigation() => Initialize("http://localhost/", "http://localhost/");

        protected override void NavigateToCore(string uri, NavigationOptions options)
        {
        }
    }

    private sealed class SignedIn : AuthenticationStateProvider
    {
        public override Task<AuthenticationState> GetAuthenticationStateAsync() =>
            Task.FromResult(new AuthenticationState(new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, "admin")], "test"))));
    }
}
