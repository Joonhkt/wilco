using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>"Ask the AI" of the Load report: summary without real names or secrets, reading of the answer per axis, aliases restored.</summary>
[TestFixture]
public sealed class LoadAdviceRulesTests
{
    private static LoadReportDto Report() => new()
    {
        Datacenters =
        [
            new LoadDatacenterDto
            {
                DatacenterId = "dc-secret-id", DatacenterName = "Production Bordeaux", GuestsRead = 2, GuestsTotal = 2,
                Nodes = [new LoadVcpuDto { Node = "pve-node-11", Cores = 16 }, new LoadVcpuDto { Node = "pve1", Cores = 8 }],
                CpuGuests = [new LoadCpuGuestDto { VmId = 1, Name = "client-acme-sql", Node = "pve-node-11", VCpus = 8, PeakCores = 2.6 }],
                Hosts = [new LoadHostDto { Node = "pve-node-11", IowaitPeak = 0.12 }],
                Ceph = new LoadCephDto
                {
                    Installed = true, Health = "HEALTH_OK", RawUsed = 76, RawTotal = 100, Hosts = [new LoadCephHostDto { Name = "pve-node-11", Osds = 2, Total = 100, Used = 76 }],
                    Pools = [new LoadCephPoolDto { Name = "pool-acme", Size = 3 }]
                }
            }
        ]
    };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Summary_WhenReportHasNames_ShouldReplaceThemWithAliasesEverywhere", Summary_WhenReportHasNames_ShouldReplaceThemWithAliasesEverywhere),
            ("Summary_WhenARecommendationNamesAVmOutsideTheLists_ShouldMaskItToo", Summary_WhenARecommendationNamesAVmOutsideTheLists_ShouldMaskItToo),
            ("Parse_WhenAnswerByAxis_ShouldReadBulletsAndRestoreNames", Parse_WhenAnswerByAxis_ShouldReadBulletsAndRestoreNames),
            ("Parse_WhenTooManyOrTooLongBullets_ShouldCapThem", Parse_WhenTooManyOrTooLongBullets_ShouldCapThem),
            ("Validate_WhenNoAxis_ShouldRefuse", Validate_WhenNoAxis_ShouldRefuse),
            ("Summary_WhenNodeNamesShareAPrefix_ShouldNotCutTheLongerName", Summary_WhenNodeNamesShareAPrefix_ShouldNotCutTheLongerName),
            ("Summary_WhenFigures_ShouldCarryThemInUsedUnits", Summary_WhenFigures_ShouldCarryThemInUsedUnits),
            ("Parse_WhenAliasesOfDifferentLength_ShouldRestoreTheLongestFirst", Parse_WhenAliasesOfDifferentLength_ShouldRestoreTheLongestFirst),
            ("Parse_WhenNoUsableAnswer_ShouldReturnNoSection (null)", () => Parse_WhenNoUsableAnswer_ShouldReturnNoSection(null)),
            ("""Parse_WhenNoUsableAnswer_ShouldReturnNoSection ("")""", () => Parse_WhenNoUsableAnswer_ShouldReturnNoSection("")),
            ("""Parse_WhenNoUsableAnswer_ShouldReturnNoSection ("Je ne peux pas répondre.")""", () => Parse_WhenNoUsableAnswer_ShouldReturnNoSection("Je ne peux pas répondre.")));

        void Summary_WhenReportHasNames_ShouldReplaceThemWithAliasesEverywhere()
        {
            var report = Report();
            var recommendations = LoadRecommendationRules.Compute(report);

            var summary = LoadAdviceRules.Summary(report, recommendations);

            Assert.Multiple(() =>
            {
                Assert.That(summary.Text, Does.Not.Contain("Bordeaux").And.Not.Contain("pve-node-11").And.Not.Contain("client-acme-sql").And.Not.Contain("pool-acme").And.Not.Contain("dc-secret-id"));
                Assert.That(summary.Text, Does.Contain("node-1").And.Contain("vm-1").And.Contain("pool-1").And.Contain("[dc-1]"));
                Assert.That(summary.Aliases["node-1"], Is.EqualTo("pve-node-11"));
                Assert.That(summary.Aliases["vm-1"], Is.EqualTo("client-acme-sql"));
            });
        }

        void Summary_WhenARecommendationNamesAVmOutsideTheLists_ShouldMaskItToo()
        {
            // 12 oversized VMs: the list shows 10 of them (vCPU - peak gap); the recommendation (vCPU - need gap, 25% margin) cites
            // "secret-top", the 12th of the list.
            var guests = Enumerable.Range(2, 11).Select(i => new LoadCpuGuestDto { VmId = i, Name = $"vm-reelle-{i}", Node = "pve-node-11", VCpus = 8, PeakCores = 3.9 })
                .Append(new LoadCpuGuestDto { VmId = 1, Name = "secret-top", Node = "pve-node-11", VCpus = 8, PeakCores = 3.95 }).ToList();
            var report = Report() with { Datacenters = [Report().Datacenters[0] with { CpuGuests = guests }] };
            var recommendations = LoadRecommendationRules.Compute(report);

            var summary = LoadAdviceRules.Summary(report, recommendations);

            Assert.Multiple(() =>
            {
                Assert.That(recommendations.Any(r => r.Gesture.Contains("secret-top", StringComparison.Ordinal)), Is.True, "cas couvert : la recommandation la nomme");
                Assert.That(summary.Text, Does.Not.Contain("secret-top"));
                Assert.That(summary.Text, Does.Not.Contain("vm-reelle-"));
            });
        }

        void Parse_WhenAnswerByAxis_ShouldReadBulletsAndRestoreNames()
        {
            const string answer = "## Cpu\n- Réduire vm-1 de 8 à 4 vCPU : pic à 2,6\n- Décaler les sauvegardes\n\n## Ram\n* Passer node-1 à 128 Gio\n\n## Network\n- ignoré, non demandé";
            var aliases = new Dictionary<string, string> { ["vm-1"] = "client-acme-sql", ["node-1"] = "pve-node-11" };

            var sections = LoadAdviceRules.Parse(answer, [LoadRecAxis.Ram, LoadRecAxis.Cpu], aliases);

            Assert.Multiple(() =>
            {
                Assert.That(sections.Select(s => s.Axis), Is.EqualTo(new[] { LoadRecAxis.Cpu, LoadRecAxis.Ram }));
                Assert.That(sections[0].Items, Is.EqualTo(new[] { "Réduire client-acme-sql de 8 à 4 vCPU : pic à 2,6", "Décaler les sauvegardes" }));
                Assert.That(sections[1].Items, Is.EqualTo(new[] { "Passer pve-node-11 à 128 Gio" }));
            });
        }

        void Parse_WhenTooManyOrTooLongBullets_ShouldCapThem()
        {
            var answer = "## Storage\n" + string.Join('\n', Enumerable.Range(0, 9).Select(i => "- " + new string('x', 400)));

            var section = LoadAdviceRules.Parse(answer, [LoadRecAxis.Storage]).Single();

            Assert.Multiple(() =>
            {
                Assert.That(section.Items, Has.Count.EqualTo(LoadAdviceRules.MaxItemsPerAxis));
                Assert.That(section.Items[0], Has.Length.EqualTo(LoadAdviceRules.MaxItemLength));
            });
        }

        void Validate_WhenNoAxis_ShouldRefuse()
        {
            Assert.Multiple(() =>
            {
                Assert.That(LoadAdviceRules.Validate(new AiLoadAdviceRequest { Axes = [] }), Is.Not.Null);
                Assert.That(LoadAdviceRules.Validate(new AiLoadAdviceRequest { Axes = [LoadRecAxis.Cpu] }), Is.Null);
            });
        }

        void Summary_WhenNodeNamesShareAPrefix_ShouldNotCutTheLongerName()
        {
            var summary = LoadAdviceRules.Summary(Report(), []);

            Assert.That(summary.Aliases.Values, Is.SupersetOf(new[] { "pve-node-11", "pve1" }));
            Assert.That(summary.Text, Does.Not.Contain("pve"));
        }

        void Summary_WhenFigures_ShouldCarryThemInUsedUnits()
        {
            var text = LoadAdviceRules.Summary(Report(), []).Text;

            Assert.That(text, Does.Contain("16 cœurs").And.Contain("8 vCPU ; pic 2.6").And.Contain("occupé à 76 %").And.Contain("3 copies"));
        }

        void Parse_WhenAliasesOfDifferentLength_ShouldRestoreTheLongestFirst()
        {
            var aliases = new Dictionary<string, string> { ["node-1"] = "a", ["node-12"] = "b" };

            Assert.That(LoadAdviceRules.Restore("node-12 et node-1.", aliases), Is.EqualTo("b et a."));
        }

        void Parse_WhenNoUsableAnswer_ShouldReturnNoSection(string? answer) =>
            Assert.That(LoadAdviceRules.Parse(answer, [LoadRecAxis.Cpu]), Is.Empty);
    }
}
