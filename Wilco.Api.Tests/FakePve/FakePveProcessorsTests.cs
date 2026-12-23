using System.Globalization;
using System.Text.Json;
using Entities.Models;
using Entities.Services;
using Wilco.Api.Proxmox;
using Wilco.FakePve;

namespace Wilco.Api.Tests.FakePve;

/// <summary>
///     Processors of the fake Proxmox, in the real format (cpuinfo with flags, capabilities/qemu/cpu): the presentable demo has Paris mixed,
///     Lyon and Metz homogeneous; the base set of the tests, EPYC Milan.
/// </summary>
[TestFixture]
public sealed class FakePveProcessorsTests
{
    private static CpuChoiceDto Choice(FakePveOptions options)
    {
        var state = new FakePveState(options);
        var hosts = Enumerable.Range(1, options.NodeCount).Select(i => string.Create(CultureInfo.InvariantCulture, $"{options.NodePrefix}-{i:00}")).Select(node =>
        {
            var (model, flags) = NodeParsers.CpuInfo(JsonSerializer.SerializeToElement(state.NodeStatus(node)));
            return new CpuHostFacts(node, model, flags, NodeParsers.CpuTypes(JsonSerializer.SerializeToElement(state.QemuCpuModels(node))));
        }).ToList();
        return CpuTypeRules.Choose(hosts);
    }

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("QemuCpuModels_ShouldUseTheRealFormat", QemuCpuModels_ShouldUseTheRealFormat),
            ("""Showcase_WhenEachCluster_ShouldGiveItsBestCommonCpuType (1, "x86-64-v4")""", () => Showcase_WhenEachCluster_ShouldGiveItsBestCommonCpuType(1, "x86-64-v4")),
            ("""Showcase_WhenEachCluster_ShouldGiveItsBestCommonCpuType (2, "Icelake-Server-noTSX")""", () => Showcase_WhenEachCluster_ShouldGiveItsBestCommonCpuType(2, "Icelake-Server-noTSX")),
            ("""Showcase_WhenEachCluster_ShouldGiveItsBestCommonCpuType (3, "EPYC-Milan")""", () => Showcase_WhenEachCluster_ShouldGiveItsBestCommonCpuType(3, "EPYC-Milan")),
            ("Base_WhenTests_ShouldBeEpycMilanEverywhere", Base_WhenTests_ShouldBeEpycMilanEverywhere));

        void QemuCpuModels_ShouldUseTheRealFormat()
        {
            var models = new FakePveState(new FakePveOptions { ClusterName = "pve-test", NodeCount = 3 }).QemuCpuModels("pve-node-01");

            Assert.That(models.Single(m => (string)m["name"]! == "x86-64-v3"), Is.EqualTo(new Dictionary<string, object?>
            {
                ["custom"] = 0, ["name"] = "x86-64-v3", ["vendor"] = "default"
            }));
        }

        void Showcase_WhenEachCluster_ShouldGiveItsBestCommonCpuType(int seed, string expected) =>
            Assert.That(Choice(new FakePveOptions { ClusterName = "pve-demo", Seed = seed, NodeCount = 3, Showcase = true }).Best, Is.EqualTo(expected));

        void Base_WhenTests_ShouldBeEpycMilanEverywhere() =>
            Assert.That(Choice(new FakePveOptions { ClusterName = "pve-test", NodeCount = 3 }).Best, Is.EqualTo("EPYC-Milan"));
    }
}
