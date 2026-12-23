using Entities.Constants;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     Miscellaneous members of an object group (pure core): firewall profile, Docker host, lab environment, client. Each
///     opens its object only; a read role gets no action; a person without the member keeps the old answer.
/// </summary>
[TestFixture]
public sealed class MemberTypesRulesTests
{
    private static readonly IReadOnlyDictionary<string, IReadOnlyList<string>> _Roles = FunctionCatalog.DefaultRoleFunctions;

    private static ObjectGroupMemberDto M(ObjectMemberType type, string id) => new() { Type = type, Id = id };

    private static ObjectGroupDto G(string id, params ObjectGroupMemberDto[] members) => new() { Id = id, Name = id, Members = members };

    private static Dictionary<string, ObjectGroupDto> Base(params ObjectGroupDto[] groups) => groups.ToDictionary(g => g.Id, StringComparer.Ordinal);

    private static IReadOnlyList<AccessGrant> Grants(IReadOnlyDictionary<string, ObjectGroupDto> groups, string profile, params string[] groupIds) =>
        AccessRules.Grants(groupIds.Select(id => new AssignmentDto { PrincipalId = "p", Profile = profile, ScopeType = ScopeType.Group, ScopeId = id }), _Roles, groups);

    private static FirewallMemberTarget Vm(int vmId, string? pool = null) => new("dc1", vmId, pool);

    // ----------------------------------------------------------------------------------------------- profil de pare-feu

    [Test]
    public void MayApply_WhenTheProfileAndTheVmAreMembers_ShouldAllowThatProfileOnThatVmOnly()
    {
        var groups = Base(G("g", M(ObjectMemberType.FirewallProfile, "web"), M(ObjectMemberType.Vm, "dc1/300")));
        var grants = Grants(groups, Profiles.AdminInfra, "g");
        var whole = AccessScope.Of(grants, Capabilities.NodesMaintenance);
        var configure = AccessScope.Of(grants, Capabilities.VmConfig);

        Assert.Multiple(() =>
        {
            Assert.That(FirewallProfileMemberRules.MayApply(whole, configure, ["web"], [Vm(300)]), Is.True);
            Assert.That(FirewallProfileMemberRules.MayApply(whole, configure, ["autre"], [Vm(300)]), Is.False, "un autre profil");
            Assert.That(FirewallProfileMemberRules.MayApply(whole, configure, ["web"], [Vm(301)]), Is.False, "une autre VM");
            Assert.That(FirewallProfileMemberRules.MayApply(whole, configure, ["web"], [Vm(300), Vm(301)]), Is.False, "une seule cible hors groupe refuse tout");
            Assert.That(FirewallProfileMemberRules.MayApply(whole, configure, ["web", "autre"], [Vm(300)]), Is.False, "un seul profil hors groupe refuse tout");
            Assert.That(FirewallProfileMemberRules.MayApply(whole, configure, ["web"], [new FirewallMemberTarget("dc1", null, null)]), Is.False, "ni nœud ni datacenter");
            Assert.That(FirewallProfileMemberRules.MayApply(whole, configure, [], [Vm(300)]), Is.False);
            Assert.That(FirewallProfileMemberRules.MayApply(whole, configure, ["web"], []), Is.False);
        });
    }

    [Test]
    public void MayApply_WhenTheProfileIsInANestedGroup_ShouldAllowIt()
    {
        var groups = Base(G("inner", M(ObjectMemberType.FirewallProfile, "web")), G("outer", M(ObjectMemberType.Group, "inner"), M(ObjectMemberType.Pool, "dc1/dev")));
        var grants = Grants(groups, Profiles.AdminInfra, "outer");

        Assert.That(FirewallProfileMemberRules.MayApply(AccessScope.Of(grants, Capabilities.NodesMaintenance), AccessScope.Of(grants, Capabilities.VmConfig),
            ["web"], [Vm(400, "dev")]), Is.True);
    }

    [Test]
    public void MayApply_WhenTheRoleOnlyReads_ShouldDenyEvenAMemberProfile()
    {
        var groups = Base(G("g", M(ObjectMemberType.FirewallProfile, "web"), M(ObjectMemberType.Vm, "dc1/300")));
        var grants = Grants(groups, Profiles.LectureInfra, "g");

        Assert.That(FirewallProfileMemberRules.MayApply(AccessScope.Of(grants, Capabilities.NodesMaintenance), AccessScope.Of(grants, Capabilities.VmConfig),
            ["web"], [Vm(300)]), Is.False);
    }

    [Test]
    public void MayApply_WhenNoProfileIsAMember_ShouldAnswerAsBefore()
    {
        // Before: "Node maintenance" on all, otherwise refusal; a VM configurable per pool or datacenter changes nothing.
        var datacenter = Grants(Base(G("g", M(ObjectMemberType.Datacenter, "dc1"))), Profiles.OperateurInfra, "g");
        var everything = AccessRules.Grants([new AssignmentDto { PrincipalId = "p", Profile = Profiles.AdminInfra, ScopeType = ScopeType.All }], _Roles);

        Assert.Multiple(() =>
        {
            Assert.That(FirewallProfileMemberRules.MayApply(AccessScope.Of(datacenter, Capabilities.NodesMaintenance), AccessScope.Of(datacenter, Capabilities.VmConfig),
                ["web"], [Vm(300)]), Is.False, "un datacenter entier ne donne pas le profil");
            Assert.That(FirewallProfileMemberRules.MayApply(AccessScope.Of(everything, Capabilities.NodesMaintenance), AccessScope.Of(everything, Capabilities.VmConfig),
                ["web"], [new FirewallMemberTarget("dc1", null, null)]), Is.True, "tout : comme avant, nœud et datacenter compris");
        });
    }

    [Test]
    public void Visible_WhenReadThroughProfilesOnly_ShouldListOnlyTheMemberProfiles()
    {
        var onlyProfile = Grants(Base(G("g", M(ObjectMemberType.FirewallProfile, "web"))), Profiles.LectureInfra, "g");
        var withVm = Grants(Base(G("g", M(ObjectMemberType.FirewallProfile, "web"), M(ObjectMemberType.Vm, "dc1/300"))), Profiles.LectureInfra, "g");
        var read = AccessScope.Of(onlyProfile, Capabilities.Infrastructure);

        Assert.Multiple(() =>
        {
            Assert.That(FirewallProfileMemberRules.Visible(read, "web"), Is.True);
            Assert.That(FirewallProfileMemberRules.Visible(read, "autre"), Is.False);
            Assert.That(FirewallProfileMemberRules.Visible(AccessScope.Of(withVm, Capabilities.Infrastructure), "autre"), Is.True, "lecteur d'une VM : liste comme avant");
            Assert.That(FirewallProfileMemberRules.Visible(AccessScope.Everything, "autre"), Is.True);
        });
    }

    // ----------------------------------------------------------------------------------------------- Docker host

    [Test]
    public void Grants_WhenADockerHostIsAMember_ShouldEqualTheSameVmAsAMemberAndOpenNoOtherVm()
    {
        foreach (var profile in new[] { Profiles.AdminInfra, Profiles.OperateurInfra, Profiles.LectureInfra })
        {
            var docker = Grants(Base(G("g", M(ObjectMemberType.DockerHost, "dc1/300"))), profile, "g");
            var vm = Grants(Base(G("g", M(ObjectMemberType.Vm, "dc1/300"))), profile, "g");
            Assert.That(docker.Select(g => (g.Capability, g.ScopeType, g.ScopeId)), Is.EqualTo(vm.Select(g => (g.Capability, g.ScopeType, g.ScopeId))), profile);
        }

        var grants = Grants(Base(G("g", M(ObjectMemberType.DockerHost, "dc1/300")), G("p", M(ObjectMemberType.Group, "g"))), Profiles.OperateurInfra, "p");
        var infra = AccessScope.Of(grants, Capabilities.Infrastructure);
        Assert.Multiple(() =>
        {
            Assert.That(infra.CoversGuest("dc1", 300, null), Is.True, "hôte du groupe imbriqué");
            Assert.That(infra.CoversGuest("dc1", 301, null), Is.False);
            Assert.That(infra.CoversDatacenter("dc1"), Is.False);
            Assert.That(AccessScope.Of(grants, Capabilities.VmPower).CoversGuest("dc1", 300, null), Is.True, "démarrer : comme une VM membre");
        });
    }

    [Test]
    public void Grants_WhenARoleOnlyReadsADockerHost_ShouldGrantNoGesture()
    {
        var grants = Grants(Base(G("g", M(ObjectMemberType.DockerHost, "dc1/300"))), Profiles.LectureInfra, "g");

        Assert.Multiple(() =>
        {
            Assert.That(AccessScope.Of(grants, Capabilities.Infrastructure).CoversGuest("dc1", 300, null), Is.True);
            Assert.That(AccessScope.Of(grants, Capabilities.VmConfig).CoversGuest("dc1", 300, null), Is.False);
            Assert.That(AccessScope.Of(grants, Capabilities.VmPower).CoversGuest("dc1", 300, null), Is.False);
        });
    }

    // ----------------------------------------------------------------------------------------------- lab environment

    [Test]
    public void CanSee_WhenOnlyAnEnvironmentIsAMember_ShouldOpenThatEnvironmentButNotTheDatacenter()
    {
        var grants = Grants(Base(G("g", M(ObjectMemberType.LaboEnvironment, "env-1"))), Profiles.Developpeur, "g");

        Assert.Multiple(() =>
        {
            Assert.That(LaboAccessRules.CanSee(grants, "dc1", "env-1"), Is.True);
            Assert.That(LaboAccessRules.CanSee(grants, "dc1", "env-2"), Is.False, "un autre environnement");
            Assert.That(LaboAccessRules.CanUse(grants, "dc1"), Is.False, "pas de création : le datacenter n'est pas membre");
        });
    }

    [Test]
    public void CanSee_WhenTheEnvironmentIsInANestedGroup_ShouldOpenIt()
    {
        var grants = Grants(Base(G("in", M(ObjectMemberType.LaboEnvironment, "env-1")), G("out", M(ObjectMemberType.Group, "in"))), Profiles.Developpeur, "out");

        Assert.That(LaboAccessRules.CanSee(grants, "dc1", "env-1"), Is.True);
    }

    [Test]
    public void CanSee_WhenTheRoleCannotUseTheLabo_ShouldOpenNothing()
    {
        var grants = Grants(Base(G("g", M(ObjectMemberType.LaboEnvironment, "env-1"))), Profiles.LectureInfra, "g");

        Assert.That(LaboAccessRules.CanSee(grants, "dc1", "env-1"), Is.False);
    }

    // ----------------------------------------------------------------------------------------------- client

    [Test]
    public void CoversClient_WhenAClientIsAMember_ShouldOpenThatClientOnlyAndNotItsDatacenter()
    {
        var acme = new ClientDto { Code = "acme", Name = "Acme", DatacenterId = "dc1", Pool = "acme" };
        var other = new ClientDto { Code = "autre", Name = "Autre", DatacenterId = "dc1", Pool = "acme" };
        var grants = Grants(Base(G("g", M(ObjectMemberType.Client, "acme")), G("p", M(ObjectMemberType.Group, "g"))), Profiles.SupportClient, "p");

        Assert.Multiple(() =>
        {
            Assert.That(ClientRules.CoversClient(grants, Capabilities.ClientsView, acme), Is.True);
            Assert.That(ClientRules.CoversClient(grants, Capabilities.ClientsView, other), Is.False);
            Assert.That(AccessScope.Of(grants, Capabilities.ClientsView).CoversDatacenter("dc1"), Is.False);
            Assert.That(ClientRules.CoversClient(grants, Capabilities.ClientsDestroy, acme), Is.False, "le rôle Support client ne détruit pas");
        });
    }

    [Test]
    public void CoversClient_WhenOnlyReadingRoleIsGiven_ShouldDenyEveryClientGesture()
    {
        var acme = new ClientDto { Code = "acme", Name = "Acme", DatacenterId = "dc1", Pool = "acme" };
        var grants = Grants(Base(G("g", M(ObjectMemberType.Client, "acme"))), Profiles.LectureInfra, "g");

        Assert.That(new[] { Capabilities.ClientsView, Capabilities.ClientsOperate, Capabilities.ClientsUpdate }.Any(f => ClientRules.CoversClient(grants, f, acme)), Is.False);
    }
}
