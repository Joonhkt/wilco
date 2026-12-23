using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>CRUSH rules: roots read from the tree, rule stated in plain words, refusal to create, edit and delete, script arguments.</summary>
[TestFixture]
public sealed class CephCrushRuleRulesTests
{
    // default → dc1 (salle1: pve1, salle2: pve2), dc2 (salle3: pve3); pve1 and pve2 on ssd, pve3 on hdd.
    private static readonly IReadOnlyList<CephOsdChain> _Osds =
    [
        Osd("ssd", "dc1", "salle1", "pve1", "osd.0"), Osd("ssd", "dc1", "salle1", "pve1", "osd.1"), Osd("ssd", "dc1", "salle2", "pve2", "osd.2"),
        Osd("hdd", "dc2", "salle3", "pve3", "osd.3")
    ];

    private static readonly IReadOnlyList<CephCrushRootDto> _Roots = CephCrushRuleRules.Roots(_Osds);

    private static readonly IReadOnlyList<CephCrushRuleDto> _Rules =
    [
        new() { Name = "replicated_rule", Root = "default", Domain = "host", Simple = true, Readable = true },
        new() { Name = "par-salle", Root = "default", Domain = "room", Simple = true, Readable = true, Pools = ["vm", "bulk"] },
        new() { Name = "libre", Root = "default", Domain = "host", DeviceClass = "ssd", Simple = true, Readable = true }
    ];

    private static readonly IReadOnlyList<CephPoolDto> _Pools = [new() { Name = "vm", Size = 3 }, new() { Name = "bulk", Size = 2 }, new() { Name = "autre", Size = 7 }];

    [Test]
    public void Roots_WhenOsdsAreInSitesAndRooms_ShouldListLevelsTopDownWithBucketsAndClassCounts()
    {
        var root = _Roots.Single();

        Assert.Multiple(() =>
        {
            Assert.That(root.Name, Is.EqualTo("default"));
            Assert.That(root.Levels.Select(l => (l.Type, string.Join(",", l.Buckets))),
                Is.EqualTo(new[] { ("datacenter", "dc1,dc2"), ("room", "salle1,salle2,salle3"), ("host", "pve1,pve2,pve3") }));
            Assert.That(root.Classes.Select(c => (c.Class, c.Osds)), Is.EqualTo(new[] { ("hdd", 1), ("ssd", 3) }));
            Assert.That(root.Osds, Is.EqualTo(4));
        });
    }

    [TestCase("par-salle", "existe déjà")]
    [TestCase("-tiret", "une lettre ou un chiffre")]
    [TestCase("wilco_sites_2", "réservés")]
    [TestCase("nouvelle", null)]
    public void Errors_WhenTheNameIsTakenMalformedOrReserved_ShouldRefuseTheName(string name, string? refusal)
    {
        var errors = CephCrushRuleRules.Errors(new CephCrushRuleRequest { Name = name }, _Rules, _Roots);

        Assert.That(errors.Name, refusal is null ? Is.Null : Does.Contain(refusal));
    }

    [Test]
    public void Errors_WhenTheRootLevelOrClassIsNotInTheTree_ShouldRefuseThatField()
    {
        var root = CephCrushRuleRules.Errors(new CephCrushRuleRequest { Name = "a", Root = "ailleurs" }, _Rules, _Roots);
        var level = CephCrushRuleRules.Errors(new CephCrushRuleRequest { Name = "a", Domain = "rack" }, _Rules, _Roots);
        var deviceClass = CephCrushRuleRules.Errors(new CephCrushRuleRequest { Name = "a", Domain = "room", DeviceClass = "nvme" }, _Rules, _Roots);

        Assert.Multiple(() =>
        {
            Assert.That(root.Root, Does.Contain("ailleurs"));
            Assert.That(level.Domain, Does.Contain("rack"));
            Assert.That(deviceClass.DeviceClass, Does.Contain("nvme"));
            Assert.That(deviceClass.Domain, Is.Null, "room existe sous default");
        });
    }

    [Test]
    public void DeleteBlock_WhenPoolsUseTheRuleOrItIsTheDefault_ShouldRefuseWithTheReason()
    {
        Assert.Multiple(() =>
        {
            Assert.That(CephCrushRuleRules.DeleteBlock(_Rules[0]), Does.Contain("par défaut"));
            Assert.That(CephCrushRuleRules.DeleteBlock(_Rules[1]), Does.Contain("2 pool").And.Contain("vm").And.Contain("bulk"));
            Assert.That(CephCrushRuleRules.DeleteBlock(_Rules[2]), Is.Null);
        });
    }

    [Test]
    public void EditRefusal_WhenTheRuleIsDefaultErasureSitesMultiStepOrUnchanged_ShouldKeepItReadOnly()
    {
        CephCrushRuleRequest Same(CephCrushRuleDto r) => new() { Name = r.Name, Root = r.Root!, Domain = r.Domain!, DeviceClass = r.DeviceClass };
        var erasure = new CephCrushRuleDto { Name = "ec", Type = CephCrushTypes.Erasure, Root = "default", Domain = "host" };
        var sites = new CephCrushRuleDto { Name = "wilco_sites_2", Root = "default", Domain = "datacenter", Simple = false };
        var steps = new CephCrushRuleDto { Name = "stretch", Root = "default", Domain = "host", Simple = false };
        // Name that Ceph allows but wilco does not (leading underscore): read-only, never a job launched without an argument.
        var odd = new CephCrushRuleDto { Name = "_old", Root = "default", Domain = "host", Simple = true, Readable = true };

        Assert.Multiple(() =>
        {
            Assert.That(CephCrushRuleRules.EditBlock(_Rules[0]), Does.Contain("par défaut"));
            Assert.That(CephCrushRuleRules.EditBlock(erasure), Does.Contain("erasure"));
            Assert.That(CephCrushRuleRules.EditBlock(sites), Does.Contain("sites"));
            Assert.That(CephCrushRuleRules.EditBlock(steps), Does.Contain("plusieurs étapes"));
            Assert.That(CephCrushRuleRules.EditBlock(odd), Does.Contain("forme permise"));
            Assert.That(CephCrushRuleRules.DeleteBlock(odd), Does.Contain("forme permise"));
            Assert.That(CephCrushRuleRules.EditRefusal(_Rules[1], Same(_Rules[1]), _Rules, _Roots), Is.EqualTo("Rien ne change."));
            Assert.That(CephCrushRuleRules.EditRefusal(_Rules[1], Same(_Rules[1]) with { DeviceClass = "ssd" }, _Rules, _Roots), Is.Null);
        });
    }

    [Test]
    public void EditRefusal_WhenAnInterruptedEditLeftTheTemporaryRule_ShouldResumeOnlyWithTheSameChoices()
    {
        IReadOnlyList<CephCrushRuleDto> rules =
            [.. _Rules, new() { Name = "par-salle-new", Root = "default", Domain = "host", Simple = true, Readable = true, Pools = ["vm"] }];
        var request = new CephCrushRuleRequest { Name = "par-salle", Domain = "host" };

        Assert.Multiple(() =>
        {
            Assert.That(CephCrushRuleRules.EditRefusal(rules[1], request, rules, _Roots), Is.Null, "mêmes choix : reprise");
            Assert.That(CephCrushRuleRules.EditRefusal(rules[1], request with { Domain = "datacenter" }, rules, _Roots), Does.Contain("par-salle-new"));
        });
    }

    [Test]
    public void EditRefusal_WhenAPoolWantsMoreCopiesThanTheLevelHasBuckets_ShouldRefuseAndNameThePools()
    {
        var rule = _Rules[1];
        var sites = CephCrushRuleRules.EditRefusal(rule, new CephCrushRuleRequest { Name = rule.Name, Domain = "datacenter" }, _Rules, _Roots, _Pools);
        var hdd = CephCrushRuleRules.EditRefusal(rule, new CephCrushRuleRequest { Name = rule.Name, Domain = "host", DeviceClass = "hdd" }, _Rules, _Roots, _Pools);
        var hosts = CephCrushRuleRules.EditRefusal(rule, new CephCrushRuleRequest { Name = rule.Name, Domain = "host" }, _Rules, _Roots, _Pools);
        var sitesRule = new CephCrushRuleDto { Name = "s", Root = "default", Domain = "datacenter", PerBucket = 2, Readable = true };

        Assert.Multiple(() =>
        {
            Assert.That(sites, Does.Contain("vm (3 copies)").And.Not.Contain("bulk").And.Not.Contain("autre"), "seuls les pools de la règle");
            Assert.That(hdd, Does.Contain("vm (3 copies)").And.Contain("bulk (2 copies)"), "hdd sur un seul nœud");
            Assert.That(hosts, Is.Null);
            Assert.That(CephCrushRuleRules.MaxCopies(new CephCrushRuleRequest { Domain = "host", DeviceClass = "ssd" }, _Roots), Is.EqualTo(2));
            Assert.That(CephCrushRuleRules.MaxCopies(sitesRule, _Roots), Is.EqualTo(4), "2 sites × 2 copies");
            Assert.That(CephCrushRuleRules.MaxCopies(sitesRule with { Readable = false }, _Roots), Is.Null, "règle illisible : rien de vérifié");
        });
    }

    [Test]
    public void Reasons_WhenTheRuleIsReadOnlyAndUsed_ShouldSayBoth()
    {
        var erasure = new CephCrushRuleDto { Name = "ec", Type = CephCrushTypes.Erasure, Root = "default", Domain = "host", Pools = ["a", "b"] };

        Assert.Multiple(() =>
        {
            Assert.That(CephCrushRuleRules.Reasons(_Rules[0]), Is.EqualTo(new[] { "par défaut de Ceph" }));
            Assert.That(CephCrushRuleRules.Reasons(erasure), Is.EqualTo(new[] { "Règle d'erasure coding : à changer dans Ceph.", "utilisée : 2 pools" }));
            Assert.That(CephCrushRuleRules.Reasons(_Rules[1]), Is.EqualTo(new[] { "utilisée : 2 pools" }));
            Assert.That(CephCrushRuleRules.Reasons(_Rules[2]), Is.Empty);
        });
    }

    [Test]
    public void Describe_ShouldSayTheRuleInPlainWords()
    {
        Assert.Multiple(() =>
        {
            Assert.That(CephCrushRuleRules.Describe(_Rules[1]), Is.EqualTo("Une copie par salle sous default, tous les disques"));
            Assert.That(CephCrushRuleRules.Describe(_Rules[2]), Is.EqualTo("Une copie par nœud sous default, disques ssd"));
            Assert.That(CephCrushRuleRules.Describe(new CephCrushRuleDto { Name = "s", Root = "default", Domain = "datacenter", PerBucket = 2, Readable = true }),
                Is.EqualTo("2 copies au plus par site sous default, tous les disques"));
            // Only partly read (first start of a multi-step rule): never described as a simple rule.
            Assert.That(CephCrushRuleRules.Describe(new CephCrushRuleDto { Name = "p", Root = "default", Domain = "host", DeviceClass = "ssd" }),
                Is.EqualTo("Règle à plusieurs étapes, à lire dans Ceph"));
            // "ssd disks only", plural buckets, counted for the chosen class.
            Assert.That(CephCrushRuleRules.Sentence(new CephCrushRuleRequest { Name = "n", Domain = "room", DeviceClass = "ssd" }, _Roots),
                Is.EqualTo("Une copie par salle sous default, disques ssd seulement : 2 salles, 3 OSD."));
            Assert.That(CephCrushRuleRules.Sentence(new CephCrushRuleRequest { Name = "n", Domain = "datacenter" }, _Roots),
                Is.EqualTo("Une copie par site sous default, tous les disques : 2 sites, 4 OSD."));
        });
    }

    [Test]
    public void CreateArgument_WhenAFieldHasAForbiddenCharacter_ShouldGiveNoArgument()
    {
        Assert.Multiple(() =>
        {
            Assert.That(CephCrushRuleRules.CreateArgument("r1", new CephCrushRuleRequest { Domain = "room" }), Is.EqualTo("r1:default:room:_"));
            Assert.That(CephCrushRuleRules.CreateArgument("r1;rm", new CephCrushRuleRequest()), Is.Null);
            Assert.That(CephCrushRuleRules.CreateArgument("r1", new CephCrushRuleRequest { Root = "a b" }), Is.Null);
            Assert.That(CephCrushRuleRules.CreateArgument("r1", new CephCrushRuleRequest { DeviceClass = "SSD" }), Is.Null);
            Assert.That(CephCrushRuleRules.RenameArgument("r1-new", "r1"), Is.EqualTo("r1-new:r1"));
        });
    }

    private static CephOsdChain Osd(string deviceClass, string site, string room, string host, string osd) =>
        new(deviceClass, [("root", "default"), ("datacenter", site), ("room", room), ("host", host), ("osd", osd)]);
}
