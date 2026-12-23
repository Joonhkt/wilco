using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class OsMajorRulesTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Label_WhenNameRead_ShouldKeepFamilyAndMajorVersion", Label_WhenNameRead_ShouldKeepFamilyAndMajorVersion),
            ("Matches_WhenFilterSet_ShouldKeepThatSystemOnly", Matches_WhenFilterSet_ShouldKeepThatSystemOnly),
            ("Matches_WhenSeveralSystems_ShouldKeepTheUnion", Matches_WhenSeveralSystems_ShouldKeepTheUnion),
            ("ParseAndFormat_WhenSeveralSystems_ShouldRoundTripSorted", ParseAndFormat_WhenSeveralSystems_ShouldRoundTripSorted),
            ("WithCurrent_WhenFilterIsNotAnOption_ShouldAddItWithZeroMachines", WithCurrent_WhenFilterIsNotAnOption_ShouldAddItWithZeroMachines),
            ("Options_WhenMixed_ShouldSortAndCountWithUnknownLast", Options_WhenMixed_ShouldSortAndCountWithUnknownLast),
            ("WithCurrent_WhenNoFilterOrKnownOption_ShouldKeepOptions (null)", () => WithCurrent_WhenNoFilterOrKnownOption_ShouldKeepOptions(null)),
            ("""WithCurrent_WhenNoFilterOrKnownOption_ShouldKeepOptions ("")""", () => WithCurrent_WhenNoFilterOrKnownOption_ShouldKeepOptions("")),
            ("""WithCurrent_WhenNoFilterOrKnownOption_ShouldKeepOptions ("Debian 12")""", () => WithCurrent_WhenNoFilterOrKnownOption_ShouldKeepOptions("Debian 12")),
            ("WithCurrent_WhenSeveralFiltersMissing_ShouldAddEachWithZeroMachines", WithCurrent_WhenSeveralFiltersMissing_ShouldAddEachWithZeroMachines),
            ("Label_WhenNothingRead_ShouldBeNull (null)", () => Label_WhenNothingRead_ShouldBeNull(null)),
            ("""Label_WhenNothingRead_ShouldBeNull ("")""", () => Label_WhenNothingRead_ShouldBeNull("")),
            ("""Label_WhenNothingRead_ShouldBeNull ("   ")""", () => Label_WhenNothingRead_ShouldBeNull("   ")));

        void Label_WhenNameRead_ShouldKeepFamilyAndMajorVersion()
        {
            (string name, string expected)[] table =
            [
                ("Debian GNU/Linux 12 (bookworm)", "Debian 12"),
                ("Debian GNU/Linux 13", "Debian 13"),
                ("Debian 12.7", "Debian 12"),
                ("Ubuntu 24.04.3 LTS", "Ubuntu 24.04"),
                ("Ubuntu 20.04", "Ubuntu 20.04"),
                ("AlmaLinux 9.8 (Olive Jaguar)", "AlmaLinux 9"),
                ("Rocky Linux 9.4 (Blue Onyx)", "Rocky Linux 9"),
                ("Microsoft Windows Server 2022 Standard", "Windows Server 2022"),
                ("Microsoft Windows Server 2025 Datacenter", "Windows Server 2025"),
                ("Windows Server 2012 R2 Standard", "Windows Server 2012 R2"),
                ("Microsoft Windows 11 Pro", "Windows 11"),
                ("Proxmox VE 9.0.3", "Proxmox VE 9"),
                ("Alpine Linux v3.20.3", "Alpine Linux 3.20"),
                ("Arch Linux", "Arch Linux"),
            ];
            var fautes = new List<string>();
            foreach (var (name, expected) in table)
                try { Label_WhenNameRead_ShouldKeepFamilyAndMajorVersionCas(name, expected); }
                catch (Exception ecart) when (Scenarios.EstUneFaute(ecart)) { fautes.Add($"({name}, {expected}) : {ecart.Message}"); }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void Matches_WhenFilterSet_ShouldKeepThatSystemOnly()
        {
            Assert.Multiple(() =>
            {
                Assert.That(OsMajorRules.Matches(null, "Debian 12"), Is.True);
                Assert.That(OsMajorRules.Matches("Debian 12", "Debian 12"), Is.True);
                Assert.That(OsMajorRules.Matches("Debian 12", "Debian 13"), Is.False);
                Assert.That(OsMajorRules.Matches(OsMajorRules.Unknown, null), Is.True);
                Assert.That(OsMajorRules.Matches(OsMajorRules.Unknown, "Debian 12"), Is.False);
            });
        }

        void Matches_WhenSeveralSystems_ShouldKeepTheUnion()
        {
            const string filter = "Debian 12,Ubuntu 24.04,?";
            using (Assert.EnterMultipleScope())
            {
                Assert.That(OsMajorRules.Matches(filter, "Debian 12"), Is.True);
                Assert.That(OsMajorRules.Matches(filter, "Ubuntu 24.04"), Is.True);
                Assert.That(OsMajorRules.Matches(filter, null), Is.True);
                Assert.That(OsMajorRules.Matches(filter, "Debian 13"), Is.False);
            }
        }

        void ParseAndFormat_WhenSeveralSystems_ShouldRoundTripSorted()
        {
            Assert.That(OsMajorRules.Parse("Debian 12"), Is.EquivalentTo(new[] { "Debian 12" }));
            Assert.That(OsMajorRules.Parse(null), Is.Empty);
            Assert.That(OsMajorRules.Format(new[] { "Ubuntu 24.04", "Debian 12" }), Is.EqualTo("Debian 12,Ubuntu 24.04"));
            Assert.That(OsMajorRules.Format([]), Is.Null);
        }

        void WithCurrent_WhenFilterIsNotAnOption_ShouldAddItWithZeroMachines()
        {
            var options = OsMajorRules.Options(["Debian 12", "Debian 12"]);

            var result = OsMajorRules.WithCurrent(options, "Windows 11");

            Assert.That(result, Is.EqualTo(new (string, int)[] { ("Debian 12", 2), ("Windows 11", 0) }));
        }

        void Options_WhenMixed_ShouldSortAndCountWithUnknownLast()
        {
            var options = OsMajorRules.Options(["Debian 13", null, "Debian 12", "Debian 13", "Windows Server 2022", null, "Debian 9"]);

            Assert.That(options, Is.EqualTo(new[] { ("Debian 9", 1), ("Debian 12", 1), ("Debian 13", 2), ("Windows Server 2022", 1), (OsMajorRules.Unknown, 2) }));
        }

        void WithCurrent_WhenNoFilterOrKnownOption_ShouldKeepOptions(string? filter)
        {
            var options = OsMajorRules.Options(["Debian 12"]);

            Assert.That(OsMajorRules.WithCurrent(options, filter), Is.EqualTo(options));
        }

        void WithCurrent_WhenSeveralFiltersMissing_ShouldAddEachWithZeroMachines()
        {
            var result = OsMajorRules.WithCurrent([("Debian 12", 2)], "Debian 12,Windows 11,Arch Linux");
            Assert.That(result.Select(o => o.Value), Is.EqualTo(new[] { "Debian 12", "Windows 11", "Arch Linux" }));
        }

        void Label_WhenNothingRead_ShouldBeNull(string? name) => Assert.That(OsMajorRules.Label(name), Is.Null);
    }

    private static void Label_WhenNameRead_ShouldKeepFamilyAndMajorVersionCas(string name, string expected) =>
        Assert.That(OsMajorRules.Label(name), Is.EqualTo(expected));
}
