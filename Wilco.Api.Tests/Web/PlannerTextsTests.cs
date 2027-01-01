extern alias WilcoWeb;

using System.Globalization;
using Entities.Models;
using Entities.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.JSInterop;
using WilcoWeb::Wilco.Pages.Tools;
using WilcoWeb::Wilco.Services;
using WilcoWeb::Wilco.Shared.Components.Planning;

namespace Wilco.Api.Tests.Web;

/// <summary>Schedules, rendered for real: what is written is what will run, the VMs of a node as well as the day of a click in the agenda.</summary>
[TestFixture]
public sealed class PlannerTextsTests
{
    private sealed class Navigation : NavigationManager
    {
        public Navigation() => Initialize("http://localhost/", "http://localhost/");
    }

    private sealed class SignedIn : AuthenticationStateProvider
    {
        public override Task<AuthenticationState> GetAuthenticationStateAsync() =>
            Task.FromResult(new AuthenticationState(new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity("test"))));
    }

    private static Task<ComponentHarness<T>> RenderAsync<T>(IReadOnlyDictionary<string, object>? parameters = null) where T : class, IComponent
    {
        var api = MigrationDialogsRenderTests.Api();
        var (access, toasts, gate, dialogs, settings) = (new AccessState(api, new ViewAsState()), new ToastService(), new ArmingGate(), new DialogService(), new PublicSettingsState(api));
        var hub = new HubService(new ConfigurationBuilder().Build(), null!, api, settings, NullLogger<HubService>.Instance);
        return ComponentHarness<T>.CreateAsync(new ServiceCollection().AddLogging().AddAuthorizationCore().AddCascadingAuthenticationState()
            .AddSingleton<AuthenticationStateProvider>(new SignedIn()).AddSingleton<NavigationManager>(new Navigation())
            .AddSingleton(api).AddSingleton(access).AddSingleton(Substitute.For<IJSRuntime>()).AddSingleton<IToastService>(toasts).AddSingleton(gate).AddSingleton(hub)
            .AddSingleton(settings).AddSingleton<RouteResolver>().AddSingleton<IDialogService>(dialogs).AddSingleton<ActionPlannerDraft>()
            .AddSingleton(new GuestActionRunner(dialogs, toasts, hub, access, gate)).BuildServiceProvider(), parameters);
    }

    [TestCase(ActionStepKind.Start, true)]
    [TestCase(ActionStepKind.Shutdown, true)]
    [TestCase(ActionStepKind.Reboot, true)]
    [TestCase(ActionStepKind.Migrate, true)]
    [TestCase(ActionStepKind.NodeReboot, false)]
    public async Task ScheduleOnANode_ShouldSayWhetherItActsOnAllItsVms(ActionStepKind kind, bool guests)
    {
        await using var page = await RenderAsync<ActionPlannerFormPage>();
        var form = new ActionPlannerForm { DatacenterId = "dc1", Name = "Nuit", TargetKind = PlanTargetKind.Node };
        form.NodeNames.Add("pve4");
        form.Steps.Add(new ActionStepEdit { Kind = kind });
        page.SetField("_Datacenters", (IReadOnlyList<DatacenterDto>)[new DatacenterDto { Id = "dc1", Name = "Labo", ApiUrl = "https://pve.test:8006", TokenId = "wilco@pve!t" }]);
        page.SetField("_Form", form);
        await page.RenderAsync();

        Assert.Multiple(() =>
        {
            Assert.That(((OperationTarget?)page.Call("get_Target"))?.Scope, Is.EqualTo(guests ? "Toutes les VM de pve4" : "pve4"));
            Assert.That(page.Html, Does.Contain($">{(guests ? PlannableActions.Find(PlanTargetKind.Node, kind)!.Label : ActionScheduleRules.Label(kind))}</strong>"));
            if (guests)
                Assert.That(page.Html, Does.Not.Contain($">{ActionScheduleRules.Label(kind)}</strong>"), "« la VM » : il n'y en a pas qu'une");
        });

        form.TargetKind = PlanTargetKind.Vm;
        Assert.That(((OperationTarget?)page.Call("get_Target"))?.Scope, Does.Not.Contain("Toutes les VM"));
    }

    /// <summary>No node ticked: there is nothing to arm, the button is greyed out with its reason.</summary>
    [TestCase(false)]
    [TestCase(true)]
    public async Task Schedule_WhenNoNodeIsTicked_ShouldNotOfferToArm(bool ticked)
    {
        await using var page = await RenderAsync<ActionPlannerFormPage>();
        var form = new ActionPlannerForm { DatacenterId = "dc1", Name = "Nuit", TargetKind = PlanTargetKind.Node };
        if (ticked)
            form.NodeNames.Add("pve4");
        form.Steps.Add(new ActionStepEdit { Kind = ActionStepKind.NodeReboot });
        page.SetField("_Datacenters", (IReadOnlyList<DatacenterDto>)[new DatacenterDto { Id = "dc1", Name = "Labo", ApiUrl = "https://pve.test:8006", TokenId = "wilco@pve!t" }]);
        page.SetField("_Form", form);
        await page.RenderAsync();

        var reason = PlanTargetRules.Validate(PlanTargetKind.Node, [], [], null, "dc1");
        Assert.That(reason, Is.Not.Null.And.Not.Empty);
        Assert.That(page.Html.Contains($"title=\"{reason}\"", StringComparison.Ordinal), Is.EqualTo(!ticked));
    }

    [Test]
    public async Task Form_WithoutADatacenter_ShouldAskForItAndNotForAVm()
    {
        await using var page = await RenderAsync<ActionPlannerFormPage>();
        page.SetField("_Form", new ActionPlannerForm { DatacenterId = "", Name = "Nuit", TargetKind = PlanTargetKind.Vm });

        Assert.That(page.Call("get__NoTarget"), Is.EqualTo("Choisissez un datacenter."));
    }

    /// <summary>List, agenda and export: "Éteindre les VM" on a node, where "Éteindre" would read as the node itself.</summary>
    [TestCase(ActionStepKind.Shutdown, true)]
    [TestCase(ActionStepKind.NodeReboot, false)]
    public async Task ListOfSchedules_OnANode_ShouldNameTheVms(ActionStepKind kind, bool guests)
    {
        var (short_, node) = (ActionScheduleRules.Label(kind), PlannableActions.Find(PlanTargetKind.Node, kind)!.Label);
        await using var page = await RenderAsync<ActionPlannerPage>();
        ActionScheduleDto Schedule(PlanTargetKind target) => new()
        {
            Id = 7, DatacenterId = "dc1", DatacenterName = "Labo", Name = "Nuit", TargetKind = target, NodeNames = ["pve4"], Steps = [new ActionStepDto { Kind = kind }]
        };
        object?[] Item(PlanTargetKind target) => [new ActionAgendaItemDto { ScheduleId = 7, Title = "Nuit", DatacenterId = "dc1", TargetKind = target, Steps = [kind] }, false];

        page.SetField("_Loading", false);
        page.SetField("_Schedules", (IReadOnlyList<ActionScheduleDto>)[Schedule(PlanTargetKind.Node)]);
        await page.RenderAsync();
        var (html, csv, item) = (page.Html, (string)page.Call("BuildCsv")!, (PlanningAgendaItem)page.Call("ToItem", Item(PlanTargetKind.Node))!);
        page.SetField("_Schedules", (IReadOnlyList<ActionScheduleDto>)[Schedule(PlanTargetKind.Vm)]);

        var expected = guests ? node : short_;
        Assert.Multiple(() =>
        {
            Assert.That(guests, Is.EqualTo(node != short_), "témoin");
            Assert.That(html, Does.Contain($">{expected}</span>"));
            Assert.That(csv, Does.Contain(expected));
            Assert.That(item.Title, Does.StartWith(expected));
            Assert.That(item.Tooltip, Does.Contain(" · " + expected), "l'infobulle dit comme la case");
            Assert.That((string)page.Call("BuildCsv")!, Does.Contain(short_).And.Not.Contain("les VM"), "sur une VM, rien ne change");
        });
    }

    [TestCase(12)]
    [TestCase(0)]
    public async Task Agenda_WhenACellIsClicked_ShouldPlanTheDayOfItsTooltip(int dayStart)
    {
        List<DateTime> planned = [];
        await using var agenda = await RenderAsync<PlanningAgenda>(new Dictionary<string, object>
        {
            ["CanAdd"] = true, ["DayStartHour"] = dayStart, ["OnSlotClicked"] = EventCallback.Factory.Create<DateTime>(this, planned.Add)
        });
        agenda.SetField("_Anchor", new DateOnly(2026, 12, 30));
        await agenda.InvokeAsync("SetHoursAsync", dayStart, dayStart);

        var cells = agenda.Clickable("pa-add");
        foreach (var cell in cells)
            await cell.Click();

        Assert.Multiple(() =>
        {
            Assert.That(cells, Has.Count.GreaterThanOrEqualTo(7 * 24), "une semaine entière");
            Assert.That(cells.Select(c => c.Title), Is.EqualTo(planned.Select(p => $"Programmer ici · {p.ToString("dddd d MMMM HH:mm", CultureInfo.CurrentCulture)}")));
            Assert.That(planned, Is.Unique.And.Ordered);
            Assert.That(planned[0], Is.EqualTo(new DateTime(2026, 12, 28, dayStart, 0, 0)));
            Assert.That(planned[^1].Date, Is.EqualTo(new DateTime(2027, 1, dayStart == 0 ? 3 : 4)));
            Assert.That(agenda.Html, dayStart == 0 ? Does.Not.Contain("31 → 1") : Does.Contain("31 → 1"));
        });
    }
}
