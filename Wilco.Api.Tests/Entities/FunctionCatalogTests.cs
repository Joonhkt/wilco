using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Entities.Resources;
using Entities.Validation;

namespace Wilco.Api.Tests.Entities;

/// <summary>Catalog of functions and built-in roles: consistency, implications, scopes.</summary>
[TestFixture]
public sealed class FunctionCatalogTests
{
    [Test]
    public void FrenchLabels_WhenFunctionsAreGiven_ShouldReturnTheLabelsOfTheRightsScreenNotTheKeys()
    {
        Assert.Multiple(() =>
        {
            Assert.That(FunctionCatalog.FrenchLabels([Capabilities.VmPower, "Inconnue"]), Is.EqualTo(FunctionCatalog.Find(Capabilities.VmPower)!.Label + ", Inconnue"));
            Assert.That(FunctionCatalog.FrenchLabels([Capabilities.VmPower]), Does.Not.Contain("VmPower"));
            Assert.That(FunctionCatalog.FrenchLabels([]), Is.EqualTo("aucune"));
        });
    }

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("All_ShouldDescribeEachFunctionWithAllScopeAndADistinctRole", All_ShouldDescribeEachFunctionWithAllScopeAndADistinctRole),
            ("BuiltInRoles_WhenOperatorInfra_ShouldOperateVmsWithoutDeletionNorAdministration", BuiltInRoles_WhenOperatorInfra_ShouldOperateVmsWithoutDeletionNorAdministration),
            ("Implies_ShouldNameKnownFunctionsValidOnEveryScopeOfTheImplyingOne", Implies_ShouldNameKnownFunctionsValidOnEveryScopeOfTheImplyingOne),
            ("ScopesOf_ShouldGiveTheScopesWhereARoleGivesSomething", ScopesOf_ShouldGiveTheScopesWhereARoleGivesSomething),
            ("BuiltInRoles_ShouldMatchProfilesWithKnownFunctions", BuiltInRoles_ShouldMatchProfilesWithKnownFunctions),
            ("Expand_WhenOnlyApprovingLaboExtensions_ShouldOpenTheLaboSpaceWithoutItsAdministration", Expand_WhenOnlyApprovingLaboExtensions_ShouldOpenTheLaboSpaceWithoutItsAdministration),
            ("SpacesOf_ShouldOpenTheSpacesOfTheFunctions", SpacesOf_ShouldOpenTheSpacesOfTheFunctions),
            ("Expand_WhenVmOperation_ShouldAddReadAndArming", Expand_WhenVmOperation_ShouldAddReadAndArming),
            ("Expand_WhenChainedImplications_ShouldFollowThemAndIgnoreUnknownFunctions", Expand_WhenChainedImplications_ShouldFollowThemAndIgnoreUnknownFunctions),
            ("All_ShouldListEveryCapabilityOnceInTheSameOrder", All_ShouldListEveryCapabilityOnceInTheSameOrder),
            ("BuiltInRoles_WhenOperatorInfra_ShouldCountSevenFunctionsWithArmingGivenByDefault", BuiltInRoles_WhenOperatorInfra_ShouldCountSevenFunctionsWithArmingGivenByDefault));

        // "Infra operator · 7 functions" with 6 ticked; the counter says "1 of them by default" (arming, greyed box).
        void BuiltInRoles_WhenOperatorInfra_ShouldCountSevenFunctionsWithArmingGivenByDefault()
        {
            var functions = FunctionCatalog.BuiltIn(Profiles.OperateurInfra)!.Functions.ToList();

            Assert.Multiple(() =>
            {
                Assert.That(functions, Has.Count.EqualTo(6));
                Assert.That(FunctionCatalog.Expand(functions), Has.Count.EqualTo(7));
                Assert.That(FunctionCatalog.ImpliedBy(functions), Is.EqualTo(new[] { Capabilities.Arming }));
            });
        }

        void All_ShouldDescribeEachFunctionWithAllScopeAndADistinctRole()
        {
            Assert.Multiple(() =>
            {
                foreach (var function in FunctionCatalog.All)
                {
                    Assert.That(function.Label, Is.Not.Empty, function.Id);
                    Assert.That(function.Description, Has.Length.GreaterThan(20), function.Id);
                    Assert.That(function.Scopes, Does.Contain(ScopeType.All), function.Id);
                    Assert.That(function.Role, Does.StartWith(UserRoles.FunctionPrefix), function.Id);
                }

                Assert.That(FunctionCatalog.All.Select(f => f.Role), Is.Unique);
                Assert.That(FunctionCatalog.All.Select(f => f.Label), Is.Unique);
            });
        }

        void BuiltInRoles_WhenOperatorInfra_ShouldOperateVmsWithoutDeletionNorAdministration()
        {
            var functions = FunctionCatalog.Expand(FunctionCatalog.DefaultFunctions(Profiles.OperateurInfra));

            Assert.Multiple(() =>
            {
                Assert.That(functions, Is.SupersetOf(new[]
                {
                    Capabilities.Infrastructure, Capabilities.VmPower, Capabilities.VmConsole, Capabilities.VmSnapshots, Capabilities.VmBackups, Capabilities.Arming
                }));
                Assert.That(functions, Has.None.AnyOf(Capabilities.VmSnapshotsDelete, Capabilities.Datacenters, Capabilities.RightsManage, Capabilities.Tools));
                Assert.That(FunctionCatalog.Expand(FunctionCatalog.DefaultFunctions(Profiles.LectureInfra)),
                    Is.EqualTo(new[] { Capabilities.Infrastructure, Capabilities.Pbs }));
            });
        }

        void Implies_ShouldNameKnownFunctionsValidOnEveryScopeOfTheImplyingOne()
        {
            Assert.Multiple(() =>
            {
                foreach (var function in FunctionCatalog.All)
                {
                    foreach (var implied in function.Implies)
                    {
                        Assert.That(FunctionCatalog.IsKnown(implied), Is.True, $"{function.Id} → {implied}");
                        Assert.That(function.Scopes.All(s => FunctionCatalog.ValidOn(implied, s)), Is.True, $"{function.Id} → {implied}");
                    }
                }
            });
        }

        void ScopesOf_ShouldGiveTheScopesWhereARoleGivesSomething()
        {
            Assert.Multiple(() =>
            {
                Assert.That(FunctionCatalog.ScopesOf(FunctionCatalog.DefaultFunctions(Profiles.Developpeur)),
                    Is.EqualTo(new[] { ScopeType.All, ScopeType.Labo, ScopeType.Group }), "le labo s'ouvre aussi par un environnement membre d'un groupe");
                Assert.That(FunctionCatalog.ScopesOf(FunctionCatalog.DefaultFunctions(Profiles.OperateurInfra)),
                    Is.EquivalentTo(new[] { ScopeType.All, ScopeType.Datacenter, ScopeType.Vm, ScopeType.Pool, ScopeType.Group }));
                Assert.That(FunctionCatalog.ScopesOf([Capabilities.Pilotage]), Is.EqualTo(new[] { ScopeType.All }));
            });
        }

        void BuiltInRoles_ShouldMatchProfilesWithKnownFunctions()
        {
            Assert.Multiple(() =>
            {
                Assert.That(FunctionCatalog.BuiltInRoles.Select(r => r.Id), Is.EqualTo(Profiles.All));
                Assert.That(FunctionCatalog.BuiltInRoles.SelectMany(r => r.Functions).All(FunctionCatalog.IsKnown), Is.True);
                Assert.That(FunctionCatalog.BuiltInRoles.Where(r => r.Locked).Select(r => r.Id), Is.EqualTo(new[] { Profiles.AdminInfra, Profiles.Bloque }));
                Assert.That(FunctionCatalog.DefaultFunctions(Profiles.AdminInfra), Is.EqualTo(Capabilities.All));
            });
        }

        void Expand_WhenOnlyApprovingLaboExtensions_ShouldOpenTheLaboSpaceWithoutItsAdministration()
        {
            // "Grant extensions" alone: the Lab area (where the requests are) opens, without the lab settings or the infrastructure.
            var expanded = FunctionCatalog.Expand([Capabilities.LaboExtensions]);

            Assert.Multiple(() =>
            {
                Assert.That(expanded, Is.EquivalentTo(new[] { Capabilities.LaboUse, Capabilities.LaboExtensions }));
                Assert.That(FunctionCatalog.SpacesOf([Capabilities.LaboExtensions]), Is.EqualTo(new[] { Spaces.Labo }));
            });
        }

        void SpacesOf_ShouldOpenTheSpacesOfTheFunctions()
        {
            Assert.Multiple(() =>
            {
                Assert.That(FunctionCatalog.SpacesOf([Capabilities.Pbs]), Is.EqualTo(new[] { Spaces.Infrastructure }));
                Assert.That(FunctionCatalog.SpacesOf([Capabilities.ClientsAccess, Capabilities.LaboUse]), Is.EqualTo(new[] { Spaces.Labo, Spaces.Clients }));
                Assert.That(FunctionCatalog.SpacesOf([Capabilities.RightsManage]), Is.Empty);
            });
        }

        void Expand_WhenVmOperation_ShouldAddReadAndArming()
        {
            var expanded = FunctionCatalog.Expand([Capabilities.VmPower]);

            Assert.Multiple(() =>
            {
                Assert.That(expanded, Is.EqualTo(new[] { Capabilities.Infrastructure, Capabilities.VmPower, Capabilities.Arming }));
                Assert.That(FunctionCatalog.ImpliedBy([Capabilities.VmPower]), Is.EqualTo(new[] { Capabilities.Infrastructure, Capabilities.Arming }));
            });
        }

        void Expand_WhenChainedImplications_ShouldFollowThemAndIgnoreUnknownFunctions()
        {
            // Administer the lab → use the lab and grant extensions; an unknown (removed) function does not count.
            var expanded = FunctionCatalog.Expand([Capabilities.Administration, "FonctionRetiree"]);

            Assert.That(expanded, Is.EquivalentTo(new[] { Capabilities.LaboUse, Capabilities.Administration, Capabilities.LaboExtensions }));
        }

        void All_ShouldListEveryCapabilityOnceInTheSameOrder()
        {
            Assert.That(FunctionCatalog.All.Select(f => f.Id), Is.EqualTo(Capabilities.All));
        }
    }
}

/// <summary>Effective rights with custom roles and the pool scope.</summary>
[TestFixture]
public sealed class CustomRoleRulesTests
{
    private static readonly Dictionary<string, IReadOnlyList<string>> _Roles = new(StringComparer.Ordinal)
    {
        ["pool-operator"] = [Capabilities.VmPower, Capabilities.VmConsole],
        ["supervision"] = [Capabilities.Infrastructure],
        [Profiles.SupportClient] = [Capabilities.ClientsView]
    };

    private static AssignmentDto Assign(string role, ScopeType scope = ScopeType.All, string? id = null) =>
        new() { PrincipalId = "user:1", Profile = role, ScopeType = scope, ScopeId = id };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Grants_WhenCustomRoleOnPool_ShouldGiveItsFunctionsAndImplicationsOnThatPool", Grants_WhenCustomRoleOnPool_ShouldGiveItsFunctionsAndImplicationsOnThatPool),
            ("AllowsGuest_WhenDatacenterScope_ShouldCoverItsPoolsAndVms", AllowsGuest_WhenDatacenterScope_ShouldCoverItsPoolsAndVms),
            ("Grants_WhenBuiltInRoleModified_ShouldUseTheStoredFunctionsButAdminInfraKeepsEverything", Grants_WhenBuiltInRoleModified_ShouldUseTheStoredFunctionsButAdminInfraKeepsEverything),
            ("AllowsGuest_WhenVmScope_ShouldCoverThatVmOnly", AllowsGuest_WhenVmScope_ShouldCoverThatVmOnly),
            ("RolesOf_WhenEveryFunctionOnAllButFromSeveralRoles_ShouldStillDeriveDevOps", RolesOf_WhenEveryFunctionOnAllButFromSeveralRoles_ShouldStillDeriveDevOps),
            ("""AllowsGuest_WhenPoolScope_ShouldCoverOnlyItsVms ("dc1", 5000, "acme", true)""", () => AllowsGuest_WhenPoolScope_ShouldCoverOnlyItsVms("dc1", 5000, "acme", true)),
            ("""AllowsGuest_WhenPoolScope_ShouldCoverOnlyItsVms ("dc1", 5010, "boreal", false)""", () => AllowsGuest_WhenPoolScope_ShouldCoverOnlyItsVms("dc1", 5010, "boreal", false)),
            ("""AllowsGuest_WhenPoolScope_ShouldCoverOnlyItsVms ("dc1", 5100, null, false)""", () => AllowsGuest_WhenPoolScope_ShouldCoverOnlyItsVms("dc1", 5100, null, false)),
            ("""AllowsGuest_WhenPoolScope_ShouldCoverOnlyItsVms ("dc2", 5000, "acme", false)""", () => AllowsGuest_WhenPoolScope_ShouldCoverOnlyItsVms("dc2", 5000, "acme", false)),
            ("Grants_WhenRoleIsUnknown_ShouldGiveNothing", Grants_WhenRoleIsUnknown_ShouldGiveNothing),
            ("""DatacenterOf_ShouldReadTheDatacenterOfAScope (ScopeType.Pool, "dc1/acme", "dc1")""", () => DatacenterOf_ShouldReadTheDatacenterOfAScope(ScopeType.Pool, "dc1/acme", "dc1")),
            ("""DatacenterOf_ShouldReadTheDatacenterOfAScope (ScopeType.Vm, "dc1/105", "dc1")""", () => DatacenterOf_ShouldReadTheDatacenterOfAScope(ScopeType.Vm, "dc1/105", "dc1")),
            ("""DatacenterOf_ShouldReadTheDatacenterOfAScope (ScopeType.Datacenter, "dc1", "dc1")""", () => DatacenterOf_ShouldReadTheDatacenterOfAScope(ScopeType.Datacenter, "dc1", "dc1")),
            ("""DatacenterOf_ShouldReadTheDatacenterOfAScope (ScopeType.Client, "tlf", null)""", () => DatacenterOf_ShouldReadTheDatacenterOfAScope(ScopeType.Client, "tlf", null)),
            ("""DatacenterOf_ShouldReadTheDatacenterOfAScope (ScopeType.Pool, "sansbarre", null)""", () => DatacenterOf_ShouldReadTheDatacenterOfAScope(ScopeType.Pool, "sansbarre", null)));

        void Grants_WhenCustomRoleOnPool_ShouldGiveItsFunctionsAndImplicationsOnThatPool()
        {
            var grants = AccessRules.Grants([Assign("pool-operator", ScopeType.Pool, "dc1/acme")], _Roles);

            Assert.Multiple(() =>
            {
                Assert.That(grants.Select(g => g.Capability),
                    Is.EqualTo(new[] { Capabilities.Infrastructure, Capabilities.VmPower, Capabilities.VmConsole, Capabilities.Arming }));
                Assert.That(grants.All(g => g is { ScopeType: ScopeType.Pool, ScopeId: "dc1/acme" }), Is.True);
                Assert.That(AccessRules.SpacesOf(grants), Is.EqualTo(new[] { Spaces.Infrastructure }));
                Assert.That(AccessRules.RolesOf(grants), Is.EquivalentTo(new[]
                {
                    UserRoles.Of(Capabilities.Infrastructure), UserRoles.Of(Capabilities.VmPower), UserRoles.Of(Capabilities.VmConsole),
                    UserRoles.Of(Capabilities.Arming)
                }));
            });
        }

        void AllowsGuest_WhenDatacenterScope_ShouldCoverItsPoolsAndVms()
        {
            var grants = AccessRules.Grants([Assign("supervision", ScopeType.Datacenter, "dc1")], _Roles);

            Assert.Multiple(() =>
            {
                Assert.That(AccessRules.AllowsGuest(grants, Capabilities.Infrastructure, "dc1", 5000, "acme"), Is.True);
                Assert.That(AccessRules.AllowsGuest(grants, Capabilities.Infrastructure, "dc1", 105, null), Is.True);
                Assert.That(AccessRules.Allows(grants, Capabilities.Infrastructure, ScopeType.Pool, "dc1/acme", "dc1"), Is.True);
                Assert.That(AccessRules.AllowsGuest(grants, Capabilities.Infrastructure, "dc2", 105, null), Is.False);
                Assert.That(AccessRules.AllowsGuest(grants, Capabilities.VmPower, "dc1", 105, null), Is.False, "une lecture ne donne pas d'opération");
            });
        }

        void Grants_WhenBuiltInRoleModified_ShouldUseTheStoredFunctionsButAdminInfraKeepsEverything()
        {
            var grants = AccessRules.Grants([Assign(Profiles.SupportClient)], _Roles);
            var admin = AccessRules.Grants([Assign(Profiles.AdminInfra)], new Dictionary<string, IReadOnlyList<string>> { [Profiles.AdminInfra] = [] });

            Assert.Multiple(() =>
            {
                Assert.That(grants.Select(g => g.Capability), Is.EqualTo(new[] { Capabilities.ClientsView }));
                Assert.That(admin.Select(g => g.Capability), Is.EquivalentTo(Capabilities.All));
                Assert.That(AccessRules.RolesOf(admin)[0], Is.EqualTo(UserRoles.DevOps));
            });
        }

        void AllowsGuest_WhenVmScope_ShouldCoverThatVmOnly()
        {
            var grants = AccessRules.Grants([Assign("pool-operator", ScopeType.Vm, "dc1/105")], _Roles);

            Assert.Multiple(() =>
            {
                Assert.That(AccessRules.AllowsGuest(grants, Capabilities.VmPower, "dc1", 105, "acme"), Is.True);
                Assert.That(AccessRules.AllowsGuest(grants, Capabilities.VmPower, "dc1", 106, "acme"), Is.False);
                Assert.That(AccessRules.FunctionsOnGuest(grants, "dc1", 105, null),
                    Is.EqualTo(new[] { Capabilities.Infrastructure, Capabilities.VmPower, Capabilities.VmConsole, Capabilities.Arming }));
            });
        }

        void RolesOf_WhenEveryFunctionOnAllButFromSeveralRoles_ShouldStillDeriveDevOps()
        {
            var roles = new Dictionary<string, IReadOnlyList<string>>
            {
                ["half"] = [.. Capabilities.All.Take(10)], ["rest"] = [.. Capabilities.All.Skip(10)]
            };

            var grants = AccessRules.Grants([Assign("half"), Assign("rest")], roles);

            Assert.That(AccessRules.RolesOf(grants), Does.Contain(UserRoles.DevOps));
        }

        void AllowsGuest_WhenPoolScope_ShouldCoverOnlyItsVms(string datacenter, int vmId, string? pool, bool expected)
        {
            var grants = AccessRules.Grants([Assign("pool-operator", ScopeType.Pool, "dc1/acme")], _Roles);

            Assert.That(AccessRules.AllowsGuest(grants, Capabilities.VmPower, datacenter, vmId, pool), Is.EqualTo(expected));
        }

        void Grants_WhenRoleIsUnknown_ShouldGiveNothing()
        {
            Assert.That(AccessRules.Grants([Assign("supprime")], _Roles), Is.Empty);
        }

        void DatacenterOf_ShouldReadTheDatacenterOfAScope(ScopeType type, string id, string? expected) =>
            Assert.That(AccessRules.DatacenterOf(type, id), Is.EqualTo(expected));
    }
}

/// <summary>Scope of a function: list filters and checks.</summary>
[TestFixture]
public sealed class AccessScopeTests
{
    private static IReadOnlyList<AccessGrant> Grants(params (ScopeType Type, string? Id)[] scopes) =>
        [.. scopes.Select(s => new AccessGrant(Capabilities.Infrastructure, s.Type, s.Id, null))];

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Scope_WhenDatacenterAndPoolOfAnother_ShouldTellWholeFromPartial", Scope_WhenDatacenterAndPoolOfAnother_ShouldTellWholeFromPartial),
            ("Of_WhenOtherFunction_ShouldBeEmpty", Of_WhenOtherFunction_ShouldBeEmpty),
            ("Of_WhenFunctionOnAll_ShouldBeEverything", Of_WhenFunctionOnAll_ShouldBeEverything),
            ("Filter_ShouldKeepTheGuestsOfThePerimeter", Filter_ShouldKeepTheGuestsOfThePerimeter));

        void Scope_WhenDatacenterAndPoolOfAnother_ShouldTellWholeFromPartial()
        {
            var scope = AccessScope.Of(Grants((ScopeType.Datacenter, "dc1"), (ScopeType.Pool, "dc2/acme"), (ScopeType.Vm, "dc3/105")),
                Capabilities.Infrastructure);

            Assert.Multiple(() =>
            {
                Assert.That(scope.CoversDatacenter("dc1"), Is.True);
                Assert.That(scope.CoversDatacenter("dc2"), Is.False, "un pool ne donne pas le datacenter entier");
                Assert.That(scope.TouchesDatacenter("dc2"), Is.True);
                Assert.That(scope.TouchesDatacenter("dc3"), Is.True);
                Assert.That(scope.TouchesDatacenter("dc4"), Is.False);
                Assert.That(scope.CoversGuest("dc3", 105, null), Is.True);
                Assert.That(scope.CoversGuest("dc3", 106, null), Is.False);
                Assert.That(scope.Datacenters, Is.EquivalentTo(new[] { "dc1", "dc2", "dc3" }));
                Assert.That(scope.WholeDatacenters, Is.EqualTo(new[] { "dc1" }));
            });
        }

        void Of_WhenOtherFunction_ShouldBeEmpty()
        {
            var scope = AccessScope.Of(Grants((ScopeType.All, null)), Capabilities.VmPower);

            Assert.Multiple(() =>
            {
                Assert.That(scope.IsEmpty, Is.True);
                Assert.That(scope.TouchesDatacenter("dc1"), Is.False);
                Assert.That(AccessScope.Nothing.IsEmpty, Is.True);
                Assert.That(AccessScope.Everything.IsEverything, Is.True);
            });
        }

        void Of_WhenFunctionOnAll_ShouldBeEverything()
        {
            var scope = AccessScope.Of(Grants((ScopeType.All, null), (ScopeType.Datacenter, "dc1")), Capabilities.Infrastructure);

            Assert.Multiple(() =>
            {
                Assert.That(scope.IsEverything, Is.True);
                Assert.That(scope.CoversDatacenter("autre"), Is.True);
                Assert.That(scope.CoversGuest("autre", 1, null), Is.True);
            });
        }

        void Filter_ShouldKeepTheGuestsOfThePerimeter()
        {
            var scope = AccessScope.Of(Grants((ScopeType.Pool, "dc2/acme")), Capabilities.Infrastructure);
            GuestSummary Guest(string dc, int id, string? pool) => new()
            {
                DatacenterId = dc, DatacenterName = dc, VmId = id, Name = $"vm{id}", Node = "n1", Status = "running", Pool = pool
            };

            var kept = scope.Filter([Guest("dc2", 5000, "acme"), Guest("dc2", 5010, "boreal"), Guest("dc1", 5001, "acme")]);

            Assert.That(kept.Select(g => g.VmId), Is.EqualTo(new[] { 5000 }));
        }
    }

    [Test]
    public void CoversPool_WhenTheGrantIsOnAVmOnly_ShouldNotCoverAnyPool()
    {
        var vmOnly = AccessScope.Of(Grants((ScopeType.Vm, "dc1/150")), Capabilities.Infrastructure);
        var pool = AccessScope.Of(Grants((ScopeType.Pool, "dc1/acme")), Capabilities.Infrastructure);
        var datacenter = AccessScope.Of(Grants((ScopeType.Datacenter, "dc1")), Capabilities.Infrastructure);

        Assert.Multiple(() =>
        {
            Assert.That(vmOnly.CoversPool("dc1", "acme"), Is.False, "droit sur la VM seule");
            Assert.That(pool.CoversPool("dc1", "acme"), Is.True);
            Assert.That(pool.CoversPool("dc1", "boreal"), Is.False, "pool d'un autre client");
            Assert.That(datacenter.CoversPool("dc1", "boreal"), Is.True);
            Assert.That(AccessScope.Everything.CoversPool("dc2", "x"), Is.True);
        });
    }
}

/// <summary>Validation of roles and assignments (pool, VM, scope compatibility).</summary>
[TestFixture]
public sealed class RoleValidatorTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("RoleName_WhenEnglishAndBuiltInRoleKeepsItsName_ShouldShowTheCatalogName", RoleName_WhenEnglishAndBuiltInRoleKeepsItsName_ShouldShowTheCatalogName),
            ("Assignment_WhenTheScopeIsAnOldDirectOne_ShouldBeRefused", Assignment_WhenTheScopeIsAnOldDirectOne_ShouldBeRefused),
            ("BuiltIn_WhenBlocked_ShouldBeLockedWithoutFunction", BuiltIn_WhenBlocked_ShouldBeLockedWithoutFunction),
            ("Assignment_WhenRoleGivesNothingOnScope_ShouldSayWhichScopesFit", Assignment_WhenRoleGivesNothingOnScope_ShouldSayWhichScopesFit),
            ("Role_WhenNoOrUnknownFunction_ShouldRefuse", Role_WhenNoOrUnknownFunction_ShouldRefuse),
            ("Assignment_WhenBlocked_ShouldOnlyAcceptEverything (ScopeType.All, null, true)", () => Assignment_WhenBlocked_ShouldOnlyAcceptEverything(ScopeType.All, null, true)),
            ("""Assignment_WhenBlocked_ShouldOnlyAcceptEverything (ScopeType.Datacenter, "dc1", false)""", () => Assignment_WhenBlocked_ShouldOnlyAcceptEverything(ScopeType.Datacenter, "dc1", false)),
            ("Assignment_WhenBlocked_ShouldOnlyAcceptEverything (ScopeType.Labo, null, false)", () => Assignment_WhenBlocked_ShouldOnlyAcceptEverything(ScopeType.Labo, null, false)),
            ("Role_WhenValid_ShouldAccept", Role_WhenValid_ShouldAccept),
            ("""Role_WhenNameInvalid_ShouldRefuse ("x")""", () => Role_WhenNameInvalid_ShouldRefuse("x")),
            ("""Role_WhenNameInvalid_ShouldRefuse (" Opérateur")""", () => Role_WhenNameInvalid_ShouldRefuse(" Opérateur")));

        void RoleName_WhenEnglishAndBuiltInRoleKeepsItsName_ShouldShowTheCatalogName()
        {
            var culture = System.Globalization.CultureInfo.CurrentUICulture;
            try
            {
                System.Globalization.CultureInfo.CurrentUICulture = System.Globalization.CultureInfo.GetCultureInfo("en");
                var origin = FunctionCatalog.BuiltInOrigin(Profiles.Bloque)!;

                Assert.Multiple(() =>
                {
                    Assert.That(origin.Name, Is.EqualTo("Bloqué"), "la base garde le français");
                    Assert.That(FunctionCatalog.RoleName(Profiles.Bloque, "Bloqué"), Is.EqualTo("Blocked"));
                    Assert.That(FunctionCatalog.RoleDescription(Profiles.Bloque, origin.Description), Is.EqualTo(FunctionCatalog.BuiltIn(Profiles.Bloque)!.Description));
                    Assert.That(FunctionCatalog.RoleDescription(Profiles.Direction, "Pilotage seul"), Is.EqualTo("Pilotage seul"));
                    Assert.That(FunctionCatalog.RoleName("r1", "Supervision"), Is.EqualTo("Supervision"));
                });
            }
            finally
            {
                System.Globalization.CultureInfo.CurrentUICulture = culture;
            }
        }

        // PO: direct datacenter, pool or VM refused (an object group instead); "all", group, lab pass.
        void Assignment_WhenTheScopeIsAnOldDirectOne_ShouldBeRefused()
        {
            var fautes = new List<string>();
            foreach (var (scope, id, valid) in Assignment_WhenTheScopeIsAnOldDirectOne_ShouldBeRefusedCases)
            {
                try { Check(scope, id, valid); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({scope}, {id}, {valid}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(ScopeType scope, string? id, bool valid)
            {
                var request = new AssignmentRequest { PrincipalId = "u1", Profile = Profiles.OperateurInfra, ScopeType = scope, ScopeId = id };

                Assert.That(RightsValidator.Assignment(request), valid ? Is.Null : Is.EqualTo(Messages.Roles_Validation_LegacyScope));
            }
        }

        void BuiltIn_WhenBlocked_ShouldBeLockedWithoutFunction()
        {
            var blocked = FunctionCatalog.BuiltIn(Profiles.Bloque);

            Assert.Multiple(() =>
            {
                Assert.That(blocked, Is.Not.Null);
                Assert.That(blocked!.Functions, Is.Empty);
                Assert.That(blocked.Locked, Is.True);
                Assert.That(Profiles.IsLocked(Profiles.Bloque) && Profiles.IsLocked(Profiles.AdminInfra) && !Profiles.IsLocked(Profiles.Direction), Is.True);
            });
        }

        void Assignment_WhenRoleGivesNothingOnScope_ShouldSayWhichScopesFit()
        {
            var pilotage = new AssignmentRequest { PrincipalId = "u1", Profile = Profiles.Direction, ScopeType = ScopeType.Group, ScopeId = "g1" };
            var custom = new AssignmentRequest { PrincipalId = "u1", Profile = "r1", ScopeType = ScopeType.Labo };

            Assert.Multiple(() =>
            {
                Assert.That(RightsValidator.Assignment(pilotage), Does.Contain("tout"));
                Assert.That(RightsValidator.Assignment(custom, [Capabilities.VmPower], "Opérateur acme"), Does.Contain("Opérateur acme").And.Not.Contain("un pool"),
                    "jamais un ancien périmètre direct proposé");
                Assert.That(RightsValidator.Assignment(custom with { ScopeType = ScopeType.Group, ScopeId = "g1" }, [Capabilities.VmPower]), Is.Null);
                using (new CultureScope("en-US"))
                    Assert.That(RightsValidator.Assignment(custom, [Capabilities.VmPower], "Ops"), Does.Not.Contain(" ou ").And.Contain(" or "),
                        "refus en anglais sans mot français écrit en C#");
            });
        }

        void Role_WhenNoOrUnknownFunction_ShouldRefuse()
        {
            Assert.Multiple(() =>
            {
                Assert.That(RightsValidator.Role(new RoleUpsertRequest { Name = "Vide" }), Is.Not.Null);
                Assert.That(RightsValidator.Role(new RoleUpsertRequest { Name = "Inconnu", Functions = ["Teleporter"] }), Does.Contain("Teleporter"));
            });
        }

        void Assignment_WhenBlocked_ShouldOnlyAcceptEverything(ScopeType scope, string? id, bool valid)
        {
            var request = new AssignmentRequest { PrincipalId = "u1", Profile = Profiles.Bloque, ScopeType = scope, ScopeId = id };

            Assert.That(RightsValidator.Assignment(request, [], "Bloqué") is null, Is.EqualTo(valid));
        }

        void Role_WhenValid_ShouldAccept() =>
            Assert.That(RightsValidator.Role(new RoleUpsertRequest { Name = "Opérateur acme", Functions = [Capabilities.VmPower] }), Is.Null);

        void Role_WhenNameInvalid_ShouldRefuse(string name) =>
            Assert.That(RightsValidator.Role(new RoleUpsertRequest { Name = name, Functions = [Capabilities.VmPower] }), Does.StartWith("Le nom d'un rôle fait de 2 à 60 caractères"));
    }

    private static readonly (ScopeType scope, string? id, bool valid)[] Assignment_WhenTheScopeIsAnOldDirectOne_ShouldBeRefusedCases =
    [
        (ScopeType.Pool, "dc1/acme", false),
        (ScopeType.Vm, "dc1/105", false),
        (ScopeType.Datacenter, "dc1", false),
        (ScopeType.Group, "g1", true),
        (ScopeType.All, null, true),
    ];
}
