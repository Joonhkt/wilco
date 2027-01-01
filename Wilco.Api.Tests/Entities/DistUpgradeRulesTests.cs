using System.Diagnostics;
using System.Text.RegularExpressions;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     Major version upgrade: table of upgrades (9 → 10 hidden), nature of repositories, rewriting of version names (.list and
///     deb822), "dist-check" reading, checks before and after, script arguments, pve8to9, chain stopped at the first failure, and
///     functions of the node script actually run (mirror of the C# rewriting).
/// </summary>
[TestFixture]
public sealed class DistUpgradeRulesTests
{
    private static readonly DistUpgradeRule _Bookworm = DistUpgradeRules.Next(DistUpgradeSystem.Debian, 12)!;

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Rules_WhenAsked_ShouldOfferDebianAndPve8ButHidePve10", Rules_WhenAsked_ShouldOfferDebianAndPve8ButHidePve10),
            ("Prerequisites_WhenPveOrCephIsBehind_ShouldRefuse", Prerequisites_WhenPveOrCephIsBehind_ShouldRefuse),
            ("Kind_WhenUrisAreRead_ShouldSortOfficialProxmoxThirdPartyAndMixed", Kind_WhenUrisAreRead_ShouldSortOfficialProxmoxThirdPartyAndMixed),
            ("Swap_WhenListOrDeb822_ShouldChangeOnlySuitesOfDebLines", Swap_WhenListOrDeb822_ShouldChangeOnlySuitesOfDebLines),
            ("ParseCheck_WhenTheScriptAnswers_ShouldReadSystemSpaceAndRepos", ParseCheck_WhenTheScriptAnswers_ShouldReadSystemSpaceAndRepos),
            ("ThirdParty_WhenRead_ShouldProposeTheTargetSuiteAndKeepOnlyKnownFiles", ThirdParty_WhenRead_ShouldProposeTheTargetSuiteAndKeepOnlyKnownFiles),
            ("GuestChecks_WhenAnythingIsWrong_ShouldBlockWithTheFirstReason", GuestChecks_WhenAnythingIsWrong_ShouldBlockWithTheFirstReason),
            ("AfterCheck_WhenStillOldOrMoreFailedUnits_ShouldSaySo", AfterCheck_WhenStillOldOrMoreFailedUnits_ShouldSaySo),
            ("Arguments_WhenOutOfTheScriptRules_ShouldSendNothing", Arguments_WhenOutOfTheScriptRules_ShouldSendNothing),
            ("Failure_WhenTheScriptEnds_ShouldTellWhetherTheVmWasTouched", Failure_WhenTheScriptEnds_ShouldTellWhetherTheVmWasTouched),
            ("Pve8to9_WhenParsed_ShouldReadSectionsLinesAndSummary", Pve8to9_WhenParsed_ShouldReadSectionsLinesAndSummary),
            ("Pve8to9_WhenAFailOrNothingIsRead_ShouldNotPass", Pve8to9_WhenAFailOrNothingIsRead_ShouldNotPass),
            ("Sequence_WhenAStepFails_ShouldStopThereAndNeverGoOn", Sequence_WhenAStepFails_ShouldStopThereAndNeverGoOn),
            ("Script_WhenVersion69_ShouldWireTheVerbsAndOnlyReadsGoUnarmed", Script_WhenVersion69_ShouldWireTheVerbsAndOnlyReadsGoUnarmed),
            ("Script_WhenSentIntoAGuest_ShouldBeAsciiWithoutApostrophe", Script_WhenSentIntoAGuest_ShouldBeAsciiWithoutApostrophe),
            ("Script_WhenRun_ShouldSwapAndSortLikeTheCSharpMirror", Script_WhenRun_ShouldSwapAndSortLikeTheCSharpMirror));

        void Rules_WhenAsked_ShouldOfferDebianAndPve8ButHidePve10()
        {
            Assert.Multiple(() =>
            {
                Assert.That(DistUpgradeRules.ForGuest("debian", "12")?.ToCodename, Is.EqualTo("trixie"));
                Assert.That(DistUpgradeRules.ForGuest("debian", "11")?.ToLabel, Is.EqualTo("Debian 12 (bookworm)"));
                Assert.That(DistUpgradeRules.ForGuest("debian", "13"), Is.Null, "pas de 14 dans la table");
                Assert.That(DistUpgradeRules.ForGuest("ubuntu", "22.04"), Is.Null, "Ubuntu : pas pris en charge");
                Assert.That(DistUpgradeRules.ForGuest("debian", null), Is.Null);
                Assert.That(DistUpgradeRules.ForNode("pve-manager/8.4.1/2a5fa54a8503f96d")?.To, Is.EqualTo(9));
                Assert.That(DistUpgradeRules.ForNode("9.0.3"), Is.Null, "9 → 10 caché");
                Assert.That(DistUpgradeRules.Rules.Single(r => r is { System: DistUpgradeSystem.ProxmoxVe, From: 9 }).Available, Is.False);
                Assert.That(DistUpgradeRules.ForNode(null), Is.Null);
            });
        }

        void Prerequisites_WhenPveOrCephIsBehind_ShouldRefuse()
        {
            var pve = DistUpgradeRules.Next(DistUpgradeSystem.ProxmoxVe, 8)!;
            Assert.Multiple(() =>
            {
                Assert.That(DistUpgradeRules.IsLatestMinor("pve-manager/8.4.1/x", pve), Is.True);
                Assert.That(DistUpgradeRules.IsLatestMinor("8.4", pve), Is.True);
                Assert.That(DistUpgradeRules.IsLatestMinor("8.3.5", pve), Is.False, "8.4 exigé");
                Assert.That(DistUpgradeRules.IsLatestMinor("9.0.1", pve), Is.False);
                Assert.That(DistUpgradeRules.IsLatestMinor("?", pve), Is.False);
                Assert.That(DistUpgradeRules.CephReady(false, null, pve), Is.True, "sans Ceph");
                Assert.That(DistUpgradeRules.CephReady(true, "squid", pve), Is.True);
                Assert.That(DistUpgradeRules.CephReady(true, "reef", pve), Is.False, "Reef 18 bloque");
                Assert.That(DistUpgradeRules.CephReady(true, null, pve), Is.False, "Ceph illisible : jamais un ok à l'aveugle");
                Assert.That(DistUpgradeRules.CephReady(true, "reef", _Bookworm), Is.True, "VM Debian : sans exigence");
            });
        }

        void Kind_WhenUrisAreRead_ShouldSortOfficialProxmoxThirdPartyAndMixed()
        {
            Assert.Multiple(() =>
            {
                Assert.That(DistUpgradeRules.Kind(["http://deb.debian.org/debian", "http://security.debian.org/debian-security"]), Is.EqualTo(AptSourceKind.Official));
                Assert.That(DistUpgradeRules.Kind(["http://ftp.fr.debian.org/debian"]), Is.EqualTo(AptSourceKind.Official));
                Assert.That(DistUpgradeRules.Kind(["mirror+https://deb.debian.org/debian"]), Is.EqualTo(AptSourceKind.Official));
                Assert.That(DistUpgradeRules.Kind(["http://download.proxmox.com/debian/pve"]), Is.EqualTo(AptSourceKind.Proxmox));
                Assert.That(DistUpgradeRules.Kind(["https://download.docker.com/linux/debian"]), Is.EqualTo(AptSourceKind.ThirdParty));
                Assert.That(DistUpgradeRules.Kind(["http://debian.org.evil.example/debian"]), Is.EqualTo(AptSourceKind.ThirdParty), "un faux debian.org");
                Assert.That(DistUpgradeRules.Kind(["http://deb.debian.org/debian", "https://repo.example.com/apt"]), Is.EqualTo(AptSourceKind.Mixed));
                Assert.That(DistUpgradeRules.Kind([]), Is.EqualTo(AptSourceKind.Empty));
            });
        }

        void Swap_WhenListOrDeb822_ShouldChangeOnlySuitesOfDebLines()
        {
            const string list = "# deb http://deb.debian.org/debian bookworm main\n"
                                + "deb http://deb.debian.org/debian bookworm main contrib\n"
                                + "deb [signed-by=/usr/share/keyrings/bookworm.gpg arch=amd64] http://deb.debian.org/debian bookworm-updates main\n"
                                + "deb-src http://security.debian.org/debian-security bookworm-security main\n"
                                + "deb http://deb.debian.org/debian bookworm-backports main\n";
            const string sources = "Types: deb\nURIs: http://deb.debian.org/debian\nSuites: bookworm bookworm-updates\nComponents: main\n"
                                   + "Signed-By: /usr/share/keyrings/debian-archive-keyring-bookworm.gpg\n";
            var swappedList = DistUpgradeRules.Swap(list, "bookworm", "trixie").Split('\n');
            var swappedSources = DistUpgradeRules.Swap(sources, "bookworm", "trixie").Split('\n');
            Assert.Multiple(() =>
            {
                Assert.That(swappedList[0], Is.EqualTo("# deb http://deb.debian.org/debian bookworm main"), "commentaire gardé");
                Assert.That(swappedList[1], Is.EqualTo("deb http://deb.debian.org/debian trixie main contrib"));
                Assert.That(swappedList[2], Is.EqualTo("deb [signed-by=/usr/share/keyrings/bookworm.gpg arch=amd64] http://deb.debian.org/debian trixie-updates main"),
                    "la clé gardée, la suite changée");
                Assert.That(swappedList[3], Is.EqualTo("deb-src http://security.debian.org/debian-security trixie-security main"));
                Assert.That(swappedList[4], Is.EqualTo("deb http://deb.debian.org/debian trixie-backports main"));
                Assert.That(swappedSources[2], Is.EqualTo("Suites: trixie trixie-updates"));
                Assert.That(swappedSources[4], Does.EndWith("keyring-bookworm.gpg"), "Signed-By jamais réécrit");
                Assert.That(DistUpgradeRules.SwapWord("bookwormish", "bookworm", "trixie"), Is.EqualTo("bookwormish"));
                Assert.That(DistUpgradeRules.Swap("deb http://x/ trixie main", "bookworm", "trixie"), Is.EqualTo("deb http://x/ trixie main"), "rien à changer : identique");
            });
        }

        void ParseCheck_WhenTheScriptAnswers_ShouldReadSystemSpaceAndRepos()
        {
            var read = DistUpgradeRules.ParseCheck(CheckOutput());
            Assert.Multiple(() =>
            {
                Assert.That((read.Os, read.Version, read.Codename), Is.EqualTo(("debian", "12", "bookworm")));
                Assert.That((read.FreeKb, read.BootFreeKb, read.Pending, read.FailedUnits), Is.EqualTo(((long?)5_000_000L, (long?)300_000L, (int?)0, (int?)1)));
                Assert.That(read.Held, Is.Empty);
                Assert.That(read.Sources.Select(s => (s.Name, s.Kind)), Is.EqualTo(new[]
                {
                    ("sources.list", AptSourceKind.Official), ("debian.sources", AptSourceKind.Official), ("docker.list", AptSourceKind.ThirdParty),
                    ("old.list", AptSourceKind.Empty)
                }));
                Assert.That(read.Sources[1].Suites, Is.EqualTo(new[] { "bookworm", "bookworm-updates" }));
                Assert.That(DistUpgradeRules.ParseCheck(["garbage", "os="]).Os, Is.Null);
            });
        }

        void ThirdParty_WhenRead_ShouldProposeTheTargetSuiteAndKeepOnlyKnownFiles()
        {
            var lines = CheckOutput().ToList();
            lines.AddRange(["file=/etc/apt/sources.list", "uri=https://repo.example.com/apt bookworm"]);
            var read = DistUpgradeRules.ParseCheck(lines);
            var repos = DistUpgradeRules.ThirdParty(read, _Bookworm);
            Assert.Multiple(() =>
            {
                Assert.That(repos.Select(r => (r.Name, r.CanKeep)), Is.EqualTo(new[] { ("docker.list", true), ("sources.list", false) }),
                    "un tiers dans sources.list : coupé, jamais rendu");
                Assert.That(repos[0].Current, Is.EqualTo("https://download.docker.com/linux/debian bookworm"));
                Assert.That(repos[0].Proposed, Is.EqualTo("https://download.docker.com/linux/debian trixie"));
                Assert.That(DistUpgradeRules.Keep(["docker.list", "docker.list"], repos), Is.EqualTo(new[] { "docker.list" }));
                Assert.That(DistUpgradeRules.Keep(["other.list"], repos), Is.Null, "jamais un nom pas lu");
                Assert.That(DistUpgradeRules.Keep(["../../x.list"], repos), Is.Null);
                Assert.That(DistUpgradeRules.Keep([], repos), Is.Empty);
                var main = new DistRepoDto { Name = "sources.list", Path = "/etc/apt/sources.list", Current = "", Proposed = "", CanKeep = false };
                Assert.That(DistUpgradeRules.Keep(["sources.list"], [main]), Is.Null, "sources.list jamais rendu pour un tiers");
            });
        }

        void GuestChecks_WhenAnythingIsWrong_ShouldBlockWithTheFirstReason()
        {
            var read = DistUpgradeRules.ParseCheck(CheckOutput());
            var good = DistUpgradeRules.GuestChecks(read, _Bookworm, null, 2048 * 1024, 100 * 1024);
            Assert.Multiple(() =>
            {
                Assert.That(DistUpgradeRules.Blocked(good), Is.Null, "tout bon : « Lancer » possible");
                Assert.That(good.Count(c => c.Status == DistCheckStatus.Warning), Is.EqualTo(1), "un dépôt tiers : averti, pas bloquant");
                Assert.That(Blocks(read with { Codename = "trixie" }), Is.True, "plus en bookworm");
                Assert.That(Blocks(read with { Os = "ubuntu" }), Is.True);
                Assert.That(Blocks(read with { Pending = 3 }), Is.True, "pas à jour");
                Assert.That(Blocks(read with { Pending = null }), Is.True, "illisible");
                Assert.That(Blocks(read with { Held = ["linux-image-amd64"] }), Is.True, "paquet retenu");
                Assert.That(Blocks(read with { FreeKb = 1024 * 1024 }), Is.True, "moins de 2 Go");
                Assert.That(Blocks(read with { BootFreeKb = 50 * 1024 }), Is.True, "moins de 100 Mo sur /boot");
                Assert.That(Blocks(read with { BootFreeKb = null }), Is.False, "/boot pas à part");
                Assert.That(Blocks(read with { Sources = [new AptSourceFile("/etc/apt/sources.list", AptSourceKind.Mixed, [], [])] }), Is.True, "à séparer");
                Assert.That(Blocks(read with { Sources = [.. read.Sources, new AptSourceFile("/etc/apt/sources.list.d/pve.list", AptSourceKind.Proxmox, [], [])] }), Is.True,
                    "Proxmox dans une VM");
                Assert.That(Blocks(read with { Sources = [] }), Is.True, "aucun dépôt");
                Assert.That(DistUpgradeRules.Blocked(DistUpgradeRules.GuestChecks(read, _Bookworm, "stockage sans snapshot", 2048 * 1024, 100 * 1024)),
                    Does.Contain("stockage sans snapshot"), "snapshot obligatoire");
            });

            bool Blocks(DistCheckRead r) => DistUpgradeRules.Blocked(DistUpgradeRules.GuestChecks(r, _Bookworm, null, 2048 * 1024, 100 * 1024)) is not null;
        }

        void AfterCheck_WhenStillOldOrMoreFailedUnits_ShouldSaySo()
        {
            var after = DistUpgradeRules.ParseCheck(CheckOutput()) with { Version = "13", Codename = "trixie" };
            Assert.Multiple(() =>
            {
                Assert.That(DistUpgradeRules.AfterCheck(after, _Bookworm, 1), Is.Null);
                Assert.That(DistUpgradeRules.AfterCheck(after with { FailedUnits = 0 }, _Bookworm, null), Is.Null);
                Assert.That(DistUpgradeRules.AfterCheck(after with { FailedUnits = 3 }, _Bookworm, 1), Is.Not.Null, "plus d'unités en échec qu'avant");
                Assert.That(DistUpgradeRules.AfterCheck(after with { Codename = "bookworm" }, _Bookworm, 1), Is.Not.Null, "toujours en 12");
            });
        }

        void Arguments_WhenOutOfTheScriptRules_ShouldSendNothing()
        {
            var pve = DistUpgradeRules.Next(DistUpgradeSystem.ProxmoxVe, 8)!;
            Assert.Multiple(() =>
            {
                Assert.That(DistUpgradeRules.RunArgument(101, _Bookworm, "abc123def", []), Is.EqualTo("101:bookworm:trixie:abc123def"));
                Assert.That(DistUpgradeRules.RunArgument(101, _Bookworm, "abc123def", ["docker.list", "pg.sources"]), Is.EqualTo("101:bookworm:trixie:abc123def:docker.list,pg.sources"));
                Assert.That(DistUpgradeRules.RunArgument(99, _Bookworm, "abc123def", []), Is.Null);
                Assert.That(DistUpgradeRules.RunArgument(101, _Bookworm, "ABC", []), Is.Null);
                Assert.That(DistUpgradeRules.RunArgument(101, _Bookworm, "abc123def", ["a;b.list"]), Is.Null);
                Assert.That(DistUpgradeRules.RunArgument(101, _Bookworm, "abc123def", [.. Enumerable.Range(0, 21).Select(i => $"r{i}.list")]), Is.Null);
                Assert.That(DistUpgradeRules.ReposArgument(pve, []), Is.EqualTo("bookworm:trixie"));
                Assert.That(DistUpgradeRules.ReposArgument(pve, ["ceph.list"]), Is.EqualTo("bookworm:trixie:ceph.list"));
                Assert.That(DistUpgradeRules.ReposArgument(pve, ["x y.list"]), Is.Null);
                Assert.That(DistUpgradeRules.CheckArgument(100), Is.EqualTo("100"));
                Assert.That(DistUpgradeRules.SnapshotName(_Bookworm, new DateTimeOffset(2026, 11, 12, 15, 30, 0, TimeSpan.Zero)), Is.EqualTo("avant-trixie-20261112-1530"));
                // The same bounds as the script: the built argument passes its regex.
                var script = NodeSshRules.NodeScript();
                Assert.That(script, Does.Contain("dist-upgrade) printf '%s' \"$arg\" | LC_ALL=C grep -Eq '^[1-9][0-9]{2,8}:[a-z]{3,12}:[a-z]{3,12}:[a-z0-9]{6,16}(:"));
            });
        }

        void Failure_WhenTheScriptEnds_ShouldTellWhetherTheVmWasTouched()
        {
            Assert.Multiple(() =>
            {
                foreach (var code in new[] { 10, 11, 12, 13, 14, 20 })
                    Assert.That(DistUpgradeRules.Failure(code).Touched, Is.False, $"code {code} : rien touché");
                foreach (var code in new[] { 21, 22, 99 })
                    Assert.That(DistUpgradeRules.Failure(code).Touched, Is.True, $"code {code} : paquets changés");
                Assert.That(DistUpgradeRules.RepoLines(["x", " wilco: repo disabled: /etc/apt/sources.list.d/docker.list", "wilco: step=update"]),
                    Is.EqualTo(new[] { "wilco: repo disabled: /etc/apt/sources.list.d/docker.list" }));
                Assert.That(DistUpgradeRules.RepoWarning(["wilco: repo disabled: /etc/apt/sources.list.d/a.list", "wilco: repo enabled for trixie: /etc/apt/sources.list.d/a.list"]),
                    Is.Null, "tous rendus : pas d'avertissement");
                Assert.That(DistUpgradeRules.RepoWarning(["wilco: repo left disabled: /etc/apt/sources.list.d/b.list", "wilco: repo refused by apt: /etc/apt/sources.list.d/c.list"]),
                    Does.Contain("/etc/apt/sources.list.d/b.list").And.Contain("/etc/apt/sources.list.d/c.list"), "un seul avertissement, chaque dépôt nommé");
                Assert.That(DistUpgradeRules.Step(["wilco: step=update", "Get:1 …", "wilco: step=full-upgrade"]), Is.EqualTo("full-upgrade"));
            });
        }

        void Pve8to9_WhenParsed_ShouldReadSectionsLinesAndSummary()
        {
            var report = Pve8to9Rules.Parse("pve1", Pve8to9Output(fail: false));
            Assert.Multiple(() =>
            {
                Assert.That(report.Lines.Count(l => l.Status == Pve8to9Status.Pass), Is.EqualTo(3));
                Assert.That(report.Lines.Single(l => l.Status == Pve8to9Status.Warn).Text, Does.Contain("100, 101"), "suite indentée jointe");
                Assert.That(report.Lines.Single(l => l.Status == Pve8to9Status.Warn).Section, Is.EqualTo("CHECKING VIRTUAL GUEST RESOURCE PROPERTIES"));
                Assert.That((report.Passed, report.Warnings, report.Failures, report.Skipped), Is.EqualTo((30, 1, 0, 2)), "nombres du résumé");
                Assert.That(report.Raw.Any(l => l.Contains('\u001b', StringComparison.Ordinal)), Is.False, "couleurs retirées");
                Assert.That(Pve8to9Rules.Passes(report), Is.True, "un WARN ne bloque pas");
            });
        }

        void Pve8to9_WhenAFailOrNothingIsRead_ShouldNotPass()
        {
            Assert.Multiple(() =>
            {
                Assert.That(Pve8to9Rules.Passes(Pve8to9Rules.Parse("pve1", Pve8to9Output(fail: true))), Is.False);
                Assert.That(Pve8to9Rules.Passes(Pve8to9Rules.Parse("pve1", ["FAIL: no quorum"])), Is.False, "FAIL sans résumé");
                Assert.That(Pve8to9Rules.Passes(Pve8to9Rules.Parse("pve1", [])), Is.False, "rien lu");
                Assert.That(Pve8to9Rules.Passes(new Pve8to9ReportDto { Node = "pve1", Error = "pve8to9 absent" }), Is.False);
                Assert.That(Pve8to9Rules.Passes(null), Is.False);
            });
        }

        void Sequence_WhenAStepFails_ShouldStopThereAndNeverGoOn()
        {
            Assert.Multiple(() =>
            {
                var done = DistUpgradeSequence.VmSteps.Aggregate(DistUpgradeSequence.Start<VmUpgradeStep>(), (s, _) => DistUpgradeSequence.Advance(s, true));
                Assert.That(done.Done, Is.True);
                Assert.That(DistUpgradeSequence.Current(done), Is.Null);
                foreach (var failing in DistUpgradeSequence.VmSteps)
                    CheckStop(failing);
                foreach (var failing in DistUpgradeSequence.NodeSteps)
                    CheckStop(failing);
                Assert.That(DistUpgradeSequence.Touched(VmUpgradeStep.Snapshot), Is.False);
                Assert.That(DistUpgradeSequence.Touched(VmUpgradeStep.Upgrade), Is.True, "retour au snapshot proposé dès la montée");
                Assert.That(DistUpgradeSequence.Touched(NodeUpgradeStep.Pve8to9), Is.False);
                Assert.That(DistUpgradeSequence.Touched(NodeUpgradeStep.Repos), Is.True);
                Assert.That(DistUpgradeSequence.NextSteps(VmUpgradeStep.Checks), Is.Not.EqualTo(DistUpgradeSequence.NextSteps(VmUpgradeStep.Upgrade)));
                Assert.That(DistUpgradeSequence.NodeSteps.Select(DistUpgradeSequence.NextSteps), Has.All.Not.Empty);
            });

            static void CheckStop<TStep>(TStep failing) where TStep : struct, Enum
            {
                var state = DistUpgradeSequence.Start<TStep>();
                while (!EqualityComparer<TStep?>.Default.Equals(DistUpgradeSequence.Current(state), failing))
                    state = DistUpgradeSequence.Advance(state, true);
                state = DistUpgradeSequence.Advance(state, false);
                Assert.That((state.Stopped, state.Failed, state.Done), Is.EqualTo((true, (TStep?)failing, false)), $"arrêt sur {failing}");
                Assert.That(DistUpgradeSequence.Current(state), Is.Null, $"plus rien après {failing}");
                Assert.That(DistUpgradeSequence.Advance(state, true), Is.EqualTo(state), $"un succès après {failing} ne relance rien");
            }
        }

        void Script_WhenVersion69_ShouldWireTheVerbsAndOnlyReadsGoUnarmed()
        {
            var verbs = new[] { NodeSshCommand.DistCheck, NodeSshCommand.DistUpgrade, NodeSshCommand.Pve8to9, NodeSshCommand.PveUpgrade, NodeSshCommand.RepoBack };
            var script = NodeSshRules.NodeScript();
            Assert.Multiple(() =>
            {
                Assert.That(NodeSshRules.ScriptVersion, Is.GreaterThanOrEqualTo(NodeSshRules.DistUpgradeSince));
                foreach (var verb in verbs)
                {
                    Assert.That(NodeSshRules.MinVersion(verb), Is.EqualTo(NodeSshRules.DistUpgradeSince), $"{verb}");
                    Assert.That(script, Does.Contain($"\n  {NodeSshRules.Wire(verb)})").Or.Contain($"\r\n  {NodeSshRules.Wire(verb)})"), $"{verb} dans le case");
                }

                Assert.That(NodeSshRules.Modifies(NodeSshCommand.DistCheck), Is.False);
                Assert.That(NodeSshRules.Modifies(NodeSshCommand.Pve8to9), Is.False);
                Assert.That(NodeSshRules.Modifies(NodeSshCommand.DistUpgrade), Is.True, "armé et audité");
                Assert.That(NodeSshRules.Modifies(NodeSshCommand.PveUpgrade), Is.True);
                Assert.That(NodeSshRules.Modifies(NodeSshCommand.RepoBack), Is.True);
                Assert.That(script, Does.Not.Contain("@DIST").And.Not.Contain("@MAJORUNIT@").And.Not.Contain("@REPONAME@"), "gabarits posés");
                Assert.That(script, Does.Contain("--force-confold"), "fichiers de configuration modifiés gardés");
                foreach (var part in new[] { NodeScriptParts.Between("\ndist_files() ", "\n# Tools the script needs"), NodeScriptParts.Between("\n  dist-check) ", "\n  snippet-agent) ") })
                {
                    Assert.That(Regex.Matches(part, "\\brm (?<what>.*?\"[^\"]*\")").Select(m => m.Groups["what"].Value).Distinct(),
                        Is.SubsetOf(new[] { "-f \"${dist_undo:?}\"", "-f \"${1:?}\"", "-f \"${f:?}.part\"" }), "jamais un dépôt effacé : la note du retour et le fichier en cours d'écriture");
                    Assert.That(part, Does.Not.Contain("autoremove"));
                }
            });
        }

        void Script_WhenSentIntoAGuest_ShouldBeAsciiWithoutApostrophe()
        {
            var script = NodeSshRules.NodeScript().Replace("\r\n", "\n", StringComparison.Ordinal);
            var bodies = Regex.Matches(script, "(?m)^\\s*(?<name>dist_check|dist_run)='(?<body>[^']*)'").Select(m => (m.Groups["name"].Value, m.Groups["body"].Value)).ToList();
            Assert.That(bodies.Select(b => b.Item1), Is.EquivalentTo(new[] { "dist_check", "dist_run" }));
            foreach (var (name, body) in bodies)
            {
                Assert.That(body.All(c => c < 128), Is.True, $"{name} en ASCII");
                Assert.That(body, Does.Contain("fin()").Or.Contain("dist_uris"), $"{name} entier (pas coupé par une apostrophe)");
            }

            Assert.That(bodies.Single(b => b.Item1 == "dist_run").Item2, Does.EndWith("fin 0 1 dist-upgrade"), "dist_run entier");
        }

        void Script_WhenRun_ShouldSwapAndSortLikeTheCSharpMirror()
        {
            // The node's functions (outside the VM's strings) run by sh on test files.
            var script = NodeSshRules.NodeScript().Replace("\r\n", "\n", StringComparison.Ordinal);
            var functions = string.Join('\n', script.Split('\n')
                .SkipWhile(l => !l.StartsWith("dist_files()", StringComparison.Ordinal))
                .TakeWhile(l => !l.StartsWith("dist_node_repos()", StringComparison.Ordinal)));
            Assert.That(functions, Does.Contain("dist_swap()"));
            var dir = Directory.CreateTempSubdirectory("wilco-dist-");
            try
            {
                var cases = new Dictionary<string, (string Content, AptSourceKind Kind)>
                {
                    ["a.list"] = ("# deb http://deb.debian.org/debian bookworm main\ndeb [signed-by=/k/bookworm.gpg] http://deb.debian.org/debian bookworm-updates main\n"
                                  + "deb-src  http://security.debian.org/debian-security   bookworm-security main\n", AptSourceKind.Official),
                    ["b.sources"] = ("Types: deb\nURIs: http://deb.debian.org/debian\nSuites: bookworm bookworm-updates\nComponents: main\n", AptSourceKind.Official),
                    ["c.list"] = ("deb https://download.docker.com/linux/debian bookworm stable\n", AptSourceKind.ThirdParty),
                    ["d.list"] = ("deb http://download.proxmox.com/debian/pve bookworm pve-no-subscription\n", AptSourceKind.Proxmox),
                    ["e.list"] = ("deb http://deb.debian.org/debian bookworm main\ndeb https://repo.example.com/apt bookworm main\n", AptSourceKind.Mixed),
                    ["f.list"] = ("# all commented\n", AptSourceKind.Empty)
                };
                foreach (var (name, (content, _)) in cases)
                    File.WriteAllText(Path.Combine(dir.FullName, name), content);
                foreach (var (name, (content, kind)) in cases)
                {
                    var path = Path.Combine(dir.FullName, name);
                    Assert.That(Sh($"{functions}\ndist_kind \"$1\"", path).Trim(), Is.EqualTo(kind.ToString() switch
                    {
                        "Official" => "official", "ThirdParty" => "third", "Proxmox" => "proxmox", "Mixed" => "mixed", _ => "empty"
                    }), $"nature de {name}");
                    Assert.That(Sh($"{functions}\ndist_swap \"$1\" bookworm trixie", path), Is.EqualTo(DistUpgradeRules.Swap(content, "bookworm", "trixie")),
                        $"réécriture de {name} : même résultat qu'en C#");
                }
            }
            finally
            {
                dir.Delete(true);
            }

            static string Sh(string body, string argument)
            {
                using var sh = Process.Start(new ProcessStartInfo("/bin/sh", ["-c", body, "sh", argument]) { RedirectStandardOutput = true, RedirectStandardError = true })!;
                var output = sh.StandardOutput.ReadToEnd();
                var error = sh.StandardError.ReadToEnd();
                sh.WaitForExit();
                Assert.That(sh.ExitCode, Is.Zero, error);
                return output;
            }
        }
    }

    private static string[] CheckOutput() =>
    [
        "os=debian ver=12 code=bookworm", "free=5000000", "boot=300000", "pend=0", "failed=1",
        "file=/etc/apt/sources.list", "uri=http://deb.debian.org/debian bookworm", "uri=http://security.debian.org/debian-security bookworm-security",
        "file=/etc/apt/sources.list.d/debian.sources", "uri=http://deb.debian.org/debian", "suite=bookworm", "suite=bookworm-updates",
        "file=/etc/apt/sources.list.d/docker.list", "uri=https://download.docker.com/linux/debian bookworm",
        "file=/etc/apt/sources.list.d/old.list"
    ];

    private static string[] Pve8to9Output(bool fail) =>
    [
        "\x1B[1m= CHECKING VERSION INFORMATION FOR PVE PACKAGES =\x1B[0m", "", "Checking for package updates..", "\x1B[32mPASS: all packages up-to-date\x1B[0m",
        "PASS: proxmox-ve package has version >= 8.4-0", "", "= CHECKING CLUSTER HEALTH/SETTINGS =", "",
        fail ? "FAIL: corosync.conf (5) and pmxcfs (6) don't agree about size of nodelist." : "PASS: systemd unit 'pve-cluster.service' is in state 'active'",
        "SKIP: no hyper-converged ceph setup detected!", "", "= CHECKING VIRTUAL GUEST RESOURCE PROPERTIES =", "",
        "WARN: VMs with the machine version 'pc-i440fx-8.0' pinned:", "    100, 101", "", "= SUMMARY =", "", "TOTAL:    33", "PASSED:   30", "SKIPPED:  2",
        "WARNINGS: 1", $"FAILURES: {(fail ? 1 : 0)}", "", "ATTENTION: Please check the output for detailed information!"
    ];
}
