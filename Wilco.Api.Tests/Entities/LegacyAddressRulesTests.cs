using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Old French addresses: redirect to the current address, parameters kept (pure core).</summary>
[TestFixture]
public sealed class LegacyAddressRulesTests
{
    [Test]
    public void Redirect_WhenDatacenterContainsBackslash_ShouldReturnNull() =>
        Assert.Multiple(() =>
        {
            Assert.That(LegacyAddressRules.Redirect("/\\evil.example/vms", null), Is.Null, "« /\\ » se lit « // » : jamais une adresse d'un autre site");
            Assert.That(LegacyAddressRules.Redirect("/evil.example:443/vms", null), Is.Null, "un datacenter est un identifiant");
            Assert.That(LegacyAddressRules.Redirect("/vms//evil.example", null), Is.Not.Null.And.Not.StartWith("//"));
            Assert.That(LegacyAddressRules.Redirect("/vms/\\evil.example", null), Is.Not.Null.And.Not.StartWith("/\\"));
            Assert.That(LegacyAddressRules.Redirect("/pve-demo_1/vms", null), Is.EqualTo("/pve-demo_1/inventory"));
        });

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Redirect_WhenOldAddress_ShouldGiveTheCurrentOneWithItsQuery", Redirect_WhenOldAddress_ShouldGiveTheCurrentOneWithItsQuery));

        void Redirect_WhenOldAddress_ShouldGiveTheCurrentOneWithItsQuery() =>
            Assert.Multiple(() =>
            {
                Assert.That(LegacyAddressRules.Redirect("/vms", "?dc=labo&vue=cote"), Is.EqualTo("/inventory?dc=labo&view=side"));
                Assert.That(LegacyAddressRules.Redirect("/labo/environnements/e1", ""), Is.EqualTo("/lab/environments/e1"));
                Assert.That(LegacyAddressRules.Redirect("/labo", null), Is.EqualTo("/lab"));
                Assert.That(LegacyAddressRules.Redirect("/paris/vms", "?onglet=journaux&x=1"), Is.EqualTo("/paris/inventory?tab=logs&x=1"));
                Assert.That(LegacyAddressRules.Redirect("/lab/vms", null), Is.EqualTo("/lab"), "le labo n'est pas un datacenter");
                Assert.That(LegacyAddressRules.Redirect("/aide/droits", "?espace=clients"), Is.EqualTo("/help/droits?espace=clients"), "slug gardé");
                Assert.That(LegacyAddressRules.Redirect("/inventory", "?dc=labo"), Is.Null, "adresse actuelle : rien");
                Assert.That(LegacyAddressRules.Redirect("/labo/host/pve-demo1/stats", null), Is.Null, "datacenter Labo : adresse lisible");
                Assert.That(LegacyAddressRules.Redirect("/labo/vm/app-demo1/stats", "?m=cpu"), Is.Null, "datacenter Labo : adresse lisible");
                Assert.That(LegacyAddressRules.Redirect("/labo/inventory", null), Is.Null, "datacenter Labo : adresse lisible");
                Assert.That(LegacyAddressRules.Redirect("/labo/VM/web", null), Is.Null, "mot en capitales");
                Assert.That(LegacyAddressRules.Redirect("/labo/vms", null), Is.EqualTo("/labo/inventory"), "ancien inventaire du datacenter Labo");
                Assert.That(LegacyAddressRules.Redirect("/labo/nouveau", null), Is.EqualTo("/lab/new"), "l'espace garde ses adresses");
                Assert.That(LegacyAddressRules.Redirect("/labo/vmware", null), Is.EqualTo("/lab/vmware"), "un autre mot qui commence pareil");
                Assert.That(LegacyAddressRules.Redirect("/laboratoire", null), Is.Null, "un autre mot qui commence pareil");
            });
    }
}
