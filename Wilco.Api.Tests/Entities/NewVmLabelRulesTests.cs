using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>"New VM" labels moved out of the page: ISO, VNets, nodes, CPU type.</summary>
[TestFixture]
public sealed class NewVmLabelRulesTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("CpuOptions_WhenSeveralHosts_ShouldMarkTheBestAndWarnOnHost", CpuOptions_WhenSeveralHosts_ShouldMarkTheBestAndWarnOnHost),
            ("IsoMeta_WhenAddedYesterday_ShouldShowSizeAndAge", IsoMeta_WhenAddedYesterday_ShouldShowSizeAndAge),
            ("NodeTitle_WhenNodeGiven_ShouldShowFreeRamAndVcpu", NodeTitle_WhenNodeGiven_ShouldShowFreeRamAndVcpu),
            ("VnetLabel_WhenAliasTagAndPrefix_ShouldJoinThemAll", VnetLabel_WhenAliasTagAndPrefix_ShouldJoinThemAll),
            ("CpuText_WhenAHostIsUnread_ShouldNameIt", CpuText_WhenAHostIsUnread_ShouldNameIt),
            ("""IsoGroupName_WhenKindGiven_ShouldNameTheGroup (IsoKind.Linux, "Linux")""", () => IsoGroupName_WhenKindGiven_ShouldNameTheGroup(IsoKind.Linux, "Linux")),
            ("""IsoGroupName_WhenKindGiven_ShouldNameTheGroup (IsoKind.Windows, "Windows")""", () => IsoGroupName_WhenKindGiven_ShouldNameTheGroup(IsoKind.Windows, "Windows")),
            ("""IsoGroupName_WhenKindGiven_ShouldNameTheGroup (IsoKind.Other, "Autres")""", () => IsoGroupName_WhenKindGiven_ShouldNameTheGroup(IsoKind.Other, "Autres")),
            ("IsoMeta_WhenDateUnknown_ShouldShowTheSizeOnly", IsoMeta_WhenDateUnknown_ShouldShowTheSizeOnly),
            ("VnetLabel_WhenAliasIsTheNameAndNoNetwork_ShouldShowTheNameOnly", VnetLabel_WhenAliasIsTheNameAndNoNetwork_ShouldShowTheNameOnly),
            ("CpuText_WhenChosenByHand_ShouldSaySo", CpuText_WhenChosenByHand_ShouldSaySo),
            ("""CpuText_WhenAllHostsRead_ShouldCountThem (1, "CPU : x86-64-v3, le meilleur pour le nœud")""", () => CpuText_WhenAllHostsRead_ShouldCountThem(1, "CPU : x86-64-v3, le meilleur pour le nœud")),
            ("""CpuText_WhenAllHostsRead_ShouldCountThem (3, "CPU : x86-64-v3, le meilleur commun aux 3 nœuds")""", () => CpuText_WhenAllHostsRead_ShouldCountThem(3, "CPU : x86-64-v3, le meilleur commun aux 3 nœuds")),
            ("CpuOptions_WhenOneHost_ShouldCallHostTheNodeProcessor", CpuOptions_WhenOneHost_ShouldCallHostTheNodeProcessor));

        void CpuOptions_WhenSeveralHosts_ShouldMarkTheBestAndWarnOnHost()
        {
            var options = NewVmLabelRules.CpuOptions(new CpuChoiceDto { Best = "x86-64-v3", Hosts = 2, Choices = ["x86-64-v3", "x86-64-v2-AES"] });

            Assert.That(options.Select(o => (o.Value, o.Hint)), Is.EqualTo(new[]
            {
                ("x86-64-v3", (string?)"conseillé"), ("x86-64-v2-AES", null), (CpuTypeRules.Host, "bloque la migration vers un nœud différent")
            }));
        }

        void IsoMeta_WhenAddedYesterday_ShouldShowSizeAndAge()
        {
            var now = new DateTimeOffset(2026, 10, 26, 12, 0, 0, TimeSpan.Zero);
            var iso = new NewVmIsoDto { Size = 1L << 30, CTime = now.AddDays(-1).ToUnixTimeSeconds() };

            Assert.That(NewVmLabelRules.IsoMeta(iso, now), Is.EqualTo($"{DisplayFormat.Bytes(1L << 30)} · hier"));
        }

        void NodeTitle_WhenNodeGiven_ShouldShowFreeRamAndVcpu()
        {
            var node = new NewVmNodeDto { MemTotal = 64L << 30, MemUsed = 16L << 30, AllocatedCores = 40, Cores = 16 };

            Assert.That(NewVmLabelRules.NodeTitle(node), Is.EqualTo($"{DisplayFormat.Bytes(48L << 30)} de RAM libres · 40 vCPU attribués pour 16 cœurs"));
        }

        void VnetLabel_WhenAliasTagAndPrefix_ShouldJoinThemAll() =>
            Assert.That(NewVmLabelRules.VnetLabel(new NewVmVnetDto { Name = "v1253", Alias = "dmz", Tag = 253, Prefix = "198.51.100" }),
                Is.EqualTo("v1253 · dmz · VLAN 253 · 198.51.100.x"));

        void CpuText_WhenAHostIsUnread_ShouldNameIt() =>
            Assert.That(NewVmLabelRules.CpuText(null, new CpuChoiceDto { Best = "x86-64-v2-AES", Hosts = 3, Unread = "pve2" }),
                Is.EqualTo("CPU : x86-64-v2-AES, d'office (pve2 non lu)"));

        void IsoGroupName_WhenKindGiven_ShouldNameTheGroup(IsoKind kind, string expected) =>
            Assert.That(NewVmLabelRules.IsoGroupName(kind), Is.EqualTo(expected));

        void IsoMeta_WhenDateUnknown_ShouldShowTheSizeOnly() =>
            Assert.That(NewVmLabelRules.IsoMeta(new NewVmIsoDto { Size = 650L << 20 }, DateTimeOffset.Now), Is.EqualTo(DisplayFormat.Bytes(650L << 20)));

        void VnetLabel_WhenAliasIsTheNameAndNoNetwork_ShouldShowTheNameOnly() =>
            Assert.That(NewVmLabelRules.VnetLabel("v12", "v12", null, null), Is.EqualTo("v12"));

        void CpuText_WhenChosenByHand_ShouldSaySo() =>
            Assert.That(NewVmLabelRules.CpuText("host", new CpuChoiceDto { Best = "x86-64-v3", Hosts = 3 }), Is.EqualTo("CPU : host, choisi à la main"));

        void CpuText_WhenAllHostsRead_ShouldCountThem(int hosts, string expected) =>
            Assert.That(NewVmLabelRules.CpuText(null, new CpuChoiceDto { Best = "x86-64-v3", Hosts = hosts }), Is.EqualTo(expected));

        void CpuOptions_WhenOneHost_ShouldCallHostTheNodeProcessor() =>
            Assert.That(NewVmLabelRules.CpuOptions(new CpuChoiceDto { Hosts = 1 }).Single().Hint, Is.EqualTo("le processeur du nœud"));
    }
}
