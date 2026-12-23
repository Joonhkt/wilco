using Entities.Models;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Tests.Proxmox;

[TestFixture]
public sealed class KnownGuestNamesTests
{
    private static GuestSummary Guest(int vmId, string name, string status = "running") => new()
    {
        DatacenterId = "dc1", DatacenterName = "Paris", VmId = vmId, Name = name, Node = "pve-node-02", Status = status, Type = GuestType.Qemu
    };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Apply_WhenNodeBecomesUnreachable_ShouldKeepTheLastKnownName", Apply_WhenNodeBecomesUnreachable_ShouldKeepTheLastKnownName),
            ("Apply_WhenRenamed_ShouldUseTheNewName", Apply_WhenRenamed_ShouldUseTheNewName),
            ("Apply_WhenNeverSeen_ShouldKeepTheFallbackName", Apply_WhenNeverSeen_ShouldKeepTheFallbackName),
            ("Apply_WhenVmIdReusedAfterDeletion_ShouldNotGiveTheOldName", Apply_WhenVmIdReusedAfterDeletion_ShouldNotGiveTheOldName),
            ("Apply_WhenConversionToTemplateFinishedButProxmoxLags_ShouldShowATemplateUntilProxmoxAgrees", Apply_WhenConversionToTemplateFinishedButProxmoxLags_ShouldShowATemplateUntilProxmoxAgrees),
            ("WithConfiguredName_WhenListStillHasTheFallbackName_ShouldTakeTheConfiguredOne", WithConfiguredName_WhenListStillHasTheFallbackName_ShouldTakeTheConfiguredOne),
            ("LearnsFromReRead_WhenTheNumberDoesNotExistOrIsStillUnnamed_ShouldNotAskToDropTheCaches", LearnsFromReRead_WhenTheNumberDoesNotExistOrIsStillUnnamed_ShouldNotAskToDropTheCaches));

        void LearnsFromReRead_WhenTheNumberDoesNotExistOrIsStillUnnamed_ShouldNotAskToDropTheCaches()
        {
            Assert.Multiple(() =>
            {
                Assert.That(KnownGuestNames.LearnsFromReRead(null, null), Is.False, "VM supprimée, page restée ouverte : rien à vider");
                Assert.That(KnownGuestNames.LearnsFromReRead(Guest(141, "qemu-141"), Guest(141, "qemu-141")), Is.False, "toujours pas nommée");
                Assert.That(KnownGuestNames.LearnsFromReRead(null, Guest(141, "web")), Is.True, "VM tout juste créée");
                Assert.That(KnownGuestNames.LearnsFromReRead(Guest(141, "qemu-141"), Guest(141, "web")), Is.True, "enfin nommée");
            });
        }

        void Apply_WhenConversionToTemplateFinishedButProxmoxLags_ShouldShowATemplateUntilProxmoxAgrees()
        {
            var time = new MovableTime();
            var grace = TimeSpan.FromMinutes(5);
            var names = new KnownGuestNames(time, () => grace);
            names.MarkTemplated("dc1", 111);

            Assert.Multiple(() =>
            {
                Assert.That(names.Apply([Guest(111, "nav-vm-t")])[0].IsTemplate, Is.True, "Proxmox dit encore VM arrêtée");
                Assert.That(names.Apply([Guest(112, "autre")])[0].IsTemplate, Is.False, "une autre VM n'est jamais touchée");
                Assert.That(names.Apply([Guest(111, "nav-vm-t") with { IsTemplate = true }])[0].IsTemplate, Is.True, "Proxmox a rattrapé : marque retirée");
            });

            time.Advance(grace + TimeSpan.FromSeconds(1));
            names.MarkTemplated("dc1", 113);
            time.Advance(grace - TimeSpan.FromMinutes(1));
            Assert.That(names.Apply([Guest(113, "vieille")])[0].IsTemplate, Is.True, "délai du paramètre pas encore écoulé");
            time.Advance(TimeSpan.FromMinutes(2));
            Assert.That(names.Apply([Guest(113, "vieille")])[0].IsTemplate, Is.False, "marque périmée : la liste de Proxmox reprend la main");
        }

        void Apply_WhenVmIdReusedAfterDeletion_ShouldNotGiveTheOldName()
        {
            var names = new KnownGuestNames();
            names.Apply([Guest(109, "ad-v4-03c-env-1"), Guest(120, "web")]);
            names.Apply([Guest(120, "web")]);
            Assert.Multiple(() =>
            {
                Assert.That(names.Apply([Guest(109, "qemu-109"), Guest(120, "web")])[0].Name, Is.EqualTo("qemu-109"), "clone qui reprend le n° 109");
                Assert.That(names.Known("dc1", 109), Is.EqualTo("ad-v4-03c-env-1"), "nom de la VM supprimée encore connu");
                Assert.That(names.Apply([Guest(109, "ad-v4-00a-env-1"), Guest(120, "web")])[0].Name, Is.EqualTo("ad-v4-00a-env-1"));
                Assert.That(names.Apply([Guest(109, "qemu-109"), Guest(120, "web")])[0].Name, Is.EqualTo("ad-v4-00a-env-1"), "nœud injoignable ensuite");
                Assert.That(names.Apply([Guest(120, "web") with { DatacenterId = "dc2" }]), Has.Count.EqualTo(1));
                Assert.That(names.Apply([Guest(109, "qemu-109"), Guest(120, "web")])[0].Name, Is.EqualTo("ad-v4-00a-env-1"), "liste d'un autre datacenter");
            });
        }

        void WithConfiguredName_WhenListStillHasTheFallbackName_ShouldTakeTheConfiguredOne()
        {
            Assert.Multiple(() =>
            {
                Assert.That(KnownGuestNames.WithConfiguredName(Guest(110, "qemu-110"), " nav-vm-a ").Name, Is.EqualTo("nav-vm-a"), "clone tout juste créé");
                Assert.That(KnownGuestNames.WithConfiguredName(Guest(110, "qemu-110"), null).Name, Is.EqualTo("qemu-110"), "configuration illisible");
                Assert.That(KnownGuestNames.WithConfiguredName(Guest(110, "web-01"), "autre").Name, Is.EqualTo("web-01"), "nom déjà lu : jamais remplacé");
            });
        }

        void Apply_WhenNodeBecomesUnreachable_ShouldKeepTheLastKnownName()
        {
            var names = new KnownGuestNames();
            names.Apply([Guest(101, "web-01")]);

            var after = names.Apply([Guest(101, "qemu-101", "unknown")]);

            Assert.That(after[0].Name, Is.EqualTo("web-01"));
        }

        void Apply_WhenRenamed_ShouldUseTheNewName()
        {
            var names = new KnownGuestNames();
            names.Apply([Guest(101, "web-01")]);
            names.Apply([Guest(101, "web-01-new")]);

            Assert.That(names.Apply([Guest(101, "qemu-101", "unknown")])[0].Name, Is.EqualTo("web-01-new"));
        }

        void Apply_WhenNeverSeen_ShouldKeepTheFallbackName()
        {
            var after = new KnownGuestNames().Apply([Guest(102, "qemu-102", "unknown")]);

            Assert.That(after[0].Name, Is.EqualTo("qemu-102"));
        }
    }

    private sealed class MovableTime : TimeProvider
    {
        private DateTimeOffset _Now = new(2026, 11, 3, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _Now;

        public void Advance(TimeSpan by) => _Now += by;
    }
}
