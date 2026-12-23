using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Entities.Settings;

namespace Wilco.Api.Tests.Entities;

/// <summary>Permissions, accounts and sign-in: pure rules for filing, labels, Proxmox group names and entry doors.</summary>
[TestFixture]
[SetCulture("fr-FR")]
[SetUICulture("fr-FR")]
public sealed class RightsSignInRulesTests
{
    private static ExplainAssignment Assign(string profile, ScopeType scope, string? id = null) =>
        new(new AssignmentDto { PrincipalId = "zoe", Profile = profile, ScopeType = scope, ScopeId = id }, null);

    [Test]
    public void Explain_WhenOnlyLaboScope_ShouldPutTheLaboOutsideAllDatacenters()
    {
        var explained = AccessRules.Explain(new ExplainInput
        {
            PrincipalId = "user:zoe", DisplayName = "Zoé", Assignments = [Assign(Profiles.Developpeur, ScopeType.Labo)],
            Roles = FunctionCatalog.DefaultRoleFunctions, Datacenters = new Dictionary<string, string> { ["lyon"] = "Lyon" }
        });

        Assert.Multiple(() =>
        {
            Assert.That(explained.Sections.Select(s => s.Title), Does.Not.Contain("Tous les datacenters"), "aucun droit sur les datacenters");
            Assert.That(explained.Sections.Select(s => s.Title), Does.Contain("Hors datacenter"));
            Assert.That(explained.Never, Has.Some.Contain("Lyon"), "les datacenters restent fermés");
        });
    }

    [Test]
    public void Chips_ShouldListSubGroupsFirst()
    {
        var group = new ObjectGroupDto
        {
            Id = "g", Name = "g",
            Members = [new() { Type = ObjectMemberType.Vm, Id = "a" }, new() { Type = ObjectMemberType.Group, Id = "s", Label = "sous" }]
        };

        var (shown, _) = ObjectGroupViewRules.Chips(group, 5);

        Assert.That(shown[0].Type, Is.EqualTo(ObjectMemberType.Group));
    }

    [Test]
    public void RecommendNode_WhenScopedNodesHaveNoTotals_ShouldRankByFreeMemory()
    {
        NewVmNodeDto[] nodes =
        [
            new() { Name = "a-full", Online = true, MemFree = 1L << 30 },
            new() { Name = "b-free", Online = true, MemFree = 64L << 30 }
        ];

        Assert.That(NewVmRules.RecommendNode(nodes), Is.EqualTo("b-free"));
    }

    [Test]
    public void NodeTitle_WhenTheNodeTotalsAreHidden_ShouldGiveTheFreeMemoryWithoutCores()
    {
        var title = NewVmLabelRules.NodeTitle(new NewVmNodeDto { Name = "a", Online = true, MemFree = 2L << 30 });

        Assert.Multiple(() =>
        {
            Assert.That(title, Does.Not.Contain("vCPU"), "cœurs inconnus : rien sur les vCPU");
            Assert.That(title, Does.Not.StartWith("0 "), "la RAM libre connue est donnée");
        });
    }

    [Test]
    public void SourceLabel_WhenTheSourceIsTheDirectory_ShouldStayNeutral() =>
        Assert.That(SignInRules.SourceLabel(null, null), Is.EqualTo("Annuaire"));

    [Test]
    public void ProxiesError_WhenTheListIsLongerThanTheSetting_ShouldRefuseIt()
    {
        var proxies = string.Join(',', Enumerable.Repeat("192.0.2.10", 100));

        Assert.That(FirstLaunchRules.ProxiesError(InstallationSettings.HttpsOff, proxies), Is.Not.Null);
    }

    [Test]
    public void RoleGroups_WhenTheGroupCarriesUnderscoreOrDot_ShouldBeKeptAndPrepared()
    {
        var names = IdentityPrep.ParseRoleGroups("Developpeur: wilco-dev_equipe.v2");
        var groups = IdentityPrep.Groups([new IdentityPrepRole(Profiles.Developpeur, "Développeur", [Capabilities.VmPower])], names: names);

        Assert.Multiple(() =>
        {
            Assert.That(names.GetValueOrDefault(Profiles.Developpeur), Is.EqualTo("wilco-dev_equipe.v2"));
            Assert.That(() => IdentityPrep.Build(groups), Throws.Nothing, "le bloc « Identités Proxmox » reste lisible");
        });
    }

    [TestCase("wilco-portail")]
    [TestCase("wilco-portee")]
    [TestCase("wilco-ressources")]
    [TestCase("wilco-systeme")]
    public void RoleGroups_WhenTheGroupIsReserved_ShouldBeRefused(string reserved)
    {
        var text = $"Developpeur: {reserved}";
        var groups = IdentityPrep.Groups([new IdentityPrepRole(Profiles.Developpeur, "Développeur", [Capabilities.VmPower])],
            names: new Dictionary<string, string> { [Profiles.Developpeur] = reserved });

        Assert.Multiple(() =>
        {
            Assert.That(IdentityPrep.ParseRoleGroups(text), Is.Empty, "jamais retenu");
            Assert.That(SettingRules.Validate(ZoneSettings.IdentityRoleGroups, text), Is.Not.Null, "refusé à l'enregistrement");
            Assert.That(groups.Count(g => g.Group == reserved), Is.LessThanOrEqualTo(1), "aucun rôle ni ACL de plus sur ce nom");
            Assert.That(groups.Any(g => g.Group == reserved && g.Label == "Développeur"), Is.False);
        });
    }

    [Test]
    public void RerouteDoor_WhenFingerprintPinnedAndTheMemberIsNotLearned_ShouldNotProposeIt()
    {
        string[] ids = ["pve1", "192.0.2.1"];

        Assert.Multiple(() =>
        {
            Assert.That(EntryDoorRules.RerouteDoor("https://192.0.2.1:8006", [], ids, ["192.0.2.2"], false, true, true, []), Is.Null,
                "empreinte du membre pas apprise : pas de porte");
            Assert.That(EntryDoorRules.RerouteDoor("https://192.0.2.1:8006", [], ids, ["192.0.2.2", "192.0.2.3"], false, true, true, ["192.0.2.3"]),
                Is.EqualTo("https://192.0.2.3:8006"), "seul le membre que le connecteur sait vérifier");
            Assert.That(EntryDoorRules.RerouteDoor("https://192.0.2.1:8006", [], ids, ["192.0.2.2"], true, false, true, []), Is.EqualTo("https://192.0.2.2:8006"),
                "CA épinglée : tout membre se vérifie");
        });
    }

    [Test]
    public void AfterRightsRead_WhenTheRightsCannotBeRead_ShouldNotOpenASession()
    {
        Assert.Multiple(() =>
        {
            Assert.That(LocalLoginRules.AfterRightsRead(LocalLoginCheck.Accepted, rightsRead: false), Is.EqualTo(LocalLoginCheck.Unavailable));
            Assert.That(LocalLoginRules.AfterRightsRead(LocalLoginCheck.Accepted, rightsRead: true), Is.EqualTo(LocalLoginCheck.Accepted));
            Assert.That(LocalLoginRules.AfterRightsRead(LocalLoginCheck.Refused, rightsRead: false), Is.EqualTo(LocalLoginCheck.Refused));
        });
    }

    [TestCase("0b1c2d3e-4f50-6172-8394-a5b6c7d8e9f0", true)]
    [TestCase("ldap:abc", true)]
    [TestCase("oidc:p1:sub", true)]
    [TestCase("user:12", false)]
    [TestCase("local:admin", false)]
    public void RereadAtSource_WhenThePersonComesFromOutside_ShouldBeReread(string principal, bool reread) =>
        Assert.That(AccountRules.RereadAtSource(principal), Is.EqualTo(reread));

    [Test]
    public void MappingRefusal_ShouldGiveTheRealCause()
    {
        var granted = new HardwareMappingsDto { CanModify = true };

        Assert.Multiple(() =>
        {
            Assert.That(NodeDeviceRules.MappingRefusal(granted, null, allowed: true, viewingAs: false), Is.Null);
            Assert.That(NodeDeviceRules.MappingRefusal(null, "délai dépassé", allowed: true, viewingAs: false), Does.Contain("délai dépassé"), "lecture en échec");
            Assert.That(NodeDeviceRules.MappingRefusal(granted, null, allowed: false, viewingAs: false), Does.Not.Contain("jeton"), "droit de la personne");
            Assert.That(NodeDeviceRules.MappingRefusal(granted, null, allowed: true, viewingAs: true), Does.Contain("voir comme"));
            Assert.That(NodeDeviceRules.MappingRefusal(new HardwareMappingsDto(), null, allowed: true, viewingAs: false), Does.Contain("Mapping.Modify"));
        });
    }
}
