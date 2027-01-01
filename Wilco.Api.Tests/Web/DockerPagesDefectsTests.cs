extern alias WilcoWeb;

using System.Reflection;
using Wilco.Api.Tests.FakePve;
using System.Security.Claims;
using Entities.Constants;
using Entities.Interfaces;
using Entities.Models;
using Entities.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.JSInterop;
using WilcoWeb::Wilco.Pages.Docker;
using WilcoWeb::Wilco.Services;

namespace Wilco.Api.Tests.Web;

/// <summary>
///     Docker pages rendered for real (HtmlRenderer): copy window (hosts without the right, duplicate ports, error of a previous
///     copy, .env with a duplicated name), connection window (key not created), list (Select all), page of a stack (.env masked again,
///     time the compose was read); the page of a host through its code guards (right to connect, empty stack, disk legend).
/// </summary>
[TestFixture]
public sealed class DockerPagesDefectsTests
{
    private const string Compose = "services:\n  web:\n    image: nginx\n    ports:\n      - \"8080:80\"\n      - \"8081:81\"\nvolumes:\n  db-data: {}\n";

    private static DockerHostDto Host(string dc, int vm, string name) =>
        new() { DatacenterId = dc, DatacenterName = dc, VmId = vm, VmName = name, Address = "192.0.2.10", User = "wilco", StacksDir = "/opt/stacks", State = DockerHostState.Connected };

    private sealed class SignedIn : AuthenticationStateProvider
    {
        public override Task<AuthenticationState> GetAuthenticationStateAsync() =>
            Task.FromResult(new AuthenticationState(new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, "admin")], "test"))));
    }

    private sealed class TestNavigation : NavigationManager
    {
        public TestNavigation() => Initialize("http://localhost/", "http://localhost/");

        protected override void NavigateToCore(string uri, NavigationOptions options)
        {
        }
    }

    private static async Task<IServiceProvider> ServicesAsync(IProxmoxApiClient api, params AccessGrant[] grants)
    {
        api.GetMyAccessAsync(Arg.Any<CancellationToken>()).Returns(ApiResponse<EffectiveAccessDto>.Ok(new EffectiveAccessDto { PrincipalId = "user:7", Grants = grants }));
        api.GetDatacentersAsync(Arg.Any<CancellationToken>()).Returns(ApiResponse<IReadOnlyList<DatacenterDto>>.Ok([]));
        api.GetPlaceAsync(default!, default).ReturnsForAnyArgs(ApiResponse<PlaceOfferDto>.Ok(new PlaceOfferDto()));
        api.GetMyBulkBarAsync(Arg.Any<CancellationToken>()).Returns(ApiResponse<MyBulkBarDto>.Fail("UNAVAILABLE", "Préférence illisible."));
        var access = new AccessState(api, new ViewAsState());
        await access.EnsureLoadedAsync();
        var toasts = new ToastService();
        var hub = new HubService(new ConfigurationBuilder().Build(), null!, api, new PublicSettingsState(api), NullLogger<HubService>.Instance);
        var gate = new ArmingGate();
        var runner = new GuestActionRunner(new DialogService(), toasts, hub, access, gate);
        var navigation = new TestNavigation();
        return new ServiceCollection()
            .AddSingleton(api).AddSingleton(access).AddSingleton(Substitute.For<IJSRuntime>()).AddSingleton<IToastService>(toasts).AddSingleton(toasts).AddSingleton<IDialogService>(new DialogService())
            .AddSingleton(gate).AddSingleton(hub).AddSingleton(new PublicSettingsState(api)).AddSingleton(runner).AddSingleton(new UiState())
            .AddSingleton(new DockerReturnState()).AddSingleton(new ContextMenuService()).AddSingleton(new RouteResolver(api, navigation)).AddSingleton(new BulkBarPlacement(api))
            .AddSingleton(new DockerActionRunner(runner, api, toasts, new DialogService()))
            .AddSingleton<AuthenticationStateProvider>(new SignedIn()).AddSingleton<NavigationManager>(navigation).BuildServiceProvider();
    }

    private static string Source(string file) =>
        File.ReadAllText(Path.Combine(DemoCompose.Root, "Wilco.Web", "Pages", "Docker", file)).Replace("\r\n", "\n", StringComparison.Ordinal);

    // ------------------------------------------------------------------ copy window

    private static async Task<ComponentHarness<DockerCopyDialog>> CopyAsync(IProxmoxApiClient api, IReadOnlyList<DockerHostDto> hosts,
        Func<DockerHostDto, DockerHostReadDto?>? readOf = null, Func<DockerHostDto, bool>? canCommand = null)
    {
        var parameters = new Dictionary<string, object>
        {
            ["Hosts"] = hosts,
            ["Datacenters"] = (IReadOnlyList<DatacenterRef>)[new("dc1", "dc1", DatacenterProtection.Test), new("dc2", "dc2", DatacenterProtection.Test)],
            ["ReadOf"] = readOf ?? (_ => null)
        };
        if (canCommand is not null)
            parameters["CanCommandOn"] = canCommand;
        return await ComponentHarness<DockerCopyDialog>.CreateAsync(await ServicesAsync(api), parameters);
    }

    private static IProxmoxApiClient FilesApi(string compose, string env)
    {
        var api = Substitute.For<IProxmoxApiClient>();
        api.GetDockerFilesAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(ApiResponse<DockerStackFilesDto>.Ok(new DockerStackFilesDto { Stack = "web", ComposeFile = "compose.yaml", Compose = compose, Env = env }));
        return api;
    }

    private static bool CanGoOn(ComponentHarness<DockerCopyDialog> dialog) =>
        (bool)typeof(DockerCopyDialog).GetProperty("CanGoOn", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(dialog.Instance)!;

    [Test]
    public async Task CanGoOn_WhenTwoPublishedPortsGetTheSameHostPort_ShouldRefuseAndMarkTheField()
    {
        var (source, other) = (Host("dc1", 101, "vm-a"), Host("dc2", 102, "vm-b"));
        await using var dialog = await CopyAsync(FilesApi(Compose, ""), [source, other]);
        await dialog.InvokeAsync("ShowAsync", source, "web");
        dialog.SetField("_Step", 1);
        var distinct = CanGoOn(dialog);
        var ports = dialog.Field<Dictionary<int, int>>("_HostPorts")!;
        var lines = ports.Keys.Order().ToArray();
        ports[lines[0]] = 9000;
        ports[lines[1]] = 9000;
        var refused = CanGoOn(dialog);

        Assert.Multiple(() =>
        {
            Assert.That(lines, Has.Length.EqualTo(2));
            Assert.That(refused, Is.False, "deux ports publiés sur le même port d'hôte : la pile ne démarrerait pas");
            Assert.That(distinct, Is.True, "ports proposés distincts : on peut continuer");
        });
    }

    [Test]
    public async Task Ports_WhenTwoPublishedPortsShareTheHostPort_ShouldFlagBothFields()
    {
        var (source, other) = (Host("dc1", 101, "vm-a"), Host("dc2", 102, "vm-b"));
        await using var dialog = await CopyAsync(FilesApi(Compose, ""), [source, other]);
        await dialog.InvokeAsync("ShowAsync", source, "web");
        dialog.SetField("_Step", 1);
        var ports = dialog.Field<Dictionary<int, int>>("_HostPorts")!;
        foreach (var line in ports.Keys.ToList())
            ports[line] = 9000;
        await dialog.RenderAsync();

        Assert.That(System.Text.RegularExpressions.Regex.Count(dialog.Html, "form-control is-invalid"), Is.EqualTo(2), "le champ en double est marqué");
    }

    [Test]
    public async Task ShowAsync_WhenAnEarlierCopyWasRefused_ShouldNotShowItBeforeAnyTry()
    {
        var (source, other) = (Host("dc1", 101, "vm-a"), Host("dc2", 102, "vm-b"));
        await using var dialog = await CopyAsync(FilesApi(Compose, ""), [source, other]);
        await dialog.InvokeAsync("ShowAsync", source, "web");
        dialog.SetField("_CopyError", ErrorDetail.FromMessage("Copie refusée."));

        await dialog.InvokeAsync("ShowAsync", source, "autre");

        Assert.That(dialog.Field<ErrorDetail>("_CopyError"), Is.Null, "refus de la copie d'avant montré sur une autre pile");
    }

    [Test]
    public async Task ShowAsync_WhenTheEnvDefinesTheSameNameTwice_ShouldOpenWithTheLastValueOnce()
    {
        var (source, other) = (Host("dc1", 101, "vm-a"), Host("dc2", 102, "vm-b"));
        await using var dialog = await CopyAsync(FilesApi(Compose, "TZ=UTC\nMODE=a\nMODE=b\n"), [source, other]);

        await dialog.InvokeAsync("ShowAsync", source, "web");

        Assert.Multiple(() =>
        {
            Assert.That(dialog.Field<string?>("_Error"), Is.Null.Or.Empty);
            Assert.That(dialog.Field<Dictionary<string, string>>("_Values")!["MODE"], Is.EqualTo("b"), "la dernière valeur, comme Compose");
            Assert.That(dialog.Field<IReadOnlyList<EnvVariable>>("_Variables")!.Count(v => v.Name == "MODE"), Is.EqualTo(1), "chaque nom une fois");
        });
    }

    [Test]
    public async Task Hosts_WhenTheUserCannotConfigureOne_ShouldGreyItAndNotProposeIt()
    {
        var (source, allowed, denied) = (Host("dc1", 101, "vm-a"), Host("dc1", 102, "vm-ok"), Host("dc2", 103, "vm-denied"));
        await using var dialog = await CopyAsync(FilesApi(Compose, ""), [source, denied, allowed], canCommand: h => h.VmId != 103);

        await dialog.InvokeAsync("ShowAsync", source, "web");

        Assert.Multiple(() =>
        {
            Assert.That(dialog.Field<DockerHostDto>("_Target")!.VmName, Is.EqualTo("vm-ok"), "la destination proposée est un hôte permis, pas le premier venu");
            Assert.That(dialog.Html, Does.Match(@"<input[^>]*disabled[^>]*/>\s*<span[^>]*>\s*<strong[^>]*>vm-denied</strong>\s*<small[^>]*>Pas le droit de lancer des commandes sur cet hôte"), "hôte sans droit grisé ");
        });
    }

    [Test]
    public async Task Name_WhenTheTypedNameIsFreeAndTheOriginalNameToo_ShouldNotSayItExists()
    {
        var (source, other) = (Host("dc1", 101, "vm-a"), Host("dc2", 102, "vm-b"));
        await using var dialog = await CopyAsync(FilesApi(Compose, ""), [source, other], _ => new DockerHostReadDto { DatacenterId = "dc2", Stacks = [] });
        await dialog.InvokeAsync("ShowAsync", source, "web");

        dialog.SetField("_Name", "web2");
        await dialog.RenderAsync();

        Assert.That(dialog.Html, Does.Not.Contain("existe déjà sur"), "« web existe déjà » alors que web n'existe pas sur l'hôte");
    }

    [Test]
    public async Task Name_WhenTheOriginalNameIsTakenOnTheTarget_ShouldSayTheProposedNameIsNew()
    {
        var (source, other) = (Host("dc1", 101, "vm-a"), Host("dc2", 102, "vm-b"));
        var taken = new DockerHostReadDto { DatacenterId = "dc2", Stacks = [new DockerStackDto { Name = "web" }] };
        await using var dialog = await CopyAsync(FilesApi(Compose, ""), [source, other], h => h.VmId == 102 ? taken : null);

        await dialog.InvokeAsync("ShowAsync", source, "web");

        Assert.That(dialog.Html, Does.Contain("web existe déjà sur vm-b : nom proposé"));
    }

    // ------------------------------------------------------------------ connection window

    [Test]
    public async Task OpenAsync_WhenTheKeyCannotBeCreated_ShouldSayWhyInsteadOfSpinningOrBlamingTheAgent()
    {
        var api = Substitute.For<IProxmoxApiClient>();
        api.EnsureDockerKeyAsync(Arg.Any<CancellationToken>()).Returns(ApiResponse<DockerOverviewDto>.Fail("FORBIDDEN", "Création de la clé refusée."));
        api.ProbeDockerAgentAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(ApiResponse<DockerAgentProbeDto>.Ok(new DockerAgentProbeDto { Ready = true }));
        await using var dialog = await ComponentHarness<DockerConnectDialog>.CreateAsync(await ServicesAsync(api), new Dictionary<string, object> { ["PublicKey"] = "" });

        await dialog.InvokeAsync("OpenAsync", null, "dc1", "dc1", DatacenterProtection.Test, 101, "vm-a", "192.0.2.10", "/opt/stacks", null, null);
        var agent = dialog.Html;
        dialog.SetField("_Manual", true);
        await dialog.RenderAsync();
        var manual = dialog.Html;

        Assert.Multiple(() =>
        {
            Assert.That(agent, Does.Contain("Création de la clé refusée.").And.Not.Contain("Pose par l'agent impossible"), "mode agent : la vraie raison ");
            Assert.That(manual, Does.Contain("Création de la clé refusée."));
            Assert.That(manual, Does.Not.Contain("app-spinner"), "mode manuel : plus de roue sans fin");
        });
    }

    // ------------------------------------------------------------------ liste

    [Test]
    public async Task ToggleAll_WhenSomeHostsAreOutOfTheUserRights_ShouldSelectOnlyTheRowsTheUserCanActOn()
    {
        var api = Substitute.For<IProxmoxApiClient>();
        var (mine, theirs) = (Host("dc1", 101, "vm-mine"), Host("dc2", 202, "vm-theirs"));
        await using var page = await ComponentHarness<DockerPage>.CreateAsync(await ServicesAsync(api,
            new AccessGrant(Capabilities.VmPower, ScopeType.Datacenter, "dc1", null), new AccessGrant(Capabilities.VmConfig, ScopeType.Datacenter, "dc1", null)));
        page.SetField("_Overview", new DockerOverviewDto
        {
            Hosts = [mine, theirs], Datacenters = [new("dc1", "dc1", DatacenterProtection.Test), new("dc2", "dc2", DatacenterProtection.Test)]
        });
        var reads = page.Field<Dictionary<string, DockerHostReadDto>>("_Reads")!;
        foreach (var host in new[] { mine, theirs })
            reads[DockerViewRules.HostKey(host)] = new DockerHostReadDto
            {
                DatacenterId = host.DatacenterId, VmId = host.VmId, Containers = [new DockerContainerDto { Id = "c" + host.VmId, Name = "c" + host.VmId, State = "running" }]
            };

        await page.InvokeAsync("ToggleAll");

        var selected = page.Field<HashSet<string>>("_Selected")!;
        Assert.Multiple(() =>
        {
            Assert.That(selected, Has.Count.EqualTo(1), "seule la ligne de l'hôte permis est cochée");
            Assert.That(selected.Single(), Does.Contain("101"));
        });
    }

    // ------------------------------------------------------------------ page of a stack

    [Test]
    public async Task LoadAsync_WhenAnotherStackIsOpened_ShouldMaskTheEnvValuesAgain()
    {
        var api = Substitute.For<IProxmoxApiClient>();
        api.GetDockerHostAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(ApiResponse<DockerHostDto>.Fail("NOT_FOUND", "Hôte inconnu."));
        await using var page = await ComponentHarness<DockerStackPage>.CreateAsync(await ServicesAsync(api),
            new Dictionary<string, object> { ["DatacenterId"] = "dc1", ["VmId"] = 101, ["Stack"] = "web" });
        page.SetField("_EnvShown", true);

        await page.InvokeAsync("LoadAsync");

        Assert.That(page.Field<bool>("_EnvShown"), Is.False, "mots de passe et jetons de la nouvelle pile affichés en clair d'emblée");
    }

    [Test]
    public async Task Diff_WhenTheComposeWasReadAfterTheStackList_ShouldShowTheTimeOfTheComposeRead()
    {
        var api = FilesApi("services: {}\n", "");
        var host = Host("dc1", 101, "vm-a");
        var listRead = DateTimeOffset.Now.AddHours(-3);
        await using var page = await ComponentHarness<DockerStackPage>.CreateAsync(await ServicesAsync(api,
            new AccessGrant(Capabilities.VmConfig, ScopeType.Datacenter, "dc1", null), new AccessGrant(Capabilities.VmCommand, ScopeType.Datacenter, "dc1", null)),
            new Dictionary<string, object> { ["DatacenterId"] = "dc1", ["VmId"] = 101, ["Stack"] = "web" });
        page.SetField("_Host", host);
        page.SetField("_Read", new DockerHostReadDto
        {
            DatacenterId = "dc1", VmId = 101, ReadAt = listRead, Stacks = [new DockerStackDto { Name = "web", Directory = "/opt/stacks/web", ComposeFile = "compose.yaml" }]
        });
        page.SetField("_Tab", DockerRules.TabCompose);
        page.SetField("_Applied", new DockerAppliedDto { Compose = "services: {x: 1}\n" });
        page.SetField("_ShowDiff", true);

        await page.InvokeAsync("EnterTabAsync");

        Assert.Multiple(() =>
        {
            Assert.That(page.Html, Does.Contain("sur l'hôte, lu à"), "l'écart est affiché ");
            Assert.That(page.Html, Does.Not.Contain("sur l'hôte, lu à " + listRead.ToLocalTime().ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture)), "heure de la liste des piles, pas celle du compose");
        });
    }

    // ------------------------------------------------------------------ page of a host (code guards: no full render of the page)

    [Test]
    public void HostPage_ConnectAutomaticallyButton_ShouldFollowTheGuestCapabilityNotTheRole()
    {
        var source = Source("DockerHostPage.razor");
        var at = source.IndexOf("@T(\"Connecter automatiquement\")", StringComparison.Ordinal);
        var before = source[Math.Max(0, at - 700)..at];

        Assert.That(before, Does.Contain("@if (CanConnect)").And.Not.Contain("AuthorizeView Roles=\"@UserRoles.ConfigureVm\""),
            "bouton montré avec le rôle seul : la fenêtre s'ouvre avec toutes les actions refusées");
    }

    [Test]
    public void HostPage_StackRowMenu_ShouldTellAnEmptyStackFromAStackWithContainers() =>
        Assert.That(Source("DockerHostPage.razor"), Does.Contain("Name=\"@stack.Name\" EmptyStack=\"@(stack.Total == 0)\""),
            "la confirmation d'une pile vide annonçait que ses fichiers restent alors que le dossier est supprimé");

    [Test]
    public void HostPage_WhenTheAddressChangesToAnotherHost_ShouldForgetTheDatacenterOfTheOne()
    {
        Assert.That(Source("DockerHostPage.razor"), Does.Contain("(_Host, _Read, _Error, _Disk, _Datacenter) = (null, null, null, null, null);"),
            "le contrôle d'armement montrait le datacenter de l'hôte d'avant");
    }

    [Test]
    public void HostPage_DiskLegend_ShouldWrapOnPhones()
    {
        var css = File.ReadAllText(Path.Combine(DemoCompose.Root, "Wilco.Web", "wwwroot", "css", "proxmox.css"));
        var rule = System.Text.RegularExpressions.Regex.Match(css, @"\.dk-disk-legend\s*\{[^}]*\}");

        Assert.Multiple(() =>
        {
            Assert.That(Source("DockerHostPage.razor"), Does.Contain("class=\"dk-where dk-disk-legend\""));
            Assert.That(rule.Success && rule.Value.Contains("white-space: normal", StringComparison.Ordinal), Is.True, "légende « Images · Conteneurs · Volumes · Cache » coupée sur téléphone");
        });
    }
}
