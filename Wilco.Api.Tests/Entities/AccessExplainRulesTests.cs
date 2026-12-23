using Entities.Constants;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>"What can … do" and the wizard's suggestions: invariants of the core.</summary>
[TestFixture]
[SetCulture("fr-FR")]
[SetUICulture("fr-FR")]
public sealed class AccessExplainRulesTests
{
    private static ObjectGroupMemberDto M(ObjectMemberType type, string id, string? label = null) => new() { Type = type, Id = id, Label = label };

    private static ObjectGroupDto G(string id, string name, params ObjectGroupMemberDto[] members) => new() { Id = id, Name = name, Members = members };

    private static ExplainAssignment A(string profile, ScopeType scope, string? id, string? via = null, string? label = null) =>
        new(new AssignmentDto { PrincipalId = "zoe", Profile = profile, ScopeType = scope, ScopeId = id, ScopeLabel = label }, via);

    private static ExplainInput Input(IReadOnlyList<ExplainAssignment> assignments, params ObjectGroupDto[] groups) => new()
    {
        PrincipalId = "user:zoe", DisplayName = "Zoé Imbert", Assignments = assignments,
        Roles = FunctionCatalog.DefaultRoleFunctions,
        RoleNames = new Dictionary<string, string> { [Profiles.OperateurInfra] = "Opérateur infra", [Profiles.LectureInfra] = "Lecture infra", [Profiles.AdminInfra] = "Admin infra" },
        ObjectGroups = groups.ToDictionary(g => g.Id, StringComparer.Ordinal),
        Datacenters = new Dictionary<string, string> { ["lyon"] = "Lyon", ["paris"] = "Paris", ["lab"] = "lab" }
    };

    private static readonly ObjectGroupDto _Dev = G("dev", "dev", M(ObjectMemberType.Pool, "lyon/dev", "dev"), M(ObjectMemberType.Storage, "lyon/dev", "dev"),
        M(ObjectMemberType.Network, "lyon/dev-lan", "dev-lan"));

    [Test]
    public void Explain_WhenAGrantComesThroughAGroup_ShouldNameTheRoleTheObjectGroupAndThePeopleGroup()
    {
        // A VM deleted in Proxmox is still reported as "not found", never as present.
        var gone = G("gone", "gone", M(ObjectMemberType.Vm, AccessRules.VmScopeId("lyon", 152), "vm1 (152)") with { NotFound = true });
        var explained = AccessRules.Explain(Input([A(Profiles.OperateurInfra, ScopeType.Group, "dev", "Équipe Dev"), A(Profiles.LectureInfra, ScopeType.Group, "gone")], _Dev, gone));

        var lyon = explained.Sections.Single();
        var pool = lyon.Lines.Single(l => l.Objects.Contains("dev") && l.Reason.ObjectGroupName == "dev" && l.Text.Contains("pool", StringComparison.Ordinal));
        Assert.Multiple(() =>
        {
            Assert.That(lyon.DatacenterId, Is.EqualTo("lyon"));
            Assert.That(lyon.Title, Is.EqualTo("Lyon"));
            Assert.That(pool.Reason.RoleName, Is.EqualTo("Opérateur infra"));
            Assert.That(pool.Reason.PeopleGroupName, Is.EqualTo("Équipe Dev"));
            Assert.That(pool.Why, Is.EqualTo("Opérateur infra sur le groupe d'objets dev, par le groupe Équipe Dev"));
            Assert.That(pool.Functions, Does.Contain(Capabilities.VmPower).And.Contain(Capabilities.VmBackups));
            Assert.That(lyon.Lines.Any(l => l.Text.StartsWith("Utiliser le stockage dev", StringComparison.Ordinal)), Is.True);
            Assert.That(explained.SeesNothing, Is.False);
            Assert.That(explained.Never, Has.Some.Contain("nœuds").And.Some.Contain("Paris"));
            Assert.That(lyon.Lines.Any(l => l.Text.Contains("la VM vm1 (152) (introuvable)", StringComparison.Ordinal)), Is.True);
        });
    }

    [Test]
    public void Explain_WhenTheRoleCannotCreateVms_ShouldNotSayCloneForATemplate()
    {
        // A template opens through Infrastructure OR Creation; "Clone" only with Creation.
        var templates = G("tpl", "tpl", M(ObjectMemberType.Template, AccessRules.VmScopeId("lyon", 9000), "tpl-alma9 (9000)"));
        var read = AccessRules.Explain(Input([A(Profiles.OperateurInfra, ScopeType.Group, "tpl")], templates)).Sections.Single().Lines;
        var admin = AccessRules.Explain(Input([A(Profiles.AdminInfra, ScopeType.Group, "tpl")], templates)).Sections.Single().Lines;

        Assert.Multiple(() =>
        {
            Assert.That(read.Select(l => l.Text), Has.None.StartsWith("Cloner").And.Some.StartsWith("Voir l'infrastructure"));
            Assert.That(admin.Select(l => l.Text), Has.Some.StartsWith("Cloner le modèle tpl-alma9 (9000)"));
        });
    }

    [Test]
    public void Explain_WhenAGrantComesThroughANestedGroup_ShouldShowTheChain()
    {
        var web = G("web", "web-acme", M(ObjectMemberType.Vm, "lyon/300", "acme-web1"));
        var team = G("team", "équipe-lyon", M(ObjectMemberType.Group, "web"));
        var explained = AccessRules.Explain(Input([A(Profiles.LectureInfra, ScopeType.Group, "team")], team, web));

        var line = explained.Sections.Single().Lines.Single();
        Assert.Multiple(() =>
        {
            Assert.That(line.Reason.Chain, Is.EqualTo(new[] { "équipe-lyon", "web-acme" }));
            Assert.That(line.Reason.ObjectGroupName, Is.EqualTo("équipe-lyon"));
            Assert.That(line.Why, Is.EqualTo("Lecture infra sur le groupe d'objets équipe-lyon, qui contient web-acme, donné à Zoé Imbert"));
            Assert.That(line.Objects, Is.EqualTo(new[] { "acme-web1" }));
        });
    }

    [Test]
    public void Explain_WhenThePersonHasNothing_ShouldSayItSeesNothing()
    {
        var explained = AccessRules.Explain(Input([]));

        Assert.Multiple(() =>
        {
            Assert.That(explained.SeesNothing, Is.True);
            Assert.That(explained.Sections, Is.Empty);
            Assert.That(explained.Summary, Is.EqualTo("Zoé Imbert ne voit rien : aucun droit donné."));
        });
    }

    [Test]
    public void Explain_WhenRoleIsBlocked_ShouldSeeNothingWhateverTheOtherRoles()
    {
        var explained = AccessRules.Explain(Input([A(Profiles.AdminInfra, ScopeType.All, null), A(Profiles.Bloque, ScopeType.All, null)]));

        Assert.Multiple(() =>
        {
            Assert.That(explained.Blocked, Is.True);
            Assert.That(explained.SeesNothing, Is.True);
        });
    }

    [Test]
    public void Explain_WhenTheRoleIsGivenOnAWholeDatacenterAndOnEverything_ShouldMakeOneSectionEach()
    {
        var explained = AccessRules.Explain(Input([A(Profiles.LectureInfra, ScopeType.Datacenter, "paris", label: "Paris"), A(Profiles.LectureInfra, ScopeType.All, null)]));

        Assert.Multiple(() =>
        {
            Assert.That(explained.Sections.Select(s => s.Title), Is.EqualTo(new[] { "Tous les datacenters", "Paris" }));
            Assert.That(explained.Sections[0].Lines.Single().Why, Does.EndWith("donné à Zoé Imbert"));
            Assert.That(explained.Never, Has.None.Contain("Les datacenters"));
        });
    }

    [Test]
    public void Explain_WhenTheTargetIsAPeopleGroup_ShouldSayGivenToTheGroup()
    {
        var input = Input([A(Profiles.LectureInfra, ScopeType.Group, "dev")], _Dev) with { IsGroup = true };

        Assert.That(AccessRules.Explain(input).Sections.Single().Lines[0].Why, Does.EndWith("donné au groupe"));
    }

    [Test]
    public void Explain_WhenTheGroupIsUnknown_ShouldGiveNothing() =>
        Assert.That(AccessRules.Explain(Input([A(Profiles.LectureInfra, ScopeType.Group, "gone")])).SeesNothing, Is.True);

    [Test]
    public void Explain_WhenTheGroupHoldsALoop_ShouldStillFinish()
    {
        var a = G("a", "a", M(ObjectMemberType.Group, "b"), M(ObjectMemberType.Vm, "lyon/1", "vm1"));
        var b = G("b", "b", M(ObjectMemberType.Group, "a"));

        Assert.That(AccessRules.Explain(Input([A(Profiles.LectureInfra, ScopeType.Group, "a")], a, b)).Sections.Single().Lines, Has.Count.EqualTo(1));
    }

    // ------------------------------------------------------------------------------------------- Suggest

    private static SuggestInput Pool(params SuggestGuest[] guests) => new()
    {
        DatacenterId = "lyon", Pool = "dev", Guests = guests,
        Storages = ["dev", "ceph-vm", "nfs"],
        Networks = [new SuggestNetwork("devzone", "dev-lan"), new SuggestNetwork("devzone", "dev"), new SuggestNetwork("localnetwork", "vmbr0")],
        Isos = ["cephfs:iso/debian-13.iso", "cephfs:iso/dev.iso"]
    };

    private static SuggestGuest Vm(int id, string[] storages, string[] bridges, string[] isos) =>
        new(id, $"vm{id}", storages, [.. bridges.Select(b => new SuggestNic(b, null))], isos);

    [Test]
    public void Suggest_WhenAPoolIsPicked_ShouldPrecheckSameNameStorageNetworkAndIso()
    {
        var suggestions = AccessRules.Suggest(Pool(Vm(101, ["ceph-vm"], ["vmbr0"], [])));

        var checkedIds = suggestions.Items.Where(i => i.Checked).Select(i => (i.Type, i.Id)).ToList();
        Assert.Multiple(() =>
        {
            Assert.That(suggestions.Items[0], Is.EqualTo(new SuggestedObject(ObjectMemberType.Pool, "lyon/dev", "dev", true, SuggestReason.Pool, 1)));
            Assert.That(checkedIds, Is.EquivalentTo(new[]
            {
                (ObjectMemberType.Pool, "lyon/dev"), (ObjectMemberType.Storage, "lyon/dev"), (ObjectMemberType.Network, "lyon/devzone/dev"),
                (ObjectMemberType.Iso, "lyon/cephfs:iso/dev.iso")
            }));
            Assert.That(suggestions.GroupName, Is.EqualTo("dev"));
            Assert.That(suggestions.Items.Where(i => i.Checked && i.Type != ObjectMemberType.Pool).Select(i => i.Reason), Has.All.EqualTo(SuggestReason.SameName));
        });
    }

    [Test]
    public void Suggest_WhenPoolVmsUseAStorage_ShouldProposeItUnchecked()
    {
        var suggestions = AccessRules.Suggest(Pool(Vm(101, ["ceph-vm"], ["dev-lan"], ["cephfs:iso/debian-13.iso"]), Vm(102, ["ceph-vm", "dev"], ["dev-lan"], [])));

        var storage = suggestions.Items.Single(i => i.Id == "lyon/ceph-vm");
        var network = suggestions.Items.Single(i => i.Type == ObjectMemberType.Network && i.Label == "dev-lan");
        var iso = suggestions.Items.Single(i => i.Label == "debian-13.iso");
        Assert.Multiple(() =>
        {
            Assert.That(storage, Is.EqualTo(new SuggestedObject(ObjectMemberType.Storage, "lyon/ceph-vm", "ceph-vm", false, SuggestReason.UsedByVms, 2)));
            Assert.That(network, Is.EqualTo(new SuggestedObject(ObjectMemberType.Network, "lyon/devzone/dev-lan", "dev-lan", false, SuggestReason.UsedByVms, 2)));
            Assert.That(iso.Checked, Is.False);
            Assert.That(iso.UsedByVms, Is.EqualTo(1));
            Assert.That(suggestions.Items.Any(i => i.Id == "lyon/nfs"), Is.False);
            Assert.That(suggestions.Items.Single(i => i.Id == "lyon/dev" && i.Type == ObjectMemberType.Storage).UsedByVms, Is.EqualTo(1));
        });
    }

    [Test]
    public void Usage_WhenReadingAVmConfig_ShouldListItsStoragesBridgesAndIsos()
    {
        var raw = new Dictionary<string, string>
        {
            ["scsi0"] = "ceph-vm:vm-101-disk-0,size=32G", ["ide2"] = "cephfs:iso/debian-13.iso,media=cdrom,size=600M", ["net0"] = "virtio=AA:BB,bridge=dev-lan,tag=150",
            ["name"] = "web1"
        };

        var usage = AccessSuggestRules.Usage(101, "web1", raw);

        Assert.Multiple(() =>
        {
            Assert.That(usage.Storages, Is.EqualTo(new[] { "ceph-vm" }));
            Assert.That(usage.Nics, Is.EqualTo(new[] { new SuggestNic("dev-lan", 150) }));
            Assert.That(usage.Isos, Is.EqualTo(new[] { "cephfs:iso/debian-13.iso" }));
        });
    }

    [Test]
    public void NeverText_WhenSeveralThingsStayClosed_ShouldKeepTheFirstCapitalAndNotTheRest() =>
        Assert.That(AccessExplainRules.NeverText(["Les autres VM de Labo", "Les droits et les comptes", "PBS"]),
            Is.EqualTo($"Les autres VM de Labo{Words.Semicolon}les droits et les comptes{Words.Semicolon}PBS"));
}
