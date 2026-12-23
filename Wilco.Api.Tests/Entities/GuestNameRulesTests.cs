using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Health "same name": VMs of a datacenter that bear the same name.</summary>
[TestFixture]
public sealed class GuestNameRulesTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Next_ShouldGiveTheFollowingFreeName", Next_ShouldGiveTheFollowingFreeName),
            ("CloneName_WhenSourceIsATemplate_ShouldDropItsPrefix", CloneName_WhenSourceIsATemplate_ShouldDropItsPrefix),
            ("Duplicates_WhenTwoGuestsShareAName_ShouldListThemByNumber", Duplicates_WhenTwoGuestsShareAName_ShouldListThemByNumber),
            ("Remark_WhenTemplatesShareTheName_ShouldBeARemarkUnlessTwoVmsRemain", Remark_WhenTemplatesShareTheName_ShouldBeARemarkUnlessTwoVmsRemain),
            ("Suggestion_WhenTheNameIsTaken_ShouldGiveTheNextFreeOneElseNothing", Suggestion_WhenTheNameIsTaken_ShouldGiveTheNextFreeOneElseNothing),
            ("Duplicates_WhenEveryNameIsUnique_ShouldBeEmpty", Duplicates_WhenEveryNameIsUnique_ShouldBeEmpty));

        void CloneName_WhenSourceIsATemplate_ShouldDropItsPrefix()
        {
            Assert.That(GuestNameRules.CloneName("tpl-alma9", true, []), Is.EqualTo("alma9"));
            Assert.That(GuestNameRules.CloneName("TPL_alma9", true, ["alma9"]), Is.EqualTo("alma10"));
            Assert.That(GuestNameRules.CloneName("alma9", true, []), Is.EqualTo("alma10"));
            Assert.That(GuestNameRules.CloneName("tpl-alma9", false, []), Is.EqualTo("tpl-alma10"));
        }

        void Next_ShouldGiveTheFollowingFreeName()
        {
            var fautes = new List<string>();
            foreach (var (name, used, expected) in Next_ShouldGiveTheFollowingFreeNameCases)
            {
                try { Check(name, used, expected); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({name}, {used}, {expected}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(string name, string[] used, string expected)
            {
                Assert.That(GuestNameRules.Next(name, used), Is.EqualTo(expected));
                Assert.That(GuestNameRules.FreeVariant("web1", ["web1", "WEB1-2"]), Is.EqualTo("web1-3"), "« -2 » pris, « -3 » proposé");
                Assert.That(GuestNameRules.FreeVariant("web1", ["web1"]), Is.EqualTo("web1-2"));
            }
        }

        void Duplicates_WhenTwoGuestsShareAName_ShouldListThemByNumber()
        {
            var duplicates = GuestNameRules.Duplicates(
            [
                Guest(103, "test-debian3"), Guest(102, "test-debian3"), Guest(104, "web"), Guest(105, "Web "), Guest(106, "db"), Guest(107, ""), Guest(108, " ")
            ]);

            Assert.Multiple(() =>
            {
                Assert.That(duplicates.Select(d => d.Name), Is.EqualTo(new[] { "test-debian3", "web" }), "casse et espaces ignorés, noms vides ignorés");
                Assert.That(duplicates[0].Guests.Select(g => g.VmId), Is.EqualTo(new[] { 102, 103 }));
                Assert.That(duplicates[1].Guests.Select(g => g.VmId), Is.EqualTo(new[] { 104, 105 }));
            });
        }

        void Remark_WhenTemplatesShareTheName_ShouldBeARemarkUnlessTwoVmsRemain()
        {
            var duplicates = GuestNameRules.Duplicates(
            [
                Guest(9000, "debian-12", true), Guest(9001, "debian-12", true), Guest(9002, "web", true), Guest(102, "web"),
                Guest(9003, "db", true), Guest(103, "db"), Guest(104, "db"), Guest(105, "app"), Guest(106, "app")
            ]);

            Assert.That(duplicates.Select(d => (d.Name, d.Remark)), Is.EqualTo(new[] { ("app", false), ("db", false), ("debian-12", true), ("web", true) }),
                "deux modèles, ou un modèle et une VM : remarque ; deux VM : avertissement");
        }

        void Suggestion_WhenTheNameIsTaken_ShouldGiveTheNextFreeOneElseNothing() =>
            Assert.Multiple(() =>
            {
                Assert.That(GuestNameRules.Suggestion("web-01", ["web-01", "web-02"]), Is.EqualTo("web-03"));
                Assert.That(GuestNameRules.Suggestion("web-04", ["web-01"]), Is.Null);
            });

        void Duplicates_WhenEveryNameIsUnique_ShouldBeEmpty() =>
            Assert.That(GuestNameRules.Duplicates([Guest(100, "a"), Guest(101, "b")]), Is.Empty);
    }

    private static readonly (string name, string[] used, string expected)[] Next_ShouldGiveTheFollowingFreeNameCases =
    [
        ("web-01", [], "web-02"),
        ("web-01", new[] { "web-01", "WEB-02" }, "web-03"),
        ("web-09", [], "web-10"),
        ("node7", [], "node8"),
        ("web", new[] { "web" }, "web-02"),
        ("tpl-app-cli", new[] { "tpl-app-cli", "tpl-app-cli-02" }, "tpl-app-cli-03"),
        ("  ", [], ""),
    ];

    private static GuestSummary Guest(int vmId, string name, bool template = false) =>
        new() { DatacenterId = "dc", DatacenterName = "DC", VmId = vmId, Name = name, Node = "pve1", IsTemplate = template };
}
