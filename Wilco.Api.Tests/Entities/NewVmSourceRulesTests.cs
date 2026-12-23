using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class NewVmSourceRulesTests
{
    private static CloudTemplateDto Template(int vmId, string name, string? model = null, string? date = null, string node = "pve1", bool shared = true) => new()
    {
        VmId = vmId, Name = name, Node = node, Shared = shared, CloudInitDrive = true, Agent = true, SerialConsole = true, Model = model,
        ImageDate = date is null ? null : DateOnly.Parse(date, System.Globalization.CultureInfo.InvariantCulture)
    };

    private static NewVmIsoDto Iso(string name, long ctime, string node = "pve1") => new() { Node = node, VolId = "local:iso/" + name, Name = name, CTime = ctime };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("IsoGroups_ShouldSortLinuxWindowsThenOthersNewestFirstWithoutDriversNorAnswers", IsoGroups_ShouldSortLinuxWindowsThenOthersNewestFirstWithoutDriversNorAnswers),
            ("SystemOnNode_WhenTheNewNodeOffersTheSameSource_ShouldKeepIt", SystemOnNode_WhenTheNewNodeOffersTheSameSource_ShouldKeepIt),
            ("Images_WhenModelsAndHomeTemplatesAreMixed_ShouldKeepTheModelsNewestImageFirst", Images_WhenModelsAndHomeTemplatesAreMixed_ShouldKeepTheModelsNewestImageFirst),
            ("DefaultImage_WhenTheNewestIsLocalToAnotherNode_ShouldProposeTheNewestTheNodeCanClone", DefaultImage_WhenTheNewestIsLocalToAnotherNode_ShouldProposeTheNewestTheNodeCanClone),
            ("ImageDay_WhenTheMarkIsMissing_ShouldFallBackToTheCreation", ImageDay_WhenTheMarkIsMissing_ShouldFallBackToTheCreation),
            ("NoImageText_WhenHomeTemplatesExist_ShouldPointToThemInsteadOfSayingThereIsNothing", NoImageText_WhenHomeTemplatesExist_ShouldPointToThemInsteadOfSayingThereIsNothing),
            ("ShownScripts_WhenChosenIsShownOrNone_ShouldKeepTheFirstFound", ShownScripts_WhenChosenIsShownOrNone_ShouldKeepTheFirstFound),
            ("SystemOnNode_WhenTheNewNodeHasNoIso_ShouldTakeTheImage", SystemOnNode_WhenTheNewNodeHasNoIso_ShouldTakeTheImage),
            ("ShownScripts_WhenChosenIsNotShown_ShouldPutItFirst", ShownScripts_WhenChosenIsNotShown_ShouldPutItFirst),
            ("DefaultSystem_WhenTheDatacenterHasNoImage_ShouldBeAReadyTemplateElseTheIso", DefaultSystem_WhenTheDatacenterHasNoImage_ShouldBeAReadyTemplateElseTheIso));

        void IsoGroups_ShouldSortLinuxWindowsThenOthersNewestFirstWithoutDriversNorAnswers()
        {
            NewVmIsoDto[] isos =
            [
                Iso("ubuntu-24.04.3-live-server-amd64.iso", 2), Iso("debian-13.1.0-amd64-netinst.iso", 9), Iso("pfSense-CE-2.8.0-RELEASE-amd64.iso", 4),
                Iso("Win11_24H2_French_x64.iso", 5), Iso("SWDVD9_WinSrvSTDCORE2025_French.ISO", 7), Iso("virtio-win-0.1.271.iso", 10),
                Iso("autounattend.iso", 11), Iso("alpine-3.20.iso", 12, "pve2")
            ];

            var groups = NewVmSourceRules.IsoGroups(isos, "pve1");

            Assert.Multiple(() =>
            {
                Assert.That(groups.Select(g => g.Kind), Is.EqualTo(new[] { IsoKind.Linux, IsoKind.Windows, IsoKind.Other }));
                Assert.That(groups[0].Isos.Select(i => i.Name), Is.EqualTo(new[] { "debian-13.1.0-amd64-netinst.iso", "ubuntu-24.04.3-live-server-amd64.iso" }));
                Assert.That(groups[1].Isos.Select(i => i.Name), Is.EqualTo(new[] { "SWDVD9_WinSrvSTDCORE2025_French.ISO", "Win11_24H2_French_x64.iso" }));
                Assert.That(groups[2].Isos.Select(i => i.Name), Is.EqualTo(new[] { "pfSense-CE-2.8.0-RELEASE-amd64.iso" }));
                Assert.That(NewVmSourceRules.IsoGroups(isos, "pve3"), Is.Empty, "nœud sans ISO");
                Assert.That(NewVmSourceRules.DefaultIso(groups), Is.EqualTo(groups[0].Isos[0].VolId), "Linux d'office, même si un Windows est plus récent");
                Assert.That(NewVmSourceRules.DefaultIso([groups[1]]), Is.EqualTo(groups[1].Isos[0].VolId), "sans Linux : la plus récente");
                Assert.That(NewVmSourceRules.DefaultIso([]), Is.Null);
            });
        }

        void SystemOnNode_WhenTheNewNodeOffersTheSameSource_ShouldKeepIt()
        {
            CloudTemplateDto[] templates = [Template(9201, "tpl-debian-13", "debian-13", "2026-10-18", node: "pve1", shared: false)];
            NewVmIsoDto[] isos = [Iso("debian-13.1.0-amd64-netinst.iso", 100, "pve1"), Iso("Win2022_FR.iso", 200, "pve2")];

            Assert.Multiple(() =>
            {
                Assert.That(NewVmSourceRules.SystemOnNode(NewVmSystem.Iso, templates, isos, "pve1"), Is.EqualTo(NewVmSystem.Iso), "ISO gardée, image possible");
                Assert.That(NewVmSourceRules.SystemOnNode(NewVmSystem.Iso, templates, isos, "pve2"), Is.EqualTo(NewVmSystem.Iso));
                Assert.That(NewVmSourceRules.SystemOnNode(NewVmSystem.Iso, templates, isos, "pve3"), Is.EqualTo(NewVmSystem.Iso), "rien ailleurs : l'ISO d'office");
                Assert.That(NewVmSourceRules.SystemOnNode(NewVmSystem.Image, templates, isos, "pve1"), Is.EqualTo(NewVmSystem.Image));
                Assert.That(NewVmSourceRules.SystemOnNode(NewVmSystem.Image, templates, isos, "pve2"), Is.EqualTo(NewVmSystem.Iso), "pas d'image sur pve2");
                Assert.That(NewVmSourceRules.SystemOnNode(NewVmSystem.Template, templates, isos, "pve2"), Is.EqualTo(NewVmSystem.Template));
            });
        }

        void Images_WhenModelsAndHomeTemplatesAreMixed_ShouldKeepTheModelsNewestImageFirst()
        {
            CloudTemplateDto[] templates =
            [
                Template(9203, "tpl-rocky-9", "rocky-9", "2026-10-02"), Template(9010, "tpl-debian13-cloud"), Template(9201, "tpl-debian-13", "debian-13", "2026-10-18"),
                Template(9202, "tpl-ubuntu-2404", "ubuntu-2404", "2026-10-15"), Template(9100, "tpl-alma-maison")
            ];

            Assert.Multiple(() =>
            {
                Assert.That(NewVmSourceRules.Images(templates).Select(t => t.VmId), Is.EqualTo(new[] { 9201, 9202, 9203 }));
                Assert.That(NewVmSourceRules.Images(templates).Select(NewVmSourceRules.ImageLabel), Is.EqualTo(new[] { "Debian 13", "Ubuntu 24.04", "Rocky 9" }));
                Assert.That(NewVmSourceRules.HomeTemplates(templates).Select(t => t.Name), Is.EqualTo(new[] { "tpl-alma-maison", "tpl-debian13-cloud" }));
            });
        }

        void DefaultImage_WhenTheNewestIsLocalToAnotherNode_ShouldProposeTheNewestTheNodeCanClone()
        {
            CloudTemplateDto[] templates =
            [
                Template(9201, "tpl-debian-13", "debian-13", "2026-10-18", node: "pve2", shared: false), Template(9202, "tpl-ubuntu-2404", "ubuntu-2404", "2026-10-15")
            ];

            Assert.Multiple(() =>
            {
                Assert.That(NewVmSourceRules.DefaultImage(templates, "pve1"), Is.EqualTo(9202));
                Assert.That(NewVmSourceRules.DefaultImage(templates, "pve2"), Is.EqualTo(9201));
                Assert.That(NewVmSourceRules.DefaultSystem(templates, "pve1"), Is.EqualTo(NewVmSystem.Image));
            });
        }

        void ImageDay_WhenTheMarkIsMissing_ShouldFallBackToTheCreation()
        {
            var created = new DateTimeOffset(2026, 10, 12, 12, 0, 0, TimeSpan.Zero);

            Assert.Multiple(() =>
            {
                Assert.That(NewVmSourceRules.ImageDay(Template(1, "a", "debian-12", "2026-10-14") with { CreatedAt = created }), Is.EqualTo(new DateOnly(2026, 10, 14)));
                Assert.That(NewVmSourceRules.ImageDay(Template(1, "a", "debian-12") with { CreatedAt = created }), Is.EqualTo(DateOnly.FromDateTime(created.LocalDateTime)));
                Assert.That(NewVmSourceRules.ImageDay(Template(1, "a", "debian-12")), Is.Null);
            });
        }

        void NoImageText_WhenHomeTemplatesExist_ShouldPointToThemInsteadOfSayingThereIsNothing()
        {
            Assert.Multiple(() =>
            {
                Assert.That(NewVmSourceRules.NoImageText(0), Is.EqualTo("aucune image sur ce datacenter"));
                Assert.That(NewVmSourceRules.NoImageText(1), Does.Contain("Depuis un modèle"), "le template maison du Labo n'est plus ignoré");
            });
        }

        void ShownScripts_WhenChosenIsShownOrNone_ShouldKeepTheFirstFound()
        {
            HelperScriptDto[] found = [new() { Slug = "a" }, new() { Slug = "b" }, new() { Slug = "c" }];

            Assert.That(NewVmSourceRules.ShownScripts(found, new HelperScriptDto { Slug = "b" }, 2).Select(s => s.Slug), Is.EqualTo(new[] { "a", "b" }));
            Assert.That(NewVmSourceRules.ShownScripts(found, null, 2).Select(s => s.Slug), Is.EqualTo(new[] { "a", "b" }));
        }

        void SystemOnNode_WhenTheNewNodeHasNoIso_ShouldTakeTheImage()
        {
            CloudTemplateDto[] templates = [Template(9202, "tpl-ubuntu-2404", "ubuntu-2404", "2026-10-15")];

            Assert.That(NewVmSourceRules.SystemOnNode(NewVmSystem.Iso, templates, [Iso("debian-13.1.0-amd64-netinst.iso", 100, "pve1")], "pve2"),
                Is.EqualTo(NewVmSystem.Image));
        }

        void ShownScripts_WhenChosenIsNotShown_ShouldPutItFirst()
        {
            HelperScriptDto[] found = [new() { Slug = "a" }, new() { Slug = "b" }, new() { Slug = "c" }];

            Assert.That(NewVmSourceRules.ShownScripts(found, new HelperScriptDto { Slug = "z" }, 2).Select(s => s.Slug), Is.EqualTo(new[] { "z", "a", "b" }));
        }

        void DefaultSystem_WhenTheDatacenterHasNoImage_ShouldBeAReadyTemplateElseTheIso() =>
            Assert.Multiple(() =>
            {
                Assert.That(NewVmSourceRules.DefaultSystem([Template(9010, "tpl-debian13-cloud")], "pve1"), Is.EqualTo(NewVmSystem.Template), "prête à l'emploi d'office");
                Assert.That(NewVmSourceRules.DefaultSystem([Template(9010, "tpl-debian13-cloud") with { CloudInitDrive = false }], "pve1"), Is.EqualTo(NewVmSystem.Iso),
                    "à finir à la main : jamais d'office");
            });
    }
}
