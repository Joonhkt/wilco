using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class DashboardLayoutsTests
{
    /// <summary>The dashboard from before the datacenters card: a four-widget layout to exercise the modifications.</summary>
    private static readonly IReadOnlyList<WidgetPlacement> _Infra =
    [
        new() { Id = DashboardCatalog.Gauges, Type = DashboardCatalog.Gauges, Size = WidgetSize.Full },
        new() { Id = DashboardCatalog.NodeLoad, Type = DashboardCatalog.NodeLoad, Size = WidgetSize.Full },
        new() { Id = DashboardCatalog.GuestsByState, Type = DashboardCatalog.GuestsByState, Size = WidgetSize.Medium },
        new() { Id = DashboardCatalog.GuestsSpread, Type = DashboardCatalog.GuestsSpread, Size = WidgetSize.Medium }
    ];

    private static bool Admin(string roleSet) => roleSet.Split(',').Contains(UserRoles.DevOps);

    private static IEnumerable<string> Ids(IReadOnlyList<WidgetPlacement> layout) => layout.Select(w => w.Id);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Validate_ShouldRefuseEachKindOfInvalidLayout", Validate_ShouldRefuseEachKindOfInvalidLayout),
            ("RoleOf_WhenRolesDerivedFromTheRightsPage_ShouldMatchTheDefaultLayouts", RoleOf_WhenRolesDerivedFromTheRightsPage_ShouldMatchTheDefaultLayouts),
            ("Catalog_ShouldDeclareCoherentTypes", Catalog_ShouldDeclareCoherentTypes),
            ("Allowed_ShouldDropWidgetsThePersonCannotSeeAndCountThem", Allowed_ShouldDropWidgetsThePersonCannotSeeAndCountThem),
            ("BuiltIn_WhenInfrastructureRole_ShouldPlaceTheMapBesideWhatToHandleAndWhatIsRunning", BuiltIn_WhenInfrastructureRole_ShouldPlaceTheMapBesideWhatToHandleAndWhatIsRunning),
            ("AllowedFor_WhenInfrastructureWithoutPbs_ShouldNotOfferThePbsWidget", AllowedFor_WhenInfrastructureWithoutPbs_ShouldNotOfferThePbsWidget),
            ("MoveOnto_ShouldTakeThePlaceOfTheTarget", MoveOnto_ShouldTakeThePlaceOfTheTarget),
            ("Configure_ShouldSetAValueAndForgetItWhenBackToTheDefault", Configure_ShouldSetAValueAndForgetItWhenBackToTheDefault),
            ("BuiltIn_WhenInfrastructureRoleWithoutPbs_ShouldKeepEveryWidget", BuiltIn_WhenInfrastructureRoleWithoutPbs_ShouldKeepEveryWidget),
            ("Add_WhenTypeAlreadyPresent_ShouldAppendWithAFreshIdAndTheDefaultSize", Add_WhenTypeAlreadyPresent_ShouldAppendWithAFreshIdAndTheDefaultSize),
            ("Resize_WhenSizeAllowed_ShouldApplyItElseKeepTheOldOne", Resize_WhenSizeAllowed_ShouldApplyItElseKeepTheOldOne),
            ("RoleOf_WhenSeveralRoles_ShouldPreferTheInfrastructureOverTheDirection", RoleOf_WhenSeveralRoles_ShouldPreferTheInfrastructureOverTheDirection),
            ("MoveBy_ShouldShiftOneStepAndStayWithinBounds", MoveBy_ShouldShiftOneStepAndStayWithinBounds),
            ("BuiltIn_WhenDirection_ShouldOnlyHoldPilotageWidgets", BuiltIn_WhenDirection_ShouldOnlyHoldPilotageWidgets),
            ("AllowedFor_WhenDirectionOnly_ShouldOfferNoInfrastructureWidget", AllowedFor_WhenDirectionOnly_ShouldOfferNoInfrastructureWidget),
            ("BuiltIn_WhenUnknownBoardOrNoRole_ShouldBeEmpty", BuiltIn_WhenUnknownBoardOrNoRole_ShouldBeEmpty),
            ("Validate_WhenLayoutIsSound_ShouldAcceptIt", Validate_WhenLayoutIsSound_ShouldAcceptIt),
            ("BuiltIn_ShouldPassItsOwnValidation", BuiltIn_ShouldPassItsOwnValidation),
            ("Remove_ShouldDropOnlyThatWidget", Remove_ShouldDropOnlyThatWidget),
            ("Add_WhenTypeUnknown_ShouldLeaveTheLayoutUnchanged", Add_WhenTypeUnknown_ShouldLeaveTheLayoutUnchanged));

        void Validate_ShouldRefuseEachKindOfInvalidLayout()
        {
            var jobs = new WidgetPlacement { Id = "jobs", Type = DashboardCatalog.Jobs, Size = WidgetSize.Medium };

            Assert.Multiple(() =>
            {
                Assert.That(DashboardLayouts.Validate(null, 30), Is.Not.Null);
                Assert.That(DashboardLayouts.Validate([null!], 30), Is.EqualTo(Messages.Dashboard_Error_Empty), "widget nul, 400 et non 500");
                Assert.That(DashboardLayouts.Validate(_Infra, 3), Does.Contain("4 widgets : 3 au plus"));
                Assert.That(DashboardLayouts.Validate([jobs with { Type = "inconnu" }], 30), Does.Contain("inconnu"));
                Assert.That(DashboardLayouts.Validate([jobs, jobs], 30), Does.Contain("en double"));
                Assert.That(DashboardLayouts.Validate([jobs with { Id = "" }], 30), Does.Contain("identifiant"));
                Assert.That(DashboardLayouts.Validate([_Infra[0] with { Size = WidgetSize.Small }], 30), Does.Contain("taille"));
                Assert.That(DashboardLayouts.Validate([jobs with { Settings = new Dictionary<string, string> { ["x"] = "1" } }], 30), Does.Contain("réglage « x »"));
                Assert.That(DashboardLayouts.Validate([jobs with { Settings = new Dictionary<string, string> { [DashboardCatalog.CountKey] = "500" } }], 30),
                    Does.Contain("entre 3 et 30"));
                Assert.That(DashboardLayouts.Validate([jobs with { Settings = new Dictionary<string, string> { [DashboardCatalog.CountKey] = "-4" } }], 30),
                    Is.Not.Null);
                Assert.That(DashboardLayouts.Validate(
                    [new WidgetPlacement { Id = "t", Type = DashboardCatalog.LaboTrend, Settings = new Dictionary<string, string> { [DashboardCatalog.PeriodKey] = "45" } }],
                    30), Does.Contain("valeur invalide"));
                Assert.That(DashboardLayouts.Validate(
                    [_Infra[1] with { Settings = new Dictionary<string, string> { [DashboardCatalog.DatacenterKey] = "dc<script>" } }], 30), Is.Not.Null);
            });
        }

        void RoleOf_WhenRolesDerivedFromTheRightsPage_ShouldMatchTheDefaultLayouts()
        {
            // Roles of a person who has these functions (and those they imply), as given by the Permissions page.
            static Func<string, bool> Derived(IEnumerable<string> functions)
            {
                var roles = FunctionCatalog.Expand(functions).Select(UserRoles.Of).ToHashSet(StringComparer.Ordinal);
                return roles.Contains;
            }

            Assert.Multiple(() =>
            {
                Assert.That(DashboardLayouts.RoleOf(Derived(FunctionCatalog.DefaultFunctions(Profiles.OperateurInfra))), Is.EqualTo(UserRoles.Proxmox));
                Assert.That(DashboardLayouts.RoleOf(Derived(FunctionCatalog.DefaultFunctions(Profiles.LectureInfra))), Is.EqualTo(UserRoles.Support));
                Assert.That(DashboardLayouts.RoleOf(Derived([Capabilities.VmSnapshots])), Is.EqualTo(UserRoles.Proxmox),
                    "rôle personnalisé : une écriture implique la lecture de l'infrastructure");
                Assert.That(DashboardLayouts.RoleOf(Derived([Capabilities.Infrastructure, Capabilities.Pilotage])), Is.EqualTo(UserRoles.Support),
                    "l'infrastructure passe avant la direction");
                Assert.That(DashboardLayouts.RoleOf(Derived([Capabilities.Infrastructure, Capabilities.Arming])), Is.EqualTo(UserRoles.Support),
                    "armer n'est pas une écriture en soi");
                Assert.That(DashboardLayouts.RoleOf(Derived(FunctionCatalog.DefaultFunctions(Profiles.Direction))), Is.EqualTo(UserRoles.WilcoPilotage));
                Assert.That(DashboardLayouts.RoleOf(Derived(FunctionCatalog.DefaultFunctions(Profiles.Developpeur))), Is.Null);
                Assert.That(DashboardLayouts.RoleOf(r => r is UserRoles.DevOps || Derived([Capabilities.VmPower])(r)), Is.EqualTo(UserRoles.DevOps));
            });
        }

        void Catalog_ShouldDeclareCoherentTypes()
        {
            Assert.Multiple(() =>
            {
                Assert.That(DashboardCatalog.All.Select(t => t.Type), Is.Unique);
                foreach (var type in DashboardCatalog.All)
                {
                    Assert.That(type.Sizes, Does.Contain(type.DefaultSize), type.Type);
                    Assert.That(type.Title, Is.Not.Empty, type.Type);
                    Assert.That(type.Description, Is.Not.Empty, type.Type);
                    // The PBS widgets read /api/pbs: they require PBS read access, like that route; the client ones, /api/clients.
                    Assert.That(type.Roles, Is.EqualTo(type.Type is DashboardCatalog.Pbs or DashboardCatalog.PbsRings ? UserRoles.ReadPbs
                        : type.Category switch
                        {
                            WidgetCategory.Direction => UserRoles.ReadPilotage,
                            WidgetCategory.Clients => UserRoles.UseClients,
                            _ => UserRoles.ReadInventory
                        }), type.Type);
                }
            });
        }

        void Allowed_ShouldDropWidgetsThePersonCannotSeeAndCountThem()
        {
            var mixed = DashboardLayouts.Add(DashboardLayouts.Add(_Infra, DashboardCatalog.Purchase), DashboardCatalog.Health)
                .Append(new WidgetPlacement { Id = "vieux", Type = "retire-d-une-version" }).ToList();

            var (direction, hiddenForDirection) = DashboardLayouts.Allowed(mixed, set => set.Split(',').Contains(UserRoles.WilcoPilotage));
            var (support, hiddenForSupport) = DashboardLayouts.Allowed(mixed, set => set.Split(',').Contains(UserRoles.Support));

            Assert.Multiple(() =>
            {
                Assert.That(direction.Select(w => w.Type), Is.EqualTo(new[] { DashboardCatalog.Purchase }));
                Assert.That(hiddenForDirection, Is.EqualTo(6));
                Assert.That(support.Select(w => w.Type), Does.Not.Contain(DashboardCatalog.Purchase).And.Contain(DashboardCatalog.Health));
                Assert.That(hiddenForSupport, Is.EqualTo(2));
            });
        }

        void BuiltIn_WhenInfrastructureRole_ShouldPlaceTheMapBesideWhatToHandleAndWhatIsRunning()
        {
            var layout = DashboardLayouts.BuiltIn(DashboardCatalog.Home, UserRoles.DevOps);

            Assert.Multiple(() =>
            {
                Assert.That(layout.Select(w => w.Type), Is.EqualTo(new[] { DashboardCatalog.DatacenterMap, DashboardCatalog.Health, DashboardCatalog.Ongoing }));
                Assert.That(layout.Select(w => w.Size), Is.EqualTo(new[] { WidgetSize.Large, WidgetSize.Small, WidgetSize.Small }),
                    "trois quarts pour la carte, le dernier quart pour les deux panneaux empilés à côté");
                Assert.That(layout.Select(w => DashboardCatalog.Columns(w.Size)).Sum(), Is.EqualTo(15), "la carte occupe deux rangées : 9 + 3, puis 3 dessous");
                foreach (var role in new[] { UserRoles.Proxmox, UserRoles.Support })
                    Assert.That(DashboardLayouts.BuiltIn(DashboardCatalog.Home, role), Is.EqualTo(layout).Using<WidgetPlacement>(Same), role);
            });
        }

        void AllowedFor_WhenInfrastructureWithoutPbs_ShouldNotOfferThePbsWidget()
        {
            // The widget reads /api/pbs, which requires "See the PBS servers" (granted on "all" only).
            var infraOnly = DashboardCatalog.AllowedFor(set => set.Split(',').Contains(UserRoles.Of(Capabilities.Infrastructure)));
            var withPbs = DashboardCatalog.AllowedFor(set => set.Split(',').Any(r => r == UserRoles.Of(Capabilities.Infrastructure) || r == UserRoles.Of(Capabilities.Pbs)));

            Assert.Multiple(() =>
            {
                Assert.That(infraOnly.Select(t => t.Type), Does.Not.Contain(DashboardCatalog.Pbs).And.Contain(DashboardCatalog.Gauges));
                Assert.That(withPbs.Select(t => t.Type), Does.Contain(DashboardCatalog.Pbs));
                Assert.That(DashboardCatalog.AllowedFor(set => set.Split(',').Contains(UserRoles.Support)).Select(t => t.Type), Does.Contain(DashboardCatalog.Pbs),
                    "le rôle de base Support lit les PBS");
            });
        }

        void MoveOnto_ShouldTakeThePlaceOfTheTarget()
        {
            Assert.Multiple(() =>
            {
                // Towards the end: after the target; towards the start: before it.
                Assert.That(Ids(DashboardLayouts.MoveOnto(_Infra, DashboardCatalog.Gauges, DashboardCatalog.GuestsByState)),
                    Is.EqualTo(new[] { DashboardCatalog.NodeLoad, DashboardCatalog.GuestsByState, DashboardCatalog.Gauges, DashboardCatalog.GuestsSpread }));
                Assert.That(Ids(DashboardLayouts.MoveOnto(_Infra, DashboardCatalog.GuestsSpread, DashboardCatalog.NodeLoad)),
                    Is.EqualTo(new[] { DashboardCatalog.Gauges, DashboardCatalog.GuestsSpread, DashboardCatalog.NodeLoad, DashboardCatalog.GuestsByState }));
                Assert.That(DashboardLayouts.MoveOnto(_Infra, DashboardCatalog.Gauges, "inconnu"), Is.SameAs(_Infra));
            });
        }

        void Configure_ShouldSetAValueAndForgetItWhenBackToTheDefault()
        {
            var set = DashboardLayouts.Configure(_Infra, DashboardCatalog.NodeLoad, DashboardCatalog.DatacenterKey, "dc1");
            var back = DashboardLayouts.Configure(set, DashboardCatalog.NodeLoad, DashboardCatalog.DatacenterKey, "");
            var unknown = DashboardLayouts.Configure(_Infra, DashboardCatalog.NodeLoad, "couleur", "rouge");

            Assert.Multiple(() =>
            {
                Assert.That(set.Single(w => w.Id == DashboardCatalog.NodeLoad).Settings[DashboardCatalog.DatacenterKey], Is.EqualTo("dc1"));
                Assert.That(back.Single(w => w.Id == DashboardCatalog.NodeLoad).Settings, Is.Empty);
                Assert.That(unknown.Single(w => w.Id == DashboardCatalog.NodeLoad).Settings, Is.Empty, "réglage non déclaré par le type");
            });
        }

        void BuiltIn_WhenInfrastructureRoleWithoutPbs_ShouldKeepEveryWidget()
        {
            // Infrastructure read only (derived role, without "See the PBS servers"): the card stays, without its PBS banner.
            var layout = DashboardLayouts.BuiltIn(DashboardCatalog.Home, UserRoles.Support);
            var (kept, dropped) = DashboardLayouts.Allowed(layout, set => set.Split(',').Contains(UserRoles.Of(Capabilities.Infrastructure)));

            Assert.Multiple(() =>
            {
                Assert.That(dropped, Is.Zero);
                Assert.That(kept, Has.Count.EqualTo(layout.Count));
            });
        }

        void Add_WhenTypeAlreadyPresent_ShouldAppendWithAFreshIdAndTheDefaultSize()
        {
            var once = DashboardLayouts.Add([], DashboardCatalog.Jobs);
            var twice = DashboardLayouts.Add(once, DashboardCatalog.Jobs);
            var thrice = DashboardLayouts.Add(twice, DashboardCatalog.Jobs);

            Assert.Multiple(() =>
            {
                Assert.That(Ids(thrice), Is.EqualTo(new[] { "jobs", "jobs-2", "jobs-3" }));
                Assert.That(thrice.Select(w => w.Size), Has.All.EqualTo(DashboardCatalog.Find(DashboardCatalog.Jobs)!.DefaultSize));
            });
        }

        void Resize_WhenSizeAllowed_ShouldApplyItElseKeepTheOldOne()
        {
            var medium = DashboardLayouts.Resize(_Infra, DashboardCatalog.NodeLoad, WidgetSize.Medium);
            // Gauges do not go small (five gauges).
            var refused = DashboardLayouts.Resize(_Infra, DashboardCatalog.Gauges, WidgetSize.Small);

            Assert.Multiple(() =>
            {
                Assert.That(medium.Single(w => w.Id == DashboardCatalog.NodeLoad).Size, Is.EqualTo(WidgetSize.Medium));
                Assert.That(refused.Single(w => w.Id == DashboardCatalog.Gauges).Size, Is.EqualTo(WidgetSize.Full));
            });
        }

        void RoleOf_WhenSeveralRoles_ShouldPreferTheInfrastructureOverTheDirection()
        {
            Assert.Multiple(() =>
            {
                Assert.That(DashboardLayouts.RoleOf(r => r is UserRoles.Proxmox or UserRoles.WilcoPilotage), Is.EqualTo(UserRoles.Proxmox));
                Assert.That(DashboardLayouts.RoleOf(r => r is UserRoles.IT or UserRoles.DevOps), Is.EqualTo(UserRoles.DevOps), "IT a toujours DevOps (Admin infra)");
                Assert.That(DashboardLayouts.RoleOf(r => r == UserRoles.WilcoPilotage), Is.EqualTo(UserRoles.WilcoPilotage));
                Assert.That(DashboardLayouts.RoleOf(r => r == UserRoles.WilcoLabo), Is.Null);
            });
        }

        void MoveBy_ShouldShiftOneStepAndStayWithinBounds()
        {
            Assert.Multiple(() =>
            {
                Assert.That(Ids(DashboardLayouts.MoveBy(_Infra, DashboardCatalog.NodeLoad, -1)).First(), Is.EqualTo(DashboardCatalog.NodeLoad));
                Assert.That(Ids(DashboardLayouts.MoveBy(_Infra, DashboardCatalog.Gauges, -1)), Is.EqualTo(Ids(_Infra)), "déjà en tête");
                Assert.That(Ids(DashboardLayouts.MoveBy(_Infra, DashboardCatalog.GuestsSpread, 1)), Is.EqualTo(Ids(_Infra)), "déjà en fin");
                Assert.That(Ids(DashboardLayouts.MoveBy(_Infra, DashboardCatalog.Gauges, 1)).Skip(1).First(), Is.EqualTo(DashboardCatalog.Gauges));
            });
        }

        void BuiltIn_WhenDirection_ShouldOnlyHoldPilotageWidgets()
        {
            var layout = DashboardLayouts.BuiltIn(DashboardCatalog.Home, UserRoles.WilcoPilotage);

            Assert.Multiple(() =>
            {
                Assert.That(layout, Is.Not.Empty);
                Assert.That(layout.Select(w => DashboardCatalog.Find(w.Type)!.Category), Has.All.EqualTo(WidgetCategory.Direction));
                Assert.That(layout.Select(w => w.Type), Does.Contain(DashboardCatalog.Purchase).And.Contain(DashboardCatalog.LaboTeams));
            });
        }

        void AllowedFor_WhenDirectionOnly_ShouldOfferNoInfrastructureWidget()
        {
            var types = DashboardCatalog.AllowedFor(set => set.Split(',').Contains(UserRoles.WilcoPilotage));

            Assert.Multiple(() =>
            {
                Assert.That(types, Is.Not.Empty);
                Assert.That(types.Select(t => t.Category), Has.All.EqualTo(WidgetCategory.Direction));
                Assert.That(DashboardCatalog.AllowedFor(Admin), Has.Count.EqualTo(DashboardCatalog.All.Count));
            });
        }

        void BuiltIn_WhenUnknownBoardOrNoRole_ShouldBeEmpty()
        {
            Assert.Multiple(() =>
            {
                Assert.That(DashboardLayouts.BuiltIn("autre", UserRoles.DevOps), Is.Empty);
                Assert.That(DashboardLayouts.BuiltIn(DashboardCatalog.Home, null), Is.Empty);
            });
        }

        void Validate_WhenLayoutIsSound_ShouldAcceptIt()
        {
            var layout = DashboardLayouts.Configure(DashboardLayouts.Add(_Infra, DashboardCatalog.Jobs), "jobs", DashboardCatalog.CountKey, "12");
            layout = DashboardLayouts.Configure(layout, DashboardCatalog.NodeLoad, DashboardCatalog.DatacenterKey, DashboardCatalog.AllDatacenters);

            Assert.That(DashboardLayouts.Validate(layout, 30), Is.Null);
        }

        void BuiltIn_ShouldPassItsOwnValidation()
        {
            foreach (var role in DashboardLayouts.Roles)
                Assert.That(DashboardLayouts.Validate(DashboardLayouts.BuiltIn(DashboardCatalog.Home, role), 30), Is.Null, role);
        }

        void Remove_ShouldDropOnlyThatWidget() =>
            Assert.That(Ids(DashboardLayouts.Remove(_Infra, DashboardCatalog.NodeLoad)),
                Is.EqualTo(new[] { DashboardCatalog.Gauges, DashboardCatalog.GuestsByState, DashboardCatalog.GuestsSpread }));

        void Add_WhenTypeUnknown_ShouldLeaveTheLayoutUnchanged() =>
            Assert.That(DashboardLayouts.Add(_Infra, "inconnu"), Is.SameAs(_Infra));
    }

    [Test]
    public void Configure_WhenIntegerOutOfRange_ShouldClamp()
    {
        IReadOnlyList<WidgetPlacement> layout = [new() { Id = "o", Type = DashboardCatalog.Ongoing, Size = WidgetSize.Medium }];
        var hours = DashboardCatalog.Find(DashboardCatalog.Ongoing)!.Setting(DashboardCatalog.HoursKey)!;

        string? Stored(string value) => DashboardLayouts.Configure(layout, "o", DashboardCatalog.HoursKey, value)[0].Settings.GetValueOrDefault(DashboardCatalog.HoursKey);

        Assert.Multiple(() =>
        {
            Assert.That(Stored("2147483647"), Is.EqualTo(hours.Max.ToString(System.Globalization.CultureInfo.InvariantCulture)), "une valeur énorme est ramenée au maximum du réglage");
            Assert.That(Stored("99999999999999999999"), Is.EqualTo(hours.Max.ToString(System.Globalization.CultureInfo.InvariantCulture)), "même hors des entiers");
            Assert.That(Stored("0"), Is.EqualTo(hours.Min.ToString(System.Globalization.CultureInfo.InvariantCulture)), "sous le minimum : le minimum");
            Assert.That(Stored("48"), Is.EqualTo("48"), "une valeur dans l'intervalle ne change pas");
            Assert.That(Stored(hours.Default), Is.Null, "la valeur par défaut retire toujours le réglage");
        });
    }

    /// <summary>Same widget: identifier, type, size and settings.</summary>
    private static bool Same(WidgetPlacement a, WidgetPlacement b) =>
        a.Id == b.Id && a.Type == b.Type && a.Size == b.Size && a.Settings.Count == b.Settings.Count
        && a.Settings.All(s => b.Settings.TryGetValue(s.Key, out var v) && v == s.Value);
}
