using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Validation;

namespace Wilco.Api.Tests.Entities;

/// <summary>Node tuning: script response to "facts", wanted governor and gap, offered choices, labels.</summary>
[TestFixture]
public sealed class NodeTuningRulesTests
{
    private const string Facts = """
                                 version=2
                                 node=pve-node-03
                                 product=pve
                                 governor=powersave
                                 governors=conservative ondemand userspace powersave performance schedutil
                                 governor-boot=
                                 nag=present
                                 """;

    [TestCase("net-back=held 1790000000 1790000090 timer", NodeNetworkReturn.Waiting, false)]
    [TestCase("net-back=held 1790000000 0 alone", NodeNetworkReturn.Alone, false)]
    [TestCase("net-back=held 1790000000 1790000090 trying", NodeNetworkReturn.Trying, false)]
    [TestCase("net-back=held 1790000000 1790000090 stuck\nrepos=pending", NodeNetworkReturn.Stuck, true)]
    [TestCase("net-back=back 1790000090 boot", NodeNetworkReturn.Back, false)]
    [TestCase("net-back=none", NodeNetworkReturn.None, false)]
    [TestCase("nag=removed", NodeNetworkReturn.None, false)]
    public void ParseFacts_WhenTheScriptSaysWhatIsStillWaiting_ShouldReadIt(string lines, NodeNetworkReturn network, bool repos)
    {
        var facts = NodeTuningRules.ParseFacts($"version=1.0.0\n{lines}\n")!;

        Assert.That((facts.NetworkReturn, facts.ReposPending), Is.EqualTo((network, repos)));
    }

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Governor_ShouldAcceptOnlyAKernelGovernorName", Governor_ShouldAcceptOnlyAKernelGovernorName),
            ("ParseFacts_WhenTheScriptAnswers_ShouldReadEveryValue", ParseFacts_WhenTheScriptAnswers_ShouldReadEveryValue),
            ("Labels_ShouldBeInFrenchForEveryStateAndKnownGovernor", Labels_ShouldBeInFrenchForEveryStateAndKnownGovernor),
            ("ParseFacts_WhenTheNodeHasNoCpufreqAndAnUnknownNagFile_ShouldSaySo", ParseFacts_WhenTheNodeHasNoCpufreqAndAnUnknownNagFile_ShouldSaySo),
            ("Refusal_ShouldExplainAGovernorTheNodeDoesNotOffer", Refusal_ShouldExplainAGovernorTheNodeDoesNotOffer),
            ("Choices_ShouldPutPerformanceFirstThenTheKnownOnesThenTheOthers", Choices_ShouldPutPerformanceFirstThenTheKnownOnesThenTheOthers),
            ("Deviates_WhenTheNodeIsNotTunable_ShouldBeFalse", Deviates_WhenTheNodeIsNotTunable_ShouldBeFalse),
            ("""Deviates_ShouldNeedAWantedGovernorThatTheNodeOffers ("powersave", "performance", true)""", () => Deviates_ShouldNeedAWantedGovernorThatTheNodeOffers("powersave", "performance", true)),
            ("""Deviates_ShouldNeedAWantedGovernorThatTheNodeOffers ("performance", "performance", false)""", () => Deviates_ShouldNeedAWantedGovernorThatTheNodeOffers("performance", "performance", false)),
            ("""Deviates_ShouldNeedAWantedGovernorThatTheNodeOffers ("powersave", "powersave", false)""", () => Deviates_ShouldNeedAWantedGovernorThatTheNodeOffers("powersave", "powersave", false)),
            ("""Deviates_ShouldNeedAWantedGovernorThatTheNodeOffers ("powersave", "turbo", false)""", () => Deviates_ShouldNeedAWantedGovernorThatTheNodeOffers("powersave", "turbo", false)),
            ("""ParseFacts_WhenItIsNotTheScriptAnswer_ShouldBeNull ("commande refusée : facts\n")""", () => ParseFacts_WhenItIsNotTheScriptAnswer_ShouldBeNull("commande refusée : facts\n")),
            ("""ParseFacts_WhenItIsNotTheScriptAnswer_ShouldBeNull ("wilco-maint 1 pve1\n")""", () => ParseFacts_WhenItIsNotTheScriptAnswer_ShouldBeNull("wilco-maint 1 pve1\n")),
            ("ParseFacts_WhenTheVersionIsUnreadable_ShouldBeOlderThanEveryScript", () => Assert.That(NodeTuningRules.ParseFacts("version=abc\n")?.Version, Is.EqualTo(NodeScriptVersion.Garbage))),
            ("ParseFacts_WhenTheVersionIsWilcos_ShouldReadIt", () => Assert.That(NodeTuningRules.ParseFacts("version=0.50.1.1\n")?.Version, Is.EqualTo(NodeScriptVersion.Of(0, 50, 1, 1)))),
            ("""ParseFacts_WhenItIsNotTheScriptAnswer_ShouldBeNull ("")""", () => ParseFacts_WhenItIsNotTheScriptAnswer_ShouldBeNull("")),
            ("""Wanted_ShouldPreferTheNodeChoiceThenTheSetting (null, null, "performance")""", () => Wanted_ShouldPreferTheNodeChoiceThenTheSetting(null, null, "performance")),
            ("""Wanted_ShouldPreferTheNodeChoiceThenTheSetting (null, "", "performance")""", () => Wanted_ShouldPreferTheNodeChoiceThenTheSetting(null, "", "performance")),
            ("""Wanted_ShouldPreferTheNodeChoiceThenTheSetting (null, "schedutil", "schedutil")""", () => Wanted_ShouldPreferTheNodeChoiceThenTheSetting(null, "schedutil", "schedutil")),
            ("""Wanted_ShouldPreferTheNodeChoiceThenTheSetting ("powersave", "performance", "powersave")""", () => Wanted_ShouldPreferTheNodeChoiceThenTheSetting("powersave", "performance", "powersave")));

        void Governor_ShouldAcceptOnlyAKernelGovernorName()
        {
            (string? governor, bool valid)[] table =
            [
                ("performance", true),
                ("schedutil", true),
                ("my_gov2", true),
                ("", false),
                (null, false),
                ("Performance", false),
                ("x; reboot", false),
                ("performance powersave", false),
            ];
            var fautes = new List<string>();
            foreach (var (governor, valid) in table)
                try { Governor_ShouldAcceptOnlyAKernelGovernorNameCas(governor, valid); }
                catch (Exception ecart) when (Scenarios.EstUneFaute(ecart)) { fautes.Add($"({governor}, {valid}) : {ecart.Message}"); }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void ParseFacts_WhenTheScriptAnswers_ShouldReadEveryValue()
        {
            var facts = NodeTuningRules.ParseFacts(Facts.Replace("\r\n", "\n", StringComparison.Ordinal));

            Assert.Multiple(() =>
            {
                Assert.That(facts, Is.Not.Null);
                Assert.That(facts!.Version, Is.EqualTo(2));
                Assert.That(facts.Node, Is.EqualTo("pve-node-03"));
                Assert.That(facts.Product, Is.EqualTo("pve"));
                Assert.That(facts.Governor, Is.EqualTo("powersave"));
                Assert.That(facts.Governors, Is.EqualTo(new[] { "conservative", "ondemand", "userspace", "powersave", "performance", "schedutil" }));
                Assert.That(facts.BootGovernor, Is.Null, "aucun service posé");
                Assert.That(facts.Nag, Is.EqualTo(SubscriptionNagState.Present));
            });
        }

        void Labels_ShouldBeInFrenchForEveryStateAndKnownGovernor()
        {
            Assert.Multiple(() =>
            {
                Assert.That(NodeTuningRules.NagLabel(SubscriptionNagState.Removed), Is.EqualTo("retiré"));
                Assert.That(NodeTuningRules.NagLabel(SubscriptionNagState.Present), Is.EqualTo("présent"));
                Assert.That(NodeTuningRules.NagLabel(SubscriptionNagState.Unknown), Is.EqualTo("inconnu"));
                Assert.That(NodeTuningRules.KnownGovernors.Select(NodeTuningRules.GovernorHint), Has.None.Empty);
                Assert.That(NodeTuningRules.GovernorHint("custom"), Is.Empty);
                Assert.That(Enum.GetValues<NodeSshScriptState>().Select(s => NodeTuningRules.ScriptLabel(s, 1)), Is.Unique.And.None.Empty);
                Assert.That(NodeTuningRules.ScriptLabel(NodeSshScriptState.Reinstall, 1), Does.Contain("recoller"));
            });
        }

        void ParseFacts_WhenTheNodeHasNoCpufreqAndAnUnknownNagFile_ShouldSaySo()
        {
            var facts = NodeTuningRules.ParseFacts("motd\nversion=3\nnode=pbs\nproduct=pbs\ngovernor=\ngovernors=\ngovernor-boot=\nnag=unknown\nnew-key=1\n");

            Assert.Multiple(() =>
            {
                Assert.That(facts!.Version, Is.EqualTo(3));
                Assert.That(facts.Governor, Is.Null);
                Assert.That(facts.Governors, Is.Empty);
                Assert.That(NodeTuningRules.Tunable(facts), Is.False);
                Assert.That(facts.Nag, Is.EqualTo(SubscriptionNagState.Unknown));
            });
        }

        void Refusal_ShouldExplainAGovernorTheNodeDoesNotOffer()
        {
            var facts = new NodeFacts { Version = 2, Governor = "powersave", Governors = ["performance", "powersave"] };

            Assert.Multiple(() =>
            {
                Assert.That(NodeTuningRules.Refusal(facts, "performance", "pve1"), Is.Null);
                Assert.That(NodeTuningRules.Refusal(facts, "schedutil", "pve1"),
                    Is.EqualTo(string.Format(CultureInfo.CurrentCulture, Messages.NodeTuning_GovernorUnavailable, "schedutil", "pve1", "performance, powersave")));
                Assert.That(NodeTuningRules.Refusal(new NodeFacts { Version = 2 }, "performance", "pve1"), Is.EqualTo(string.Format(CultureInfo.CurrentCulture, Messages.NodeTuning_NotTunable, "pve1")));
            });
        }

        void Choices_ShouldPutPerformanceFirstThenTheKnownOnesThenTheOthers()
        {
            var facts = new NodeFacts { Version = 2, Governor = "powersave", Governors = ["custom", "powersave", "schedutil", "performance"] };

            Assert.Multiple(() =>
            {
                Assert.That(NodeTuningRules.Choices(facts), Is.EqualTo(new[] { "performance", "schedutil", "powersave", "custom" }));
                Assert.That(NodeTuningRules.Choices(null), Is.Empty);
            });
        }

        void Deviates_WhenTheNodeIsNotTunable_ShouldBeFalse()
        {
            Assert.Multiple(() =>
            {
                Assert.That(NodeTuningRules.Deviates(null, "performance"), Is.False);
                Assert.That(NodeTuningRules.Deviates(new NodeFacts { Version = 2 }, "performance"), Is.False);
            });
        }

        void Deviates_ShouldNeedAWantedGovernorThatTheNodeOffers(string current, string wanted, bool expected)
        {
            var facts = new NodeFacts { Version = 2, Governor = current, Governors = ["performance", "powersave"] };

            Assert.That(NodeTuningRules.Deviates(facts, wanted), Is.EqualTo(expected));
        }

        void ParseFacts_WhenItIsNotTheScriptAnswer_ShouldBeNull(string output) =>
            Assert.That(NodeTuningRules.ParseFacts(output), Is.Null);

        void Wanted_ShouldPreferTheNodeChoiceThenTheSetting(string? chosen, string? setting, string expected) =>
            Assert.That(NodeTuningRules.Wanted(chosen, setting), Is.EqualTo(expected));
    }

    private static void Governor_ShouldAcceptOnlyAKernelGovernorNameCas(string? governor, bool valid) =>
        Assert.That(NodeValidator.Governor(governor) is null, Is.EqualTo(valid));
}
