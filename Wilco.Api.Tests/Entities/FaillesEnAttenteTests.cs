using Entities.Localization;
using Entities.Models;
using Entities.Services;
using Wilco.FakePve;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     Vulnerabilities without a published fix: Debian security tracker read on a real excerpt, verdict applied to each
///     vulnerability, scan of an up-to-date Debian VM (counted, minor, not affected), muting, "pending" → "fix available" tracking.
/// </summary>
[TestFixture]
public sealed class FaillesEnAttenteTests
{
    private const string Site = "https://security-tracker.debian.org/tracker";

    private static byte[] Sample()
    {
        var assembly = typeof(FaillesEnAttenteTests).Assembly;
        var name = assembly.GetManifestResourceNames().Single(n => n.EndsWith("debian-tracker-exemple.json", StringComparison.Ordinal));
        using var stream = assembly.GetManifestResourceStream(name)!;
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }

    private static IReadOnlyDictionary<string, DebianTrackerEntry> Trixie() =>
        DebianTrackerRules.Parse(Sample(), new HashSet<string>(StringComparer.Ordinal) { "acl", "bind9", "openssh", "wget", "python3.13", "libxml2", "apt", "pam" },
                new HashSet<string>(StringComparer.Ordinal) { "trixie" })
            .ToDictionary(e => e.Package + "|" + e.Cve, StringComparer.Ordinal);

    private static VulnerabilityDto NoFix(string id) => new() { Id = id, OsvId = "DEBIAN-" + id, NoFix = true, Severity = VulnerabilitySeverity.Medium };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Apply_WhenRealTrixieAdvice_ShouldClassifyLikeTheConstat", Apply_WhenRealTrixieAdvice_ShouldClassifyLikeTheConstat),
            ("Analyze_WhenDebianVmUpToDate_ShouldCountTheWaitingOneSetTheMinorAsideAndDropTheUnaffected", Analyze_WhenDebianVmUpToDate_ShouldCountTheWaitingOneSetTheMinorAsideAndDropTheUnaffected),
            ("Transition_WhenWaitingThenFixed_ShouldDateTheFixOnceAndForgetItOnceInstalled", Transition_WhenWaitingThenFixed_ShouldDateTheFixOnceAndForgetItOnceInstalled),
            ("WithFixSeenAndAppeared_WhenFixAppeared_ShouldMarkTheVulnerabilityAndListItForTheBell", WithFixSeenAndAppeared_WhenFixAppeared_ShouldMarkTheVulnerabilityAndListItForTheBell),
            ("Find_WhenReviewPassedOrOtherTarget_ShouldNotMute", Find_WhenReviewPassedOrOtherTarget_ShouldNotMute),
            ("Analyze_WhenPackageMuted_ShouldSetItAsideUntilTheFixAppears", Analyze_WhenPackageMuted_ShouldSetItAsideUntilTheFixAppears),
            ("Parse_WhenRealTrackerExcerpt_ShouldKeepAskedPackagesReleasesAndCvesOnly", Parse_WhenRealTrackerExcerpt_ShouldKeepAskedPackagesReleasesAndCvesOnly),
            ("Analyze_WhenDebianPublishesTheFix_ShouldMakeItFixableWithItsVersion", Analyze_WhenDebianPublishesTheFix_ShouldMakeItFixableWithItsVersion),
            ("Apply_WhenDebianFixedAVersionNotInstalledYet_ShouldBecomeFixableWithDebiansVersion", Apply_WhenDebianFixedAVersionNotInstalledYet_ShouldBecomeFixableWithDebiansVersion),
            ("Seen_WhenAnalyzedVm_ShouldFollowCountedAndMutedButNotMinor", Seen_WhenAnalyzedVm_ShouldFollowCountedAndMutedButNotMinor),
            ("Apply_WhenNewerVersionInBackports_ShouldGiveItAsAHint", Apply_WhenNewerVersionInBackports_ShouldGiveItAsAHint),
            ("""Refusal_WhenMuteRequest_ShouldCheckTargetReasonAndReview ("", "raison", 30, "Indiquez la faille ou le paquet à mettre en sourdine.")""", () => Refusal_WhenMuteRequest_ShouldCheckTargetReasonAndReview("", "raison", 30, "Indiquez la faille ou le paquet à mettre en sourdine.")),
            ("""Refusal_WhenMuteRequest_ShouldCheckTargetReasonAndReview ("nginx", " ", 30, "Indiquez pourquoi la mettre en sourdine.")""", () => Refusal_WhenMuteRequest_ShouldCheckTargetReasonAndReview("nginx", " ", 30, "Indiquez pourquoi la mettre en sourdine.")),
            ("""Refusal_WhenMuteRequest_ShouldCheckTargetReasonAndReview ("nginx", "raison", 0, "La date de revue tombe entre demain et dans 365 jours.")""", () => Refusal_WhenMuteRequest_ShouldCheckTargetReasonAndReview("nginx", "raison", 0, "La date de revue tombe entre demain et dans 365 jours.")),
            ("""Refusal_WhenMuteRequest_ShouldCheckTargetReasonAndReview ("nginx", "raison", 366, "La date de revue tombe entre demain et dans 365 jours.")""", () => Refusal_WhenMuteRequest_ShouldCheckTargetReasonAndReview("nginx", "raison", 366, "La date de revue tombe entre demain et dans 365 jours.")),
            ("""Refusal_WhenMuteRequest_ShouldCheckTargetReasonAndReview ("nginx", "raison", 365, null)""", () => Refusal_WhenMuteRequest_ShouldCheckTargetReasonAndReview("nginx", "raison", 365, null)),
            ("""Refusal_WhenMuteRequest_ShouldCheckTargetReasonAndReview (hidden value)""", () => Refusal_WhenMuteRequest_ShouldCheckTargetReasonAndReview("ng\u200Binx", "raison", 30, "Indiquez la faille ou le paquet à mettre en sourdine.")),
            ("""Refusal_WhenMuteRequest_ShouldCheckTargetReasonAndReview (hidden reason)""", () => Refusal_WhenMuteRequest_ShouldCheckTargetReasonAndReview("nginx", "rai\u202Eson", 30, "La raison ne peut pas contenir de caractère invisible ou de changement de sens d'écriture.")),
            ("""Refusal_WhenMuteRequest_ShouldCheckTargetReasonAndReview (multi-line reason)""", () => Refusal_WhenMuteRequest_ShouldCheckTargetReasonAndReview("nginx", "ligne 1\r\n\tligne 2", 30, null)),
            ("Transition_WhenFixWithdrawn_ShouldWaitAgain", Transition_WhenFixWithdrawn_ShouldWaitAgain),
            ("Apply_WhenOsvAlreadyGivesAFix_ShouldKeepItCounted", Apply_WhenOsvAlreadyGivesAFix_ShouldKeepItCounted),
            ("Dpkg_WhenRealTrackerVersions_ShouldAgreeWithDpkgCompareVersions", Dpkg_WhenRealTrackerVersions_ShouldAgreeWithDpkgCompareVersions),
            ("Transition_WhenFixableButNeverWaited_ShouldNotFollowIt", Transition_WhenFixableButNeverWaited_ShouldNotFollowIt),
            ("""Release_WhenEcosystem_ShouldNameTheDebianRelease ("Debian:13", "trixie")""", () => Release_WhenEcosystem_ShouldNameTheDebianRelease("Debian:13", "trixie")),
            ("""Release_WhenEcosystem_ShouldNameTheDebianRelease ("Debian:12", "bookworm")""", () => Release_WhenEcosystem_ShouldNameTheDebianRelease("Debian:12", "bookworm")),
            ("""Release_WhenEcosystem_ShouldNameTheDebianRelease ("Ubuntu:24.04:LTS", null)""", () => Release_WhenEcosystem_ShouldNameTheDebianRelease("Ubuntu:24.04:LTS", null)),
            ("""Release_WhenEcosystem_ShouldNameTheDebianRelease ("Debian:99", null)""", () => Release_WhenEcosystem_ShouldNameTheDebianRelease("Debian:99", null)),
            ("Apply_WhenUnknownToTheTracker_ShouldWait", Apply_WhenUnknownToTheTracker_ShouldWait),
            ("Parse_WhenNotAnObject_ShouldThrowJsonException", Parse_WhenNotAnObject_ShouldThrowJsonException));

        void Apply_WhenRealTrixieAdvice_ShouldClassifyLikeTheConstat()
        {
            var fautes = new List<string>();
            foreach (var (package, cve, installed, state, reason) in Apply_WhenRealTrixieAdvice_ShouldClassifyLikeTheConstatCases)
            {
                try { Check(package, cve, installed, state, reason); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({package}, {cve}, {installed}, {state}, {reason}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(string package, string cve, string installed, VulnerabilityState state, string? reason)
            {
                using var _ = new LanguageScope(Languages.French);
                var shown = DebianTrackerRules.Apply(NoFix(cve), Trixie()[package + "|" + cve], installed, Site);

                Assert.Multiple(() =>
                {
                    Assert.That(shown.State, Is.EqualTo(state));
                    Assert.That(shown.Reason, Is.EqualTo(reason));
                    Assert.That(shown.Tracker, Is.EqualTo($"{Site}/{cve}"));
                });
            }
        }

        void Analyze_WhenDebianVmUpToDate_ShouldCountTheWaitingOneSetTheMinorAsideAndDropTheUnaffected()
        {
            using var _ = new LanguageScope(Languages.French);
            var read = Analyze(nginxFixed: false);
            var nginx = read.Packages.Single(p => p.Name == "nginx");
            var openssh = read.Packages.Single(p => p.Name == "openssh-server");

            Assert.Multiple(() =>
            {
                Assert.That(nginx.Vulnerabilities.Select(v => (v.Id, v.State)), Is.EqualTo(new[] { ("CVE-2025-53859", VulnerabilityState.Waiting) }));
                Assert.That(nginx.Count, Is.EqualTo(1), "la mineure n'est plus comptée");
                Assert.That(nginx.Aside.Select(v => (v.Id, v.State, v.Reason)), Is.EqualTo(new[] { ("CVE-2023-44487", VulnerabilityState.Minor, "Debian : mineure, sans avis de sécurité") }));
                Assert.That(openssh.Count + openssh.Aside.Count, Is.Zero, "non concernée : écartée");
                Assert.That(read.Tally, Is.EqualTo(new VulnerabilityTally { Fixable = 0, Waiting = 1, Minor = 1, Muted = 0 }));
                Assert.That(read.Tally.AwaitingFix, Is.True, "à jour, en attente de correctif");
                var nginxRunning = read.Software.Single(s => s.Key == "nginx").Vulnerabilities.Single();
                Assert.That(nginxRunning.Hints, Is.EqualTo(new[] { "nginx écoute sur 443 : couper ou filtrer le service en attendant" }));
            });
        }

        void Transition_WhenWaitingThenFixed_ShouldDateTheFixOnceAndForgetItOnceInstalled()
        {
            var first = VulnerabilityWaitRules.Transition("dc1", 103, [], [new VulnerabilitySeen("CVE-2025-53859", "nginx", false, null)], _Monday);
            var second = VulnerabilityWaitRules.Transition("dc1", 103, first.Next, [new VulnerabilitySeen("CVE-2025-53859", "nginx", true, FakeDebianTrackerApi.NginxFix)], _Monday.AddDays(1));
            var third = VulnerabilityWaitRules.Transition("dc1", 103, second.Next, [new VulnerabilitySeen("CVE-2025-53859", "nginx", true, FakeDebianTrackerApi.NginxFix)], _Monday.AddDays(2));
            var installed = VulnerabilityWaitRules.Transition("dc1", 103, third.Next, [], _Monday.AddDays(3));

            Assert.Multiple(() =>
            {
                Assert.That(first.Next.Single().Since, Is.EqualTo(_Monday));
                Assert.That(first.Appeared, Is.Empty);
                Assert.That(second.Appeared.Single().FixSeenAt, Is.EqualTo(_Monday.AddDays(1)), "notifiée le jour où le correctif paraît");
                Assert.That(second.Appeared.Single().FixVersion, Is.EqualTo(FakeDebianTrackerApi.NginxFix));
                Assert.That(third.Appeared, Is.Empty, "une seule fois");
                Assert.That(third.Next.Single().FixSeenAt, Is.EqualTo(_Monday.AddDays(1)), "« correctif paru le » gardé jusqu'à l'installation");
                Assert.That(installed.Next, Is.Empty);
            });
        }

        void WithFixSeenAndAppeared_WhenFixAppeared_ShouldMarkTheVulnerabilityAndListItForTheBell()
        {
            var read = Analyze(nginxFixed: true);
            IReadOnlyList<VulnerabilityWait> waits = [new VulnerabilityWait("dc1", 103, "CVE-2025-53859", "nginx", _Monday, _Monday.AddDays(1), FakeDebianTrackerApi.NginxFix)];

            var marked = VulnerabilityWaitRules.WithFixSeen(read, waits);
            var appeared = VulnerabilityWaitRules.Appeared([(new GuestRefDto { DatacenterId = "dc1", VmId = 103, Name = "web-03" }, marked)], waits);
            var bell = BellRules.FromFixes(appeared);

            Assert.Multiple(() =>
            {
                Assert.That(marked.Packages.Single(p => p.Name == "nginx").Vulnerabilities.Single().FixSeenAt, Is.EqualTo(_Monday.AddDays(1)));
                Assert.That(appeared.Single().Id, Is.EqualTo("CVE-2025-53859"));
                Assert.That(bell.Single().Link, Is.EqualTo("/datacenters/dc1/vms/103?tab=software"));
                Assert.That(VulnerabilityWaitRules.Appeared([(new GuestRefDto { DatacenterId = "dc1", VmId = 103, Name = "web-03" }, Analyze(false))], waits), Is.Empty,
                    "plus corrigeable (correctif retiré) : plus dans la cloche");
            });
        }

        void Find_WhenReviewPassedOrOtherTarget_ShouldNotMute()
        {
            var vulnerability = NoFix("CVE-2025-53859");
            var today = new DateOnly(2026, 10, 24);
            IReadOnlyList<VulnerabilityMuteDto> mutes =
            [
                new VulnerabilityMuteDto { Id = 1, Kind = VulnerabilityMuteKind.Vulnerability, Value = "cve-2025-53859", ReviewOn = today.AddDays(-1) },
                new VulnerabilityMuteDto { Id = 2, Kind = VulnerabilityMuteKind.Package, Value = "openssl", ReviewOn = today.AddDays(30) },
                new VulnerabilityMuteDto { Id = 3, Kind = VulnerabilityMuteKind.Vulnerability, Value = "cve-2025-53859", ReviewOn = today }
            ];

            Assert.Multiple(() =>
            {
                Assert.That(VulnerabilityWaitRules.Find(vulnerability, "nginx", mutes, today)?.Id, Is.EqualTo(3), "revue aujourd'hui : encore en sourdine ; n° sans casse");
                Assert.That(VulnerabilityWaitRules.Find(vulnerability, "nginx", mutes, today.AddDays(1)), Is.Null, "revue passée");
            });
        }

        void Analyze_WhenPackageMuted_ShouldSetItAsideUntilTheFixAppears()
        {
            IReadOnlyList<VulnerabilityMuteDto> mutes =
                [new VulnerabilityMuteDto { Id = 1, Kind = VulnerabilityMuteKind.Package, Value = "nginx", Reason = "mail désactivé", ReviewOn = new DateOnly(2026, 12, 1) }];

            var muted = Analyze(nginxFixed: false, mutes);
            var back = Analyze(nginxFixed: true, mutes);

            Assert.Multiple(() =>
            {
                Assert.That(muted.Packages.Single(p => p.Name == "nginx").Count, Is.Zero);
                Assert.That(muted.Tally, Is.EqualTo(new VulnerabilityTally { Fixable = 0, Waiting = 0, Minor = 0, Muted = 2 }), "tout le paquet, la mineure comprise");
                Assert.That(muted.Tally.AwaitingFix, Is.False);
                Assert.That(back.Packages.Single(p => p.Name == "nginx").Count, Is.EqualTo(1), "le correctif paru la fait revenir");
            });
        }

        void Parse_WhenRealTrackerExcerpt_ShouldKeepAskedPackagesReleasesAndCvesOnly()
        {
            var all = DebianTrackerRules.Parse(Sample(), new HashSet<string>(StringComparer.Ordinal) { "acl", "openssh" },
                new HashSet<string>(StringComparer.Ordinal) { "trixie" });

            Assert.Multiple(() =>
            {
                Assert.That(all.Select(e => $"{e.Package}|{e.Cve}|{e.Release}"), Is.EquivalentTo(new[] { "acl|CVE-2026-54369|trixie", "openssh|CVE-2026-106589|trixie" }),
                    "les TEMP-, bookworm et les paquets non demandés sont sautés");
                var acl = all.Single(e => e.Package == "acl");
                Assert.That((acl.Status, acl.NoDsa, acl.NoDsaReason, acl.Urgency), Is.EqualTo((DebianTrackerStatus.Open, true, (string?)null, "not yet assigned")));
                var ssh = all.Single(e => e.Package == "openssh");
                Assert.That((ssh.Status, ssh.Fixed, ssh.Urgency), Is.EqualTo((DebianTrackerStatus.Resolved, "0", "unimportant")));
            });
        }

        void Analyze_WhenDebianPublishesTheFix_ShouldMakeItFixableWithItsVersion()
        {
            var read = Analyze(nginxFixed: true);
            var nginx = read.Packages.Single(p => p.Name == "nginx");

            Assert.Multiple(() =>
            {
                Assert.That(nginx.Vulnerabilities.Single().Fixed, Is.EqualTo(FakeDebianTrackerApi.NginxFix));
                Assert.That(nginx.Fix?.Version, Is.EqualTo(FakeDebianTrackerApi.NginxFix));
                Assert.That(read.Tally.AwaitingFix, Is.False);
                Assert.That(read.Tally.Fixable, Is.EqualTo(1));
            });
        }

        void Apply_WhenDebianFixedAVersionNotInstalledYet_ShouldBecomeFixableWithDebiansVersion()
        {
            // trixie's bind9 fixed in 1:9.20.26-1~deb13u1: a VM still on 1:9.20.23 can fix it (whether OSV lags or not).
            var shown = DebianTrackerRules.Apply(NoFix("CVE-2026-10723"), Trixie()["bind9|CVE-2026-10723"], "1:9.20.23-1~deb13u1", Site);

            Assert.Multiple(() =>
            {
                Assert.That(shown.State, Is.EqualTo(VulnerabilityState.Counted));
                Assert.That(shown.Fixed, Is.EqualTo("1:9.20.26-1~deb13u1"));
                Assert.That(shown.NoFix, Is.False);
            });
        }

        void Seen_WhenAnalyzedVm_ShouldFollowCountedAndMutedButNotMinor()
        {
            IReadOnlyList<VulnerabilityMuteDto> mutes =
                [new VulnerabilityMuteDto { Id = 1, Kind = VulnerabilityMuteKind.Vulnerability, Value = "CVE-2025-53859", Reason = "x", ReviewOn = new DateOnly(2026, 12, 1) }];

            Assert.Multiple(() =>
            {
                Assert.That(VulnerabilityWaitRules.Seen(Analyze(false)), Is.EqualTo(new[] { new VulnerabilitySeen("CVE-2025-53859", "nginx", false, null) }));
                Assert.That(VulnerabilityWaitRules.Seen(Analyze(false, mutes)), Is.EqualTo(new[] { new VulnerabilitySeen("CVE-2025-53859", "nginx", false, null) }),
                    "en sourdine : suivie quand même, son correctif sera notifié");
            });
        }

        void Apply_WhenNewerVersionInBackports_ShouldGiveItAsAHint()
        {
            using var _ = new LanguageScope(Languages.French);
            var entry = new DebianTrackerEntry("libxml2", "CVE-2026-74860", "trixie", DebianTrackerStatus.Open, null, "not yet assigned", false, null, "2.14.5+dfsg-1~bpo13+1");

            var shown = DebianTrackerRules.Apply(NoFix("CVE-2026-74860"), entry, "2.12.7+dfsg+really2.9.14-2.1+deb13u3", Site);

            Assert.That(shown.Hints, Is.EqualTo(new[] { "Version 2.14.5+dfsg-1~bpo13+1 dans trixie-backports" }));
        }

        void Refusal_WhenMuteRequest_ShouldCheckTargetReasonAndReview(string value, string reason, int days, string? expected)
        {
            using var _ = new LanguageScope(Languages.French);
            var today = new DateOnly(2026, 10, 24);

            Assert.That(VulnerabilityWaitRules.Refusal(new VulnerabilityMuteRequest { Kind = VulnerabilityMuteKind.Package, Value = value, Reason = reason, ReviewOn = today.AddDays(days) },
                today, 365), Is.EqualTo(expected));
        }

        void Transition_WhenFixWithdrawn_ShouldWaitAgain()
        {
            var waited = new VulnerabilityWait("dc1", 103, "CVE-2025-53859", "nginx", _Monday, _Monday.AddDays(1), "1.22.1-9+deb12u3");

            var result = VulnerabilityWaitRules.Transition("dc1", 103, [waited], [new VulnerabilitySeen("CVE-2025-53859", "nginx", false, null)], _Monday.AddDays(2));

            Assert.That(result.Next.Single(), Is.EqualTo(waited with { FixSeenAt = null, FixVersion = null }));
        }

        void Apply_WhenOsvAlreadyGivesAFix_ShouldKeepItCounted()
        {
            var fixable = NoFix("CVE-2026-74860") with { NoFix = false, Fixed = "2.9.14-2.1+deb13u4" };

            Assert.That(DebianTrackerRules.Apply(fixable, Trixie()["libxml2|CVE-2026-74860"], "2.9.14-2.1+deb13u3", Site).State, Is.EqualTo(VulnerabilityState.Counted));
        }

        void Dpkg_WhenRealTrackerVersions_ShouldAgreeWithDpkgCompareVersions()
        {
            var wrong = _DpkgPairs.Where(p => Math.Sign(PackageVersions.Dpkg(p.Left, p.Right)) != p.Dpkg).Select(p => $"{p.Left} / {p.Right} : dpkg {p.Dpkg}").ToList();

            Assert.That(wrong, Is.Empty);
        }

        void Transition_WhenFixableButNeverWaited_ShouldNotFollowIt()
        {
            var result = VulnerabilityWaitRules.Transition("dc1", 103, [], [new VulnerabilitySeen("CVE-2023-0286", "openssl", true, "3.0.17-1~deb12u3")], _Monday);

            Assert.That((result.Next.Count, result.Appeared.Count), Is.EqualTo((0, 0)));
        }

        void Release_WhenEcosystem_ShouldNameTheDebianRelease(string ecosystem, string? expected) =>
            Assert.That(DebianTrackerRules.Release(ecosystem), Is.EqualTo(expected));

        void Apply_WhenUnknownToTheTracker_ShouldWait() =>
            Assert.That(DebianTrackerRules.Apply(NoFix("CVE-2026-1"), null, "1.0-1", Site).State, Is.EqualTo(VulnerabilityState.Waiting));

        void Parse_WhenNotAnObject_ShouldThrowJsonException() =>
            Assert.Throws<System.Text.Json.JsonException>(() => DebianTrackerRules.Parse("[1]"u8.ToArray(), new HashSet<string>(), new HashSet<string>()));
    }

    /// <summary>The classes of the docker-demo1 finding, each on a real trixie advisory (installed versions of an up-to-date VM).</summary>
    private static readonly (string package, string cve, string installed, VulnerabilityState state, string? reason)[] Apply_WhenRealTrixieAdvice_ShouldClassifyLikeTheConstatCases =
    [
        ("libxml2", "CVE-2026-74860", "2.12.7+dfsg+really2.9.14-2.1+deb13u3", VulnerabilityState.Waiting, null),
        ("pam", "CVE-2025-8941", "1.7.0-5", VulnerabilityState.Waiting, null),
        ("apt", "CVE-2011-3374", "3.0.3", VulnerabilityState.Minor, "Debian : sans importance"),
        ("acl", "CVE-2026-54369", "2.3.2-2", VulnerabilityState.Minor, "Debian : mineure, sans avis de sécurité"),
        ("wget", "CVE-2021-31879", "1.25.0-2", VulnerabilityState.Minor, "Debian : reportée à une mise à jour"),
        ("python3.13", "CVE-2025-12781", "3.13.5-2+deb13u5", VulnerabilityState.Minor, "Debian : ignorée"),
        ("openssh", "CVE-2026-106589", "1:10.0p1-7+deb13u4", VulnerabilityState.NotAffected, null),
        ("bind9", "CVE-2026-10723", "1:9.20.30-1~deb13u1", VulnerabilityState.NotAffected, null),
    ];

    /// <summary>Real version pairs from the tracker (bookworm, trixie, forky: epochs, "~", "+"), judged by dpkg --compare-versions.</summary>
    private static readonly (string Left, string Right, int Dpkg)[] _DpkgPairs =
    [
        ("4:24.12.0-2", "4:20.04.1-2", 1),
        ("4.0.7+~4.0.9-1", "4.0.5+~4.0.2-1", 1),
        ("4.0.5.3140.ds6-17+deb13u1", "4.0.6.3221.ds6-1", -1),
        ("1:0.3.7-12", "0.6.13-1", 1),
        ("2:31.0.0-6+deb13u1", "2:26.0.0~rc1-3", 1),
        ("2.6.1-6sarge1", "2.8.4.2", -1),
        ("3.99.5+repack1-6", "3.99.5+repack1-7", -1),
        ("3:20240905-3", "3:20221126-1+deb12u1", 1),
        ("0.9.6+ds1-2", "0.6.1-3", 1),
        ("5.2.23+debian0-1", "5.2.21+debian0-1", 1),
        ("1:2.5.1-9", "2.4.1", 1),
        ("1.0.3-1", "1.4.4-1", -1),
        ("1.6.0-4+deb12u1", "2.14.1-1", -1),
        ("1:8.2.0+ds-1", "2.0.0+dfsg-1", 1),
        ("6.0.0~alpha.1-1", "6.0.0~beta.1-2", -1),
        ("11.8.6+~cs58.13.36-1", "11.8.3+~cs58.7.37-3", 1),
        ("1:2.13.0-5", "1:2.5.2-1", 1),
        ("0.13.0-1.1~deb13u1", "1.0.3-1.2", -1),
        ("4.4.4+dfsg-3", "4.4.6+dfsg-1.1+deb12u2", -1),
        ("2:4.04", "3:4.42-1", -1),
        ("0.3.0+git20160312-6", "0.3.0+git20160312-5", 1),
        ("1.282-1", "1.111-2", 1),
        ("2:1.1.3-2+deb7u1", "2:1.1.5-1", -1),
        ("0.10.0-1", "0.15.0-1+deb13u2", -1),
        ("4.28.7+~cs8.16.65-1", "4.21.4+~cs6.1.17-2", 1),
        ("2.1.11-2", "2.1.9~20091212-1", 1),
        ("3.5.2+dfsg-1", "3.3.2+dfsg-1", 1),
        ("1:1.1.9-3", "1:1.2.11-5", -1),
        ("287.1-0+deb12u3", "287.1-0+deb12u1", 1),
        ("4.5.3.2+dfsg-1", "4.5.4+dfsg-1", -1),
        ("1:18.1.3-1", "1:18.1.8-18", -1),
        ("49.0-1", "42~beta-4", 1),
        ("7.21.7+ds-3", "6.14.12-3.2", 1),
        ("0.5.0", "1:13.20.0~dfsg-1", -1),
        ("7.1.2+~5.0.4-1", "6.0.0-2+deb12u1", 1),
        ("3.1.2-1", "3.4.1+ds1-5+deb13u4", -1),
        ("1:5.1.0-2", "1:4.1.0-2", 1),
        ("27.1+dfsg-2", "24.1+dfsg-1", 1),
        ("1:2016.4.4+dfsg-3", "1:2020.3.19+dfsg-1", -1),
        ("200811xx~bzr1223", "1:2.16.0-8", -1),
        ("1:3.04-6", "1:3.03-2", 1),
        ("3.4.0+dfsg.1-3", "3.4.0+dfsg.1-4.3", -1),
        ("2.0-1", "2.1-4+deb12u1", -1),
        ("2:21.1.16-1.2", "2:21.1.25-2", -1),
        ("1:2.37.2-1", "1:2.6.1-1", 1),
        ("1.33-2", "1.33-1", 1),
        ("1:1.0.8-1", "1:3.0.3-1", -1),
        ("1:5.21+15-1", "3.40-1.1", 1),
        ("5.0.2-5+deb12u6", "5.0.2+git20231211.1364ae4-9+deb13u5", -1),
        ("3.1.3+~3.1.2-1", "3.1.2-3", 1),
        ("4:25.04.2-1", "4:26.08.2-1", -1),
        ("1:1.5.0-3", "1:1.3.4-1", 1),
        ("8.4.5-1", "8.4.24-1~deb13u1", -1),
        ("1:1.11.3-1", "1:1.12.2-6", -1),
        ("4:21.12.2-1", "4:22.12.3-1", -1),
        ("6.9.5~dfsg-5", "6.5-2", 1),
        ("18.3.0-2", "14.0.3-0+deb12u1", 1),
        ("3.4.4~ds-1", "3.4.1~ds-1", 1),
        ("1:0.2.906-2+deb7u1", "1:0.6.0-5", -1),
        ("5.1.1+~5.1.2-1", "9.0.7-2", -1),
        ("1:3.52-2", "1:3.55-1", -1),
        ("2.6.0~bzr6574-1", "2.7.0+bzr6622+brz", -1),
        ("0.4.3.3-1", "2.4.0-2", -1),
        ("1.9.20+dfsg-2", "2.4.2+dfsg-1", -1),
        ("2.2.4+dfsg-4", "3.6.1+dfsg+~3.5.14-1", -1),
        ("12.16+dfsg-2", "12.38+dfsg-1", -1),
        ("1:0.14.0-1", "0.7.3-1", 1),
        ("4:21.12.3-1", "4:26.04.1-1", -1),
        ("1:1.1.13-1+deb7u1", "1:1.2.3-1", -1),
        ("1.7.4-3", "1.8.2+~1.8.1-1", -1),
        ("2.0.3+~1.1.2-2", "2.0.3+~1.1.2-3", -1),
        ("1:1.9.34-1", "1:1.10.6-1", -1),
        ("0~git20150129-1", "0~git20220903-2", -1),
        ("0.11.2-2", "0.8.10-1", 1),
        ("0.12.7-0.1", "0.12.10+~0.17.1-3", -1),
        ("2.0.0~rc13+dfsg-3", "2.0.0~rc13+dfsg-2", 1),
        ("0.9.28+dfsg-7", "0.9.28+dfsg-5", 1),
        ("1.9.1-12", "1.25.0-2", -1),
        ("2.10.3p5-1", "2.11.2p3~dfsg-7", -1),
        ("0.18-5", "0.18-3+deb12u1", 1),
        ("1.1.2+ds-3", "1.1.3+ds-3", -1),
        ("2:3.21-1", "2:3.20.1-1", 1),
        ("4.2.4-2", "4.2.4-1", 1),
        ("4.2.3-1", "4.1.2-2+deb13u1", 1),
        ("1:10.11.13-0+deb12u1", "1:11.8.6-0+deb13u1", -1),
        ("3.26.0-1", "3.19.0-1~bootstrap", 1),
        ("1.214-4", "3.1.7+ds-2.1", -1),
        ("3.30.0-1", "3.15.0-1+deb12u1", 1),
        ("4.0.0~CMake~6f54f1602475+ds1-1", "4.0.0+ds-3", -1),
        ("0.2.1~git20091227-5", "0.2.1~git20091120-1", 1),
        ("11.4.0+dfsg2+~cs35.7.26-7", "11.4.0+dfsg2+~cs35.7.26-13", -1),
        ("1:2.5.0-11", "1:2.5.0-9", 1),
        ("20260107+dfsg-1", "20221105+dfsg-1.1~deb12u1", 1),
        ("0.27.0-1", "0.0~git20250711.b6d2ebd-1", 1),
        ("0.1.8.dfsg-2", "1.2.0~dfsg-4", -1),
        ("2.18.11-1", "2.14.1-2~deb12u1", 1),
        ("2.4.50+dfsg-1", "2.4.23-1", 1),
        ("2025.2-1", "2026.4-1", -1),
        ("0.1.5.9+cvs.2007.04.28-11", "0.1.7-3", -1),
        ("5.9.4-1", "5.9.4-2", -1),
        ("6.15.0+ds+~6.15.0-1", "6.14.1+ds+~6.14.0-1", 1),
        ("4:25.04.3-1", "4:18.08.3-1", 1),
        ("16.2.11+ds-5", "16.2.9+ds-1", 1),
        ("1:2.6.13-1", "1:2.8.1-1", -1),
        ("6.0+20200416-1.2", "5.0-10", 1),
        ("1:1.2.46-1", "1:1.2.48-2+deb12u1", -1),
        ("1.5.28-2", "1.5.23-2+deb12u1", 1),
        ("0.0~git20240929.aaca599+dfsg-1", "0.3.0+dfsg-1", -1),
        ("8.7+dfsg1-1", "5.0.2-1", 1),
        ("590-1.2", "590-2.1~deb12u2", -1),
        ("7.0.0~rc1-2", "5.0.7-1", 1),
        ("1.1+git20231117.7cc037d+dfsg-1", "1.1-1", 1),
        ("26.14", "25.17.1", 1),
        ("5.0.1-1", "6.2.2+~cs4.0.2-1", -1),
        ("1.2.1+~1.1.2-1", "1.1.0-1", 1),
        ("2.1.1-1", "2.4.1+ds-2", -1),
        ("9.5.0+ds+~0.10.5-1", "9.2.0+ds+~0.10.5-1", 1),
        ("2.02-3.1", "2.25+dfsg1-1", -1),
        ("6.9.1+~cs8.4.19-1", "6.9.1+~cs8.4.19-4", -1),
        ("1.24.1-1", "1.24~rc3-1", 1),
        ("0.5.20", "0.5.20-14", -1),
        ("2.0.7+~cs2.3.0-1", "2.0.8+~cs2.3.7-1", -1),
        ("0.11.3-2", "0.10.2-1", 1),
        ("2.66.0-1", "2.84.4-3~deb13u1", -1),
        ("3.6.5-1", "3.2.3-0+deb12u1", 1),
        ("3.1.62-3", "3.1.30-1+deb12u2", 1),
        ("1:0.5.25-1", "1:0.5.31-1", -1),
        ("2.2.1+~1.19.6-1", "1.20.3+~1.19.5-3", 1),
        ("2.0.3+dfsg1-2.1", "22.12.3-1", -1),
        ("0.29-4~deb13u1~deb12u1", "0.29-4", -1),
        ("3.2.13~dfsg-1", "3.2.16+dfsg-6", -1),
        ("0.9.27+git20200814.62c30a4a-1", "0.9.27+git20200814.62c30a4a-2", -1),
        ("3.1-8.5", "3.1-8.2+deb13u1", 1),
        ("3.2-2", "4.0-2", -1),
        ("0.13.62-3.1", "0.13.72+dfsg.1-1.1", -1),
        ("2.11.0~beta2-9", "2.11.0~beta2-9.2", -1),
        ("1:23.0.0-2", "1:20.0.0-2+deb13u1", 1),
        ("2.9.6-1", "2.9.9-1", -1),
        ("20230206.0~ds1-1", "20210112.2.b757bac~ds1-1", 1),
        ("3.6.5+ds-1", "3.5.2+20220621~ds-1", 1),
        ("9.53.0~dfsg-1", "8.71~dfsg-2", 1),
        ("0.12.2-1", "0.12.3-1", -1),
        ("0.0.20-1.1", "0.0.20-1", 1),
        ("3.8.4-1", "44.5-1", -1),
        ("2.5.10-1", "1:2.7.0-3", -1),
        ("1.18.4-2", "1.28.5-1", -1),
        ("2.18.1+~2.3.3-1", "2.18.0-1", 1),
        ("2.33.0-1+deb13u2", "2.33.0-3", -1),
        ("1.1.64-1", "1.1.26-1", 1),
        ("6.4.2+dfsg~rc1-2", "6.8.2+dfsg-7", -1),
        ("2:10.0-11", "2:10.0-10.1", 1),
        ("1:1.05-23", "1:1.05-15", 1),
        ("3.4.2-3", "3.5.3+ds-1", -1),
        ("1:2020.3.16+dfsg-1", "3.0.0-3", 1),
        ("1.6.0+ds1-5", "1.5.2+ds1-1", 1),
        ("0.99.82-2", "0.99.76-9", 1),
        ("2.4.5-0.1", "2.4.0-8.3", 1),
        ("1:1.7-1", "1:1.9.3-1+deb13u1", -1),
        ("4.0.1+dfsg-2", "3.4.1+dfsg-7+deb13u1", 1),
        ("1:4.13.0-4", "1:4.8.0-2", 1),
    ];

    // ------------------------------------------------------------------ scan of a Debian 12 VM (fake OSV, fake tracker)

    private static readonly Dictionary<string, string[]> _Answers = new(StringComparer.Ordinal)
    {
        ["Debian:12|nginx|1.22.1-9+deb12u2"] = ["DEBIAN-CVE-2023-44487", "DEBIAN-CVE-2025-53859"],
        ["Debian:12|openssh|1:9.2p1-2+deb12u7"] = ["DEBIAN-CVE-2026-106589"]
    };

    private static VulnerabilityContext Context(bool nginxFixed, IReadOnlyList<VulnerabilityMuteDto>? mutes = null)
    {
        var tracker = DebianTrackerRules.Parse(System.Text.Encoding.UTF8.GetBytes(FakeDebianTrackerApi.Json(nginxFixed)),
                new HashSet<string>(StringComparer.Ordinal) { "nginx", "openssh" }, new HashSet<string>(StringComparer.Ordinal) { "bookworm" })
            .ToDictionary(e => DebianTrackerRules.Key(e.Package, e.Cve, e.Release), StringComparer.Ordinal);
        return new VulnerabilityContext(
            query => _Answers.TryGetValue(query.Key, out var ids)
                ? OsvRules.Merge(ids.Select(id => OsvRules.ParseVulnerability(FakeVulnerabilityApi.Vulnerability(id)!)!), SeverityThresholds.Default, query, "https://osv.dev")
                : [],
            _ => null, new DateOnly(2026, 10, 24), 6, new HashSet<string>(StringComparer.Ordinal), "https://osv.dev", VulnerabilityRules.List(VulnerabilityRules.DefaultIgnored),
            Adjust: (query, v) =>
            {
                var shown = DebianTrackerRules.Release(query.Ecosystem) is { } release
                    ? DebianTrackerRules.Apply(v, tracker.GetValueOrDefault(DebianTrackerRules.Key(query.Name, v.Id, release)), query.Version, Site)
                    : v;
                return VulnerabilityWaitRules.Find(shown, query.Name, mutes ?? [], new DateOnly(2026, 10, 24)) is { } mute ? shown with { Mute = mute } : shown;
            });
    }

    /// <summary>web-03: Debian 12, nginx 1.22 and openssh up to date.</summary>
    private static GuestSoftwareInput Web03()
    {
        var read = SoftwareProbeParser.Parse(string.Join('\n', FakeSoftware.LinuxLines(3, false, nginx: true, postgres: false, java: false, redis: false)))!;
        return new GuestSoftwareInput(new GuestRefDto { DatacenterId = "dc1", VmId = 103, Name = "web-03" }, null, read, [new GuestListener(443, "0.0.0.0", "nginx")],
            new HashSet<int> { 443 }, DateTimeOffset.UnixEpoch);
    }

    private static GuestSoftwareDto Analyze(bool nginxFixed, IReadOnlyList<VulnerabilityMuteDto>? mutes = null)
    {
        var dto = VulnerabilityRules.Analyze(Web03(), Context(nginxFixed, mutes)).Dto;
        return dto with { Tally = VulnerabilityWaitRules.Tally(dto) };
    }

    // ------------------------------------------------------------------ en attente → correctif disponible

    private static readonly DateTimeOffset _Monday = new(2026, 10, 26, 4, 0, 0, TimeSpan.Zero);

    [TestCase("javascript:alert(1)")]
    [TestCase(" data:text/html,x")]
    [TestCase("//evil.example/x")]
    public void Link_WhenTheSiteIsNotAWebAddress_ShouldGiveNoLink(string site) =>
        Assert.That(DebianTrackerRules.Link(site, "CVE-2026-0001"), Is.Null);

    [Test]
    public void Link_WhenTheSiteIsHttps_ShouldGiveThePageOfTheFlaw() =>
        Assert.That(DebianTrackerRules.Link("https://tracker.example.org/tracker/", "CVE-2026-0001"), Is.EqualTo("https://tracker.example.org/tracker/CVE-2026-0001"));
}
