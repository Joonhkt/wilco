using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Order of package versions, as dpkg and rpm sort them (dpkg --compare-versions, rpmdev-vercmp).</summary>
[TestFixture]
public sealed class PackageVersionsTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Dpkg_WhenTwoVersions_ShouldOrderThemLikeDpkg", Dpkg_WhenTwoVersions_ShouldOrderThemLikeDpkg),
            ("Rpm_WhenTwoVersions_ShouldOrderThemLikeRpm", Rpm_WhenTwoVersions_ShouldOrderThemLikeRpm),
            ("FixedFor_WhenDebianTildeOrRpmEpochZero_ShouldStillFindTheFix", FixedFor_WhenDebianTildeOrRpmEpochZero_ShouldStillFindTheFix));

        void Dpkg_WhenTwoVersions_ShouldOrderThemLikeDpkg()
        {
            (string left, string right, int expected)[] table =
            [
                ("2.0~rc1-1", "2.0-1", -1),
                ("1.2.3-0ubuntu0~20.04.1", "1.2.3-0ubuntu0.20.04.1", -1),
                ("3.0.11-1~deb12u2", "3.0.11-1", -1),
                ("1:1.0-1", "2.0-1", 1),
                ("0:2.36-9", "2.36-9", 0),
                ("1.1.1f-1ubuntu2.22", "1.1.1f-1ubuntu2.3", 1),
                ("2.36-9+deb12u7", "2.36-9+deb12u4", 1),
                ("1.0a", "1.0+", -1),
            ];
            var fautes = new List<string>();
            foreach (var (left, right, expected) in table)
                try { Dpkg_WhenTwoVersions_ShouldOrderThemLikeDpkgCas(left, right, expected); }
                catch (Exception ecart) when (Scenarios.EstUneFaute(ecart)) { fautes.Add($"({left}, {right}, {expected}) : {ecart.Message}"); }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void Rpm_WhenTwoVersions_ShouldOrderThemLikeRpm()
        {
            (string left, string right, int expected)[] table =
            [
                ("0:3.0.7-28.el9", "3.0.7-27.el9", 1),
                ("1:3.0.7-24.el9", "3.0.7-28.el9", 1),
                ("1.0-1.9", "1.0-1.el9", 1),
                ("1.0~rc1-1.el9", "1.0-1.el9", -1),
                ("1.1.1k-12.el8_9", "1.1.1k-9.el8_7", 1),
                ("3.0.7-27.el9_5.1", "3.0.7-27.el9", 1),
                ("1.0^20260101-1", "1.0-1", 1),
                ("2.0-1", "2.0-1", 0),
            ];
            var fautes = new List<string>();
            foreach (var (left, right, expected) in table)
                try { Rpm_WhenTwoVersions_ShouldOrderThemLikeRpmCas(left, right, expected); }
                catch (Exception ecart) when (Scenarios.EstUneFaute(ecart)) { fautes.Add($"({left}, {right}, {expected}) : {ecart.Message}"); }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void FixedFor_WhenDebianTildeOrRpmEpochZero_ShouldStillFindTheFix()
        {
            // "2.0~rc1-1" is older than "2.0-1" for dpkg; "0:3.0.7-28.el9" newer than "3.0.7-27.el9" for rpm.
            IReadOnlyList<OsvFix> debian = [new("Debian:12", "foo", "2.0-1")];
            IReadOnlyList<OsvFix> alma = [new("AlmaLinux:9", "openssl", "0:3.0.7-28.el9")];

            Assert.Multiple(() =>
            {
                Assert.That(OsvRules.FixedFor(debian, new OsvQuery("Debian:12", "foo", "2.0~rc1-1")), Is.EqualTo("2.0-1"));
                Assert.That(OsvRules.FixedFor(alma, new OsvQuery("AlmaLinux:9", "openssl", "3.0.7-27.el9")), Is.EqualTo("0:3.0.7-28.el9"));
            });
        }
    }

    private static void Dpkg_WhenTwoVersions_ShouldOrderThemLikeDpkgCas(string left, string right, int expected) =>
        Assert.That(Math.Sign(PackageVersions.Dpkg(left, right)), Is.EqualTo(expected));

    private static void Rpm_WhenTwoVersions_ShouldOrderThemLikeRpmCas(string left, string right, int expected) =>
        Assert.That(Math.Sign(PackageVersions.Rpm(left, right)), Is.EqualTo(expected));
}
