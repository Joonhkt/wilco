using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>"Ask the AI" of a capacity tile: the prompt carries the figures of the axis, talks capacity and never health.</summary>
[TestFixture]
public sealed class LoadCapacityAdviceRulesTests
{
    private static LoadFillDto Fill(LoadAxis axis, double p95 = 82) => new()
    {
        Axis = axis, Average = 60, P95 = p95, Max = 91, Used = axis is LoadAxis.Ram or LoadAxis.Storage ? 80 * 1073741824d : 32, Total = axis is LoadAxis.Ram or LoadAxis.Storage ? 100 * 1073741824d : 40,
        Verdict = LoadVerdict.Short, VerdictText = "Manque de " + axis, ProjectionText = axis + " : plein dans ~4 mois", MonthsToFull = 4,
        Missing = axis is LoadAxis.Ram or LoadAxis.Storage ? 12 * 1073741824d : 6
    };

    private static (LoadReportDto Report, LoadDatacenterDto Dc, LoadCapacityDto Capacity) Data()
    {
        LoadFillDto[] axes = [Fill(LoadAxis.Cpu), Fill(LoadAxis.Ram), Fill(LoadAxis.Storage), Fill(LoadAxis.Iowait, 7)];
        var capacity = new LoadCapacityDto
        {
            Axes = axes,
            Hosts = [new LoadCapacityHostDto { Node = "pve-secret", Axes = axes }],
            N1 = new LoadN1Dto { Node = "pve-secret", Fits = false, ThreadsLeft = 20, CpuUsedP95 = 24, CpuPercent = 120, CpuMissing = 4, RamLeft = 60 * 1073741824d, RamAllocatedRunning = 80 * 1073741824d, RamPercent = 133, RamMissing = 20 * 1073741824d },
            Limits =
            [
                new LoadLimitDto { Kind = LoadLimitKind.HostCpu, Finding = "CPU de pve-secret saturé", Measure = 85, Threshold = 80, Unit = "%", Nodes = ["pve-secret"] },
                new LoadLimitDto { Kind = LoadLimitKind.RamOvercommit, Finding = "RAM surallouée", Measure = 120, Threshold = 100, Unit = "%", Nodes = ["pve-secret"] }
            ]
        };
        var dc = new LoadDatacenterDto { DatacenterId = "d1", DatacenterName = "Prod", Nodes = [new LoadVcpuDto { Node = "pve-secret" }], Capacity = capacity };
        return (new LoadReportDto { Datacenters = [dc] }, dc, capacity);
    }

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("""Summary_WhenAxisAsked_ShouldCarryItsFiguresMaskedAndWithoutHealth (LoadAxis.Cpu, "threads utilisés sur 40", "manque 6 threads")""", () => Summary_WhenAxisAsked_ShouldCarryItsFiguresMaskedAndWithoutHealth(LoadAxis.Cpu, "threads utilisés sur 40", "manque 6 threads")),
            ("""Summary_WhenAxisAsked_ShouldCarryItsFiguresMaskedAndWithoutHealth (LoadAxis.Ram, "80 Gio utilisés sur 100", "manque 12 Gio")""", () => Summary_WhenAxisAsked_ShouldCarryItsFiguresMaskedAndWithoutHealth(LoadAxis.Ram, "80 Gio utilisés sur 100", "manque 12 Gio")),
            ("""Summary_WhenAxisAsked_ShouldCarryItsFiguresMaskedAndWithoutHealth (LoadAxis.Storage, "80 Gio utilisés sur 100", "plein dans ~4 mois")""", () => Summary_WhenAxisAsked_ShouldCarryItsFiguresMaskedAndWithoutHealth(LoadAxis.Storage, "80 Gio utilisés sur 100", "plein dans ~4 mois")),
            ("""Summary_WhenAxisAsked_ShouldCarryItsFiguresMaskedAndWithoutHealth (LoadAxis.Iowait, "p95 7 %", "Manque de Iowait")""", () => Summary_WhenAxisAsked_ShouldCarryItsFiguresMaskedAndWithoutHealth(LoadAxis.Iowait, "p95 7 %", "Manque de Iowait")),
            ("ConversationRequest_WhenCapacityShown_ShouldCarryFourAxesAliasesAndNamesToMask", ConversationRequest_WhenCapacityShown_ShouldCarryFourAxesAliasesAndNamesToMask),
            ("ConversationRequest_WhenCapacityShown_ShouldGiveTheRealNameOfEachAlias", ConversationRequest_WhenCapacityShown_ShouldGiveTheRealNameOfEachAlias),
            ("Parse_WhenBulletsAndAlias_ShouldRestoreNamesAndKeepFourLines", Parse_WhenBulletsAndAlias_ShouldRestoreNamesAndKeepFourLines),
            ("Summary_WhenCpuAxis_ShouldCarryNodeDownAndCpuLimitsOnly", Summary_WhenCpuAxis_ShouldCarryNodeDownAndCpuLimitsOnly),
            ("Validate_WhenNoDatacenterOrUnknownAxis_ShouldRefuse", Validate_WhenNoDatacenterOrUnknownAxis_ShouldRefuse),
            ("ConversationRequest_WhenNoCapacity_ShouldBeNull", ConversationRequest_WhenNoCapacity_ShouldBeNull));

        void Summary_WhenAxisAsked_ShouldCarryItsFiguresMaskedAndWithoutHealth(LoadAxis axis, string first, string second)
        {
            var (report, dc, capacity) = Data();

            var summary = LoadCapacityAdviceRules.Summary(report, dc, capacity, axis);
            var prompt = LoadCapacityAdviceRules.UserPrompt(summary, axis);

            Assert.Multiple(() =>
            {
                Assert.That(prompt, Does.Contain(first).And.Contain(second).And.Contain("p95"));
                Assert.That(prompt, Does.Not.Contain("pve-secret").And.Not.Contain("Prod"));
                Assert.That(prompt, Does.Contain("node-1"));
                Assert.That(prompt.ToLowerInvariant(), Does.Not.Contain("santé"));
                Assert.That(LoadCapacityAdviceRules.SystemPrompt, Does.Contain("capacité").And.Contain("ni de santé"));
            });
        }

        void ConversationRequest_WhenCapacityShown_ShouldCarryFourAxesAliasesAndNamesToMask()
        {
            var (report, _, _) = Data();

            var request = LoadCapacityAdviceRules.ConversationRequest(report);

            Assert.Multiple(() =>
            {
                Assert.That(request, Is.Not.Null);
                Assert.That(request!.Text, Does.Contain("CPU (threads)").Or.Contain("Cluster :").And.Contain("Si un nœud tombe").And.Contain("node-1"));
                Assert.That(request.Text, Does.Not.Contain("pve-secret"));
                Assert.That(request.Names, Does.Contain("Prod").And.Contain("pve-secret"));
                Assert.That(AiExplainRules.Validate(request), Is.Null);
            });
        }

        void ConversationRequest_WhenCapacityShown_ShouldGiveTheRealNameOfEachAlias()
        {
            var (report, _, _) = Data();

            var request = LoadCapacityAdviceRules.ConversationRequest(report)!;

            Assert.Multiple(() =>
            {
                Assert.That(request.Aliases, Does.ContainKey("node-1"));
                Assert.That(request.Aliases.Values, Does.Contain("pve-secret"));
                Assert.That(request.Aliases.Keys.All(a => request.Text.Contains(a, StringComparison.Ordinal)), Is.True);
            });
        }

        void Parse_WhenBulletsAndAlias_ShouldRestoreNamesAndKeepFourLines()
        {
            var (report, dc, capacity) = Data();
            var summary = LoadCapacityAdviceRules.Summary(report, dc, capacity, LoadAxis.Ram);

            var items = LoadCapacityAdviceRules.Parse("- Ajouter 12 Gio sur node-1\n- b\n- c\n- d\n- e", summary.Aliases);

            Assert.Multiple(() =>
            {
                Assert.That(items, Has.Count.EqualTo(LoadCapacityAdviceRules.MaxItems));
                Assert.That(items[0], Is.EqualTo("Ajouter 12 Gio sur pve-secret"));
            });
        }

        void Summary_WhenCpuAxis_ShouldCarryNodeDownAndCpuLimitsOnly()
        {
            var (report, dc, capacity) = Data();

            var text = LoadCapacityAdviceRules.Summary(report, dc, capacity, LoadAxis.Cpu).Text;

            Assert.Multiple(() =>
            {
                Assert.That(text, Does.Contain("Si un nœud tombe").And.Contain("CPU de node-1 saturé"));
                Assert.That(text, Does.Not.Contain("RAM surallouée"));
            });
        }

        void Validate_WhenNoDatacenterOrUnknownAxis_ShouldRefuse()
        {
            Assert.Multiple(() =>
            {
                Assert.That(LoadCapacityAdviceRules.Validate(new AiCapacityAdviceRequest { Datacenter = "d1", Axis = LoadAxis.Ram }), Is.Null);
                Assert.That(LoadCapacityAdviceRules.Validate(new AiCapacityAdviceRequest { Datacenter = " " }), Is.Not.Null);
                Assert.That(LoadCapacityAdviceRules.Validate(new AiCapacityAdviceRequest { Datacenter = "d1", Axis = (LoadAxis)9 }), Is.Not.Null);
            });
        }

        void ConversationRequest_WhenNoCapacity_ShouldBeNull() =>
            Assert.That(LoadCapacityAdviceRules.ConversationRequest(new LoadReportDto()), Is.Null);
    }
}
