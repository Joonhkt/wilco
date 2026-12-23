using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Validation;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class AccessRulesTests
{
    /// <summary>The old "Proxmox" role does not give free-form commands in a VM (which arrived after it).</summary>
    [Test]
    public void FromLegacyRoles_WhenProxmox_ShouldNotGiveTheVmCommand() =>
        Assert.That(AccessRules.Grants(AccessRules.FromLegacyRoles("entra", [UserRoles.Proxmox])).Select(g => g.Capability), Does.Not.Contain(Capabilities.VmCommand));

    [Test]
    public void ManageProxmoxIdentities_WhenOnlyTheSettingsFunction_ShouldNotBeGranted() =>
        Assert.That(UserRoles.ManageProxmoxIdentities.Split(','), Is.EquivalentTo(UserRoles.ManageRights.Split(','))
            .And.Not.Contain(UserRoles.Of(Capabilities.SettingsManage)));

    private static AssignmentDto Assign(string profile, ScopeType scope = ScopeType.All, string? id = null, string? label = null) =>
        new() { PrincipalId = "p", Profile = profile, ScopeType = scope, ScopeId = id, ScopeLabel = label };

    /// <summary>"See the PBS servers" role on a group without a PBS: no right, but the function is held.</summary>
    [Test]
    public void HeldFunctions_WhenTheRoleIsOnAGroupWithoutAnObjectOfTheType_ShouldStillListTheFunction()
    {
        IReadOnlyDictionary<string, IReadOnlyList<string>> roles = new Dictionary<string, IReadOnlyList<string>> { ["voir-pbs"] = [Capabilities.Pbs] };
        var assignments = new[] { Assign("voir-pbs", ScopeType.Group, "g1") };
        var groups = new Dictionary<string, ObjectGroupDto> { ["g1"] = new() { Id = "g1", Name = "Vide" } };

        Assert.Multiple(() =>
        {
            Assert.That(AccessRules.Grants(assignments, roles, groups), Is.Empty);
            Assert.That(AccessRules.HeldFunctions(assignments, roles), Does.Contain(Capabilities.Pbs));
            Assert.That(AccessRules.HeldFunctions([.. assignments, Assign(Profiles.Bloque)], roles), Is.Empty);
        });
    }

    [Test]
    public void LaboProfiles_WhenRoleLimitedToDatacenter_ShouldIgnoreIt()
    {
        var roles = AccessRules.LaboProfiles([Assign(Profiles.Developpeur), Assign(Profiles.AdminInfra, ScopeType.Datacenter, "dc1"), Assign("lab", ScopeType.Labo)]);

        Assert.That(roles, Is.EquivalentTo(new[] { Profiles.Developpeur, "lab" }));
    }

    [Test]
    public void Grants_WhenAdminInfra_ShouldGiveEveryCapabilityOnAllAndDevOpsRole()
    {
        var grants = AccessRules.Grants([Assign(Profiles.AdminInfra)]);

        Assert.Multiple(() =>
        {
            Assert.That(grants.Select(g => g.Capability), Is.EquivalentTo(Capabilities.All));
            Assert.That(grants.All(g => g.ScopeType == ScopeType.All), Is.True);
            Assert.That(AccessRules.SpacesOf(grants.ToList()), Is.EqualTo(new[] { Spaces.Infrastructure, Spaces.Labo, Spaces.Clients }));
            Assert.That(AccessRules.RolesOf(grants.ToList()), Does.Contain(UserRoles.DevOps));
        });
    }

    [Test]
    public void Grants_WhenBlockedWithOtherRolesAndGroups_ShouldGiveNothing()
    {
        AssignmentDto[] assignments =
        [
            Assign(Profiles.AdminInfra), Assign(Profiles.OperateurInfra, ScopeType.Datacenter, "dc1"),
            new() { PrincipalId = "g-support", PrincipalType = PrincipalType.Group, Profile = Profiles.Bloque, ScopeType = ScopeType.All },
            .. AccessRules.FromLegacyRoles("p", [UserRoles.DevOps])
        ];

        var grants = AccessRules.Grants(assignments);

        Assert.Multiple(() =>
        {
            Assert.That(AccessRules.IsBlocked(assignments), Is.True);
            Assert.That(grants, Is.Empty);
            Assert.That(AccessRules.RolesOf(grants), Is.Empty);
            Assert.That(AccessRules.SpacesOf(grants), Is.Empty);
        });
    }

    [Test]
    public void IsBlocked_WhenNoBlockedRole_ShouldBeFalse() =>
        Assert.That(AccessRules.IsBlocked([Assign(Profiles.AdminInfra), Assign(Profiles.Direction)]), Is.False);

    [Test]
    public void Grants_WhenDirection_ShouldOnlyGiveThePilotageOnAllAndItsRole()
    {
        var grants = AccessRules.Grants([new AssignmentDto { PrincipalId = "user:d", Profile = Profiles.Direction, ScopeType = ScopeType.Datacenter, ScopeId = "dc" },
            new AssignmentDto { PrincipalId = "user:d", Profile = Profiles.Direction, ScopeType = ScopeType.All }]);

        Assert.Multiple(() =>
        {
            Assert.That(grants, Is.EqualTo(new[] { new AccessGrant(Capabilities.Pilotage, ScopeType.All, null, null) }));
            Assert.That(AccessRules.RolesOf(grants), Is.EqualTo(new[] { UserRoles.WilcoPilotage }));
            Assert.That(AccessRules.SpacesOf(grants), Is.Empty);
        });
    }

    [Test]
    public void Grants_WhenSupportOnTwoClientsAndLabo_ShouldKeepClientScopesAndLaboSeparately()
    {
        var grants = AccessRules.Grants([
            Assign(Profiles.SupportClient, ScopeType.Client, "tlf", "Transports Lefort"),
            Assign(Profiles.SupportClient, ScopeType.Client, "cvr", "Cave du Rhône"),
            Assign(Profiles.SupportClient, ScopeType.Labo)
        ]);

        Assert.Multiple(() =>
        {
            Assert.That(AccessRules.Allows(grants, Capabilities.ClientsOperate, ScopeType.Client, "tlf"), Is.True);
            Assert.That(AccessRules.Allows(grants, Capabilities.ClientsOperate, ScopeType.Client, "bma"), Is.False);
            Assert.That(AccessRules.Allows(grants, Capabilities.ClientsDeploy, ScopeType.Client, "tlf"), Is.False, "pas de déploiement pour le support");
            Assert.That(AccessRules.Allows(grants, Capabilities.LaboUse, ScopeType.Labo, null), Is.True);
            // A client scope does not give the lab, the lab gives no client.
            Assert.That(grants.Count(g => g.Capability == Capabilities.LaboUse), Is.EqualTo(1));
            Assert.That(grants.Where(g => g.ScopeType == ScopeType.Labo).Select(g => g.Capability), Is.EqualTo(new[] { Capabilities.LaboUse }));
            Assert.That(AccessRules.SpacesOf(grants.ToList()), Is.EqualTo(new[] { Spaces.Labo, Spaces.Clients }));
            Assert.That(AccessRules.RolesOf(grants.ToList()), Does.Not.Contain(UserRoles.DevOps));
        });
    }

    [Test]
    public void Grants_WhenSameCapabilityOnAllAndOnClient_ShouldKeepOnlyAll()
    {
        var grants = AccessRules.Grants([Assign(Profiles.SupportClient), Assign(Profiles.SupportClient, ScopeType.Client, "tlf")]);

        Assert.That(grants.Where(g => g.Capability == Capabilities.ClientsView).Select(g => g.ScopeType), Is.EqualTo(new[] { ScopeType.All }));
    }

    [Test]
    public void Allows_WhenDatacenterScope_ShouldCoverItsClients()
    {
        var grants = AccessRules.Grants([Assign(Profiles.OperateurClient, ScopeType.Datacenter, "metz")]);

        Assert.Multiple(() =>
        {
            Assert.That(AccessRules.Allows(grants, Capabilities.ClientsUpdate, ScopeType.Client, "tlf", datacenterId: "metz"), Is.True);
            Assert.That(AccessRules.Allows(grants, Capabilities.ClientsUpdate, ScopeType.Client, "tlf", datacenterId: "paris"), Is.False);
        });
    }

    [Test]
    public void Grants_WhenGlobalFunctionOnNarrowScope_ShouldDropIt()
    {
        // Infra admin on a datacenter only opens what makes sense on a datacenter (never administration).
        var grants = AccessRules.Grants([Assign(Profiles.AdminInfra, ScopeType.Datacenter, "paris")]);

        Assert.Multiple(() =>
        {
            Assert.That(grants.Any(g => g.Capability is Capabilities.Administration or Capabilities.RightsManage or Capabilities.Pbs), Is.False);
            Assert.That(grants.All(g => g.ScopeType == ScopeType.Datacenter && g.ScopeId == "paris"), Is.True);
            Assert.That(AccessRules.RolesOf(grants), Does.Not.Contain(UserRoles.DevOps));
        });
    }

    [TestCase("DevOps", Profiles.AdminInfra)]
    [TestCase("IT", Profiles.AdminInfra)]
    [TestCase("Proxmox", FunctionCatalog.LegacyProxmoxRole)]
    [TestCase("Support", Profiles.LectureInfra)]
    public void FromLegacyRoles_WhenV01Role_ShouldMapToItsClosestBuiltInRoleOnAll(string role, string profile)
    {
        var assignments = AccessRules.FromLegacyRoles("local:admin", [role]);

        Assert.That(assignments.Select(a => (a.Profile, a.ScopeType)), Is.EqualTo(new[] { (profile, ScopeType.All) }));
    }

    [Test]
    public void FromLegacyRoles_WhenProxmox_ShouldKeepEveryInfrastructureOperationOfTheV01WithoutAdministration()
    {
        var grants = AccessRules.Grants(AccessRules.FromLegacyRoles("entra", [UserRoles.Proxmox]));
        var functions = grants.Select(g => g.Capability).ToList();

        Assert.Multiple(() =>
        {
            Assert.That(grants.All(g => g.ScopeType == ScopeType.All), Is.True);
            Assert.That(functions, Is.SupersetOf(FunctionCatalog.DefaultFunctions(Profiles.OperateurInfra)), "au moins Opérateur infra");
            Assert.That(functions, Is.SupersetOf(new[]
            {
                Capabilities.VmMigrate, Capabilities.VmHa, Capabilities.VmDisks, Capabilities.VmConfig, Capabilities.VmSnapshotsDelete, Capabilities.Tools,
                Capabilities.NodesUpdate, Capabilities.TasksStop, Capabilities.PbsOperate, Capabilities.Arming
            }), "comme l'ensemble OperateVm des rôles de base");
            Assert.That(functions.Intersect([Capabilities.Datacenters, Capabilities.RightsManage, Capabilities.LaboUse, Capabilities.ClientsView]), Is.Empty);
        });
    }
}

[TestFixture]
public sealed class RightsValidatorTests
{
    [TestCase("sophie.laurent", true)]
    [TestCase("k", false)]
    [TestCase("Sophie", false)]
    [TestCase("so phie", false)]
    public void Login_WhenValue_ShouldFollowRule(string login, bool valid) =>
        Assert.That(RightsValidator.Login(login) is null, Is.EqualTo(valid));

    [TestCase(ScopeType.All, null)]
    [TestCase(ScopeType.Group, "dc:paris")]
    public void Assignment_WhenAdminInfraOnAllOrDatacenter_ShouldAccept(ScopeType scope, string? id)
    {
        var request = new AssignmentRequest { PrincipalId = "u1", Profile = Profiles.AdminInfra, ScopeType = scope, ScopeId = id };

        Assert.That(RightsValidator.Assignment(request), Is.Null);
    }

    [TestCase(ScopeType.Pool, "paris/acme")]
    [TestCase(ScopeType.Vm, "paris/101")]
    [TestCase(ScopeType.Labo, null)]
    [TestCase(ScopeType.Datacenter, null)]
    public void Assignment_WhenAdminInfraOnPoolVmLaboOrDatacenterWithoutId_ShouldRefuse(ScopeType scope, string? id)
    {
        var request = new AssignmentRequest { PrincipalId = "u1", Profile = Profiles.AdminInfra, ScopeType = scope, ScopeId = id };

        Assert.That(RightsValidator.Assignment(request), Is.EqualTo(scope == ScopeType.Datacenter ? Messages.Roles_Validation_LegacyScope : Messages.Validation_AdminScope));
    }

    [Test]
    public void Grants_WhenAdminInfraOnDatacenter_ShouldActOnItOnlyAndNeverGetAGlobalFunction()
    {
        var grants = AccessRules.Grants([new AssignmentDto { PrincipalId = "u1", Profile = Profiles.AdminInfra, ScopeType = ScopeType.Datacenter, ScopeId = "paris" }]);
        var globalOnly = FunctionCatalog.All.Where(f => !FunctionCatalog.ValidOn(f.Id, ScopeType.Datacenter)).Select(f => f.Id).ToList();
        var onDatacenter = Capabilities.All.Where(f => FunctionCatalog.ValidOn(f, ScopeType.Datacenter)).ToList();

        Assert.Multiple(() =>
        {
            Assert.That(globalOnly, Does.Contain(Capabilities.RightsManage).And.Contain(Capabilities.SettingsManage).And.Contain(Capabilities.Certificates));
            Assert.That(grants.Select(g => g.Capability).Intersect(globalOnly), Is.Empty, "aucune fonction « tout seulement »");
            Assert.That(onDatacenter.All(f => AccessRules.AllowsGuest(grants, f, "paris", 101, "acme")), Is.True, "toutes les autres, chez lui");
            Assert.That(AccessRules.AllowsGuest(grants, Capabilities.VmPower, "lyon", 101, null), Is.False, "jamais un autre datacenter");
            Assert.That(AccessRules.Allows(grants, Capabilities.VmPower, ScopeType.All, null), Is.False);
            Assert.That(AccessRules.RolesOf(grants), Does.Not.Contain(UserRoles.DevOps).And.Not.Contain(UserRoles.Of(Capabilities.RightsManage))
                .And.Not.Contain(UserRoles.Of(Capabilities.SettingsManage)).And.Not.Contain(UserRoles.Of(Capabilities.Certificates)));
        });
    }

    [Test]
    public void Assignment_WhenAdminInfraOnClient_ShouldRefuse()
    {
        var request = new AssignmentRequest { PrincipalId = "u1", Profile = Profiles.AdminInfra, ScopeType = ScopeType.Client, ScopeId = "tlf" };

        Assert.That(RightsValidator.Assignment(request), Is.EqualTo(Messages.Validation_AdminScope));
    }

    [Test]
    public void Assignment_WhenClientScopeWithoutId_ShouldRefuse()
    {
        var request = new AssignmentRequest { PrincipalId = "u1", Profile = Profiles.SupportClient, ScopeType = ScopeType.Client };

        Assert.That(RightsValidator.Assignment(request), Is.EqualTo(Messages.Validation_ScopeId));
    }

    [TestCase(ObjectMemberType.Storage)]
    [TestCase(ObjectMemberType.Network)]
    [TestCase(ObjectMemberType.Iso)]
    public void ObjectGroup_WhenAMemberIsTheWildcardOfADatacenter_ShouldRefuse(ObjectMemberType type)
    {
        var request = new ObjectGroupUpsertRequest { Name = "joker", Members = [new() { Type = type, Id = "dc1/" + ObjectGroupRules.Wildcard }] };

        Assert.That(RightsValidator.ObjectGroup(request), Is.EqualTo(Messages.ObjectGroups_Validation_Member));
    }

    [Test]
    public void Allows_WhenTheGrantIsTheWildcardOfADatacenter_ShouldNotOpenItsStorages()
    {
        AccessGrant[] grants = [new(Capabilities.VmCreate, ScopeType.Storage, AccessRules.StorageScopeId("dc1", ObjectGroupRules.Wildcard), null)];

        Assert.That(AccessRules.Allows(grants, Capabilities.VmCreate, ScopeType.Storage, AccessRules.StorageScopeId("dc1", "local-lvm"), "dc1"), Is.False);
    }

    [Test]
    public void Assignment_WhenDeveloperOnLabo_ShouldAccept()
    {
        var request = new AssignmentRequest { PrincipalId = "u1", Profile = Profiles.Developpeur, ScopeType = ScopeType.Labo };

        Assert.That(RightsValidator.Assignment(request), Is.Null);
    }

    [Test]
    public void Within_WhenViewerHasLessThanTheSeenPerson_ShouldKeepOnlyTheViewerRights()
    {
        var seen = new[]
        {
            new AccessGrant(Capabilities.Infrastructure, ScopeType.All, null, null),
            new AccessGrant(Capabilities.VmPower, ScopeType.All, null, null),
            new AccessGrant(Capabilities.ViewAs, ScopeType.All, null, null)
        };
        var own = new[]
        {
            new AccessGrant(Capabilities.Infrastructure, ScopeType.Datacenter, "dc1", "DC 1"),
            new AccessGrant(Capabilities.VmPower, ScopeType.Vm, "dc1/101", "vm101"),
            new AccessGrant(Capabilities.ViewAs, ScopeType.All, null, null)
        };

        var kept = AccessRules.Within(seen, own);

        Assert.That(kept, Is.EquivalentTo(own));
    }

    [Test]
    public void Within_WhenViewerCoversTheSeenScope_ShouldKeepTheSeenGrant()
    {
        var seen = new[] { new AccessGrant(Capabilities.VmPower, ScopeType.Vm, "dc1/101", "vm101"), new AccessGrant(Capabilities.VmConsole, ScopeType.Vm, "dc2/5", null) };
        var own = new[] { new AccessGrant(Capabilities.VmPower, ScopeType.Datacenter, "dc1", null), new AccessGrant(Capabilities.VmConsole, ScopeType.Datacenter, "dc1", null) };

        var view = AccessRules.ViewedBy(new EffectiveAccessDto { PrincipalId = "user:x", Grants = seen }, own);

        Assert.Multiple(() =>
        {
            Assert.That(view.Grants, Is.EqualTo(new[] { seen[0] }));
            Assert.That(view.ViewAs, Is.True);
        });
    }

    [Test]
    public void AllowsAnyGuest_WhenFunctionMissingOnEveryGuest_ShouldGreyTheBulkButton()
    {
        var grants = new[] { new AccessGrant(Capabilities.VmBackups, ScopeType.Pool, "dc1/web", null) };
        (string, int, string?) InPool = ("dc1", 101, "web"), Elsewhere = ("dc1", 102, "db"), OtherDc = ("dc2", 103, "web");

        Assert.Multiple(() =>
        {
            Assert.That(AccessRules.AllowsAnyGuest(grants, Capabilities.VmBackups, [Elsewhere, OtherDc]), Is.False);
            Assert.That(AccessRules.AllowsAnyGuest(grants, Capabilities.VmBackups, [Elsewhere, InPool]), Is.True);
            Assert.That(AccessRules.AllowsAnyGuest(grants, Capabilities.VmSnapshots, [InPool]), Is.False);
            Assert.That(AccessRules.AllowsAnyGuest(grants, Capabilities.VmBackups, []), Is.True);
        });
    }
}
