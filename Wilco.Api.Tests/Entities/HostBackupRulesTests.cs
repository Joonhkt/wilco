using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     Backup of a host's configuration: "host-backup" and "host-restore" arguments built and checked like the script
///     (nothing injectable, secret never as an argument), folder set next to it, diff commands, night slot and grid of nights.
/// </summary>
[TestFixture]
public sealed class HostBackupRulesTests
{
    private const string Repo = "wilco@pbs!wilco@pbs-paris.example.com:8007:backups";

    private static readonly TimeZoneInfo _Paris = TimeZoneInfo.FindSystemTimeZoneById(OperatingSystem.IsWindows() ? "Romance Standard Time" : "Europe/Paris");

    private static readonly TimeOnly _Night = new(3, 10);

    private static readonly (string token, string host, int port, string store, string? expected)[] Repository_ShouldKeepOnlyWhatTheScriptAcceptsCases =
    [
        ("wilco@pbs!wilco", "pbs-paris.example.com", 8007, "backups", Repo),
        ("root@pam", "172.21.3.20", 8007, "store_1", "root@pam@172.21.3.20:8007:store_1"),
        ("manager@pbs!tok", "::1", 8007, "backups", null),
        ("manager@pbs!tok;reboot", "pbs", 8007, "backups", null),
        ("manager@pbs!tok", "pbs", 0, "backups", null),
        ("manager@pbs!tok", "pbs", 8007, "back ups", null),
        ("manager@pbs!tok", "$(id)", 8007, "backups", null),
    ];

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("NodeScript_ShouldControlTheHostBackupArgumentsAndNeverOverwrite", NodeScript_ShouldControlTheHostBackupArgumentsAndNeverOverwrite),
            ("FolderAndDiff_ShouldPutTheCopyBesideAndCompareEachPart", FolderAndDiff_ShouldPutTheCopyBesideAndCompareEachPart),
            ("Nights_ShouldMarkCopiesMissedNightsAndNothingBeforeTheFirstCopy", Nights_ShouldMarkCopiesMissedNightsAndNothingBeforeTheFirstCopy),
            ("RestoreArgument_ShouldJoinTheChosenPartsInOrderOnce", RestoreArgument_ShouldJoinTheChosenPartsInOrderOnce),
            ("Input_ShouldCarryTheSecretOnStdinAndRefuseAnythingThatWouldSplitIt", Input_ShouldCarryTheSecretOnStdinAndRefuseAnythingThatWouldSplitIt),
            ("Repository_ShouldKeepOnlyWhatTheScriptAccepts", Repository_ShouldKeepOnlyWhatTheScriptAccepts),
            ("BackupArgument_WhenBuilt_ShouldStayWithinTheScriptBounds", BackupArgument_WhenBuilt_ShouldStayWithinTheScriptBounds),
            ("ChooseStorageAndRefusal_ShouldFollowTheDatacenterDefault", ChooseStorageAndRefusal_ShouldFollowTheDatacenterDefault),
            ("CopyDay_WhenTheCopyWasMadeDuringTheDay_ShouldNotSayTonight", CopyDay_WhenTheCopyWasMadeDuringTheDay_ShouldNotSayTonight),
            ("DateDeSauvegardeHorsPlageEstRefusee", () => Assert.Multiple(() =>
            {
                Assert.That(HostBackupRules.RestoreRefusal(new HostRestoreRequest { BackupTime = 99999999999999, Parts = [HostRestorePart.Etc] }), Is.EqualTo(Messages.HostRestore_NoCopy));
                Assert.That(HostBackupRules.RestoreRefusal(new HostRestoreRequest { BackupTime = 253402300800, Parts = [HostRestorePart.Etc] }), Is.EqualTo(Messages.HostRestore_NoCopy));
                Assert.That(HostBackupRules.RestoreRefusal(new HostRestoreRequest { BackupTime = 253402300799, Parts = [HostRestorePart.Etc] }), Is.Null);
            })),
            ("Slots_ShouldFollowTheLocalNightTime", Slots_ShouldFollowTheLocalNightTime),
            ("BackupArgument_WhenTheIdWouldBeRefused_ShouldBeNull", BackupArgument_WhenTheIdWouldBeRefused_ShouldBeNull),
            ("ScriptTooOld_WhenTheNodeScriptPredatesHostBackup_ShouldSaySoAndTryNothing", ScriptTooOld_WhenTheNodeScriptPredatesHostBackup_ShouldSaySoAndTryNothing),
            ("Nights_BeforeTonightsSlot_ShouldEndYesterday", Nights_BeforeTonightsSlot_ShouldEndYesterday),
            ("""PruneFailed_WhenTheScriptSaysSo_ShouldBeTrue ("Duration: 1.64s\nprune=failed\nhost-backup=done\n", true)""", () => PruneFailed_WhenTheScriptSaysSo_ShouldBeTrue("Duration: 1.64s\nprune=failed\nhost-backup=done\n", true)),
            ("""PruneFailed_WhenTheScriptSaysSo_ShouldBeTrue ("Duration: 1.64s\nprune=done\nhost-backup=done\n", false)""", () => PruneFailed_WhenTheScriptSaysSo_ShouldBeTrue("Duration: 1.64s\nprune=done\nhost-backup=done\n", false)),
            ("PruneFailed_WhenTheScriptSaysSo_ShouldBeTrue (null, false)", () => PruneFailed_WhenTheScriptSaysSo_ShouldBeTrue(null, false)),
            ("""BackupId_WhenTwoClustersHaveTheSameNodeName_ShouldKeepThemApart ("Cobalt", "pve1")""", () => Assert.That(BackupId_WhenTwoClustersHaveTheSameNodeName_ShouldKeepThemApart("Cobalt", "pve1"), Is.EqualTo("cobalt-pve1"))),
            ("""BackupId_WhenTwoClustersHaveTheSameNodeName_ShouldKeepThemApart ("Paris DC1", "pve-node-01")""", () => Assert.That(BackupId_WhenTwoClustersHaveTheSameNodeName_ShouldKeepThemApart("Paris DC1", "pve-node-01"), Is.EqualTo("paris-dc1-pve-node-01"))),
            ("""BackupId_WhenTwoClustersHaveTheSameNodeName_ShouldKeepThemApart ("Évry Nord", "pve1")""", () => Assert.That(BackupId_WhenTwoClustersHaveTheSameNodeName_ShouldKeepThemApart("Évry Nord", "pve1"), Is.EqualTo("evry-nord-pve1"))),
            ("""BackupId_WhenTwoClustersHaveTheSameNodeName_ShouldKeepThemApart ("***", "pve1")""", () => Assert.That(BackupId_WhenTwoClustersHaveTheSameNodeName_ShouldKeepThemApart("***", "pve1"), Is.EqualTo("dc-pve1"))),
            ("""BackupId_WhenTwoClustersHaveTheSameNodeName_ShouldKeepThemApart ("Cobalt", "")""", () => Assert.That(BackupId_WhenTwoClustersHaveTheSameNodeName_ShouldKeepThemApart("Cobalt", ""), Is.Null)),
            ("BackupId_WhenTheDatacenterIsRenamed_ShouldStayTheSame", () => Assert.Multiple(() =>
            {
                Assert.That(HostBackupRules.BackupId(3, "pve1"), Is.EqualTo("dc3-pve1"), "n° du datacenter, pas son nom");
                Assert.That(HostBackupRules.BackupId(4, "pve1"), Is.EqualTo("dc4-pve1"));
                Assert.That(HostBackupRules.BackupId(0, "pve1"), Is.Null);
                Assert.That(HostBackupRules.BackupId(3, " "), Is.Null);
            })),
            ("LegacyBackupId_WhenTheNameLooksLikeAStableId_ShouldBeNull", () =>
                Assert.That(HostBackupRules.LegacyBackupId("DC2", "pve1"), Is.Null, "« dc2-pve1 » serait le groupe du datacenter n° 2")));

        void NodeScript_ShouldControlTheHostBackupArgumentsAndNeverOverwrite()
        {
            var script = NodeSshRules.NodeScript();

            Assert.Multiple(() =>
            {
                Assert.That(NodeSshRules.MinVersion(NodeSshCommand.HostBackup), Is.EqualTo(19));
                Assert.That(NodeSshRules.Modifies(NodeSshCommand.HostBackup), Is.True, "écrit dans le PBS (purge) : veto et audit, dispense de la liste blanche");
                Assert.That(NodeSshRules.Modifies(NodeSshCommand.HostRestore), Is.True, "armement et audit");
                Assert.That(script, Does.Contain("IFS= read -r secret"), "secret lu sur l'entrée standard");
                Assert.That(script, Does.Contain("case \"$repo\" in ''|*[!A-Za-z0-9@!:._-]*) refuse ;; esac"));
                Assert.That(script, Does.Contain("case \"$id\" in *-\"$node\") ;; *) refuse ;; esac"), "id du groupe : toujours ce nœud");
                Assert.That(script, Does.Contain("--backup-type host --backup-id \"$id\"").And.Contain("prune \"host/$id\"").And.Contain("restore \"host/$id/$when\""),
                    "lecture, purge et restauration sur le même id datacenter-nœud");
                Assert.That(script, Does.Contain("--exclude '/restauration-*'"), "les copies déjà posées ne repartent pas dans root.pxar");
                Assert.That(script, Does.Contain("dest=/root/restauration-$day").And.Contain("[ ! -e \"$dest\" ] ||"), "posé à côté, jamais par-dessus");
                Assert.That(script, Does.Contain("trap 'rm -rf \"$dest\"' EXIT").And.Contain("trap - EXIT"), "rien ne reste après un échec");
                Assert.That(script, Does.Contain("set -- pve-cluster.pxar:/var/lib/pve-cluster etc.pxar:/etc root.pxar:/root"), "rien des VM");
            });
        }

        void FolderAndDiff_ShouldPutTheCopyBesideAndCompareEachPart()
        {
            var copy = new DateTimeOffset(2026, 10, 20, 1, 10, 0, TimeSpan.Zero);
            var folder = HostBackupRules.Folder(copy, _Paris);

            Assert.Multiple(() =>
            {
                Assert.That(folder, Is.EqualTo("/root/restauration-20-10-0310"));
                Assert.That(HostBackupRules.Folder(new DateTimeOffset(2026, 10, 20, 8, 12, 0, TimeSpan.Zero), _Paris), Is.EqualTo("/root/restauration-20-10-1012"),
                    "deux copies du même jour : deux dossiers");
                Assert.That(HostBackupRules.Stamp(new DateTimeOffset(2026, 10, 19, 23, 30, 0, TimeSpan.Zero), _Paris), Is.EqualTo("20-10-0130"), "heure locale");
                Assert.That(HostBackupRules.DiffCommands(folder, [HostRestorePart.Network]),
                    Is.EqualTo(new[] { "diff -r /root/restauration-20-10-0310/etc/network /etc/network" }));
                Assert.That(HostBackupRules.DiffCommands(folder, [HostRestorePart.Ssh, HostRestorePart.Cluster]), Is.EqualTo(new[]
                {
                    "diff -r /root/restauration-20-10-0310/etc/ssh /etc/ssh", "diff -r /root/restauration-20-10-0310/root/.ssh /root/.ssh",
                    "diff -r /root/restauration-20-10-0310/var/lib/pve-cluster /var/lib/pve-cluster"
                }));
            });
        }

        void Nights_ShouldMarkCopiesMissedNightsAndNothingBeforeTheFirstCopy()
        {
            var now = new DateTimeOffset(2026, 10, 20, 8, 0, 0, TimeSpan.Zero);
            DateTimeOffset Night(int day) => new(2026, 10, day, 1, 10, 0, TimeSpan.Zero);
            var copies = new[] { Night(20), Night(19), Night(17), Night(16) };

            var nights = HostBackupRules.Nights(copies, now, _Paris, _Night, 7);

            Assert.Multiple(() =>
            {
                Assert.That(nights.Select(n => n.Date), Is.EqualTo(Enumerable.Range(14, 7).Select(d => new DateOnly(2026, 10, d))), "la plus ancienne d'abord, jusqu'à ce matin");
                Assert.That(nights.Select(n => n.State), Is.EqualTo(new[]
                {
                    HostBackupNightState.None, HostBackupNightState.None, HostBackupNightState.Ok, HostBackupNightState.Ok, HostBackupNightState.Missed,
                    HostBackupNightState.Ok, HostBackupNightState.Ok
                }));
                Assert.That(HostBackupRules.Nights([], now, _Paris, _Night, 14).All(n => n.State == HostBackupNightState.None), Is.True, "jamais sauvegardé");
            });
        }

        void RestoreArgument_ShouldJoinTheChosenPartsInOrderOnce()
        {
            Assert.Multiple(() =>
            {
                Assert.That(HostBackupRules.RestoreArgument(1760922600, [HostRestorePart.Ssh, HostRestorePart.Network, HostRestorePart.Ssh], "20-10-0310", "cobalt-pve1",
                        "pve-paris", Repo),
                    Is.EqualTo("1760922600,network+ssh,20-10-0310,cobalt-pve1,pve-paris," + Repo));
                Assert.That(HostBackupRules.RestoreArgument(1760922600, [], "20-10-0310", "cobalt-pve1", null, Repo), Is.Null, "rien à reprendre");
                Assert.That(HostBackupRules.RestoreArgument(0, [HostRestorePart.Etc], "20-10-0310", "cobalt-pve1", null, Repo), Is.Null);
                Assert.That(HostBackupRules.RestoreArgument(1760922600, [HostRestorePart.Etc], "20-10", "cobalt-pve1", null, Repo), Is.Null, "jj-mm-hhmm");
                Assert.That(HostBackupRules.RestoreArgument(1760922600, [HostRestorePart.Etc], "20-10-0310", "a b", null, Repo), Is.Null, "id");
                Assert.That(HostBackupRules.RestoreArgument(1760922600, [(HostRestorePart)42], "20-10-0310", "cobalt-pve1", null, Repo), Is.Null);
                Assert.That(HostBackupRules.RestoreArgument(1760922600, [HostRestorePart.Etc], "20-10-0310", "cobalt-pve1", null, "x;reboot"), Is.Null);
            });
        }

        void Input_ShouldCarryTheSecretOnStdinAndRefuseAnythingThatWouldSplitIt()
        {
            const string fingerprint = "A5:3C:17:9E:2B:44:0F:81:6D:C2:97:30:5E:B8:14:AA:6F:02:D9:3B:71:C4:58:E6:0A:9D:23:F1:BC:47:86:15";

            Assert.Multiple(() =>
            {
                Assert.That(HostBackupRules.Input("s3cret", fingerprint), Is.EqualTo("s3cret\n" + fingerprint.ToLowerInvariant() + "\n"));
                Assert.That(HostBackupRules.Input("s3cret", fingerprint.Replace(":", "", StringComparison.Ordinal)), Does.EndWith(fingerprint.ToLowerInvariant() + "\n"));
                Assert.That(HostBackupRules.Input("s3cret", null), Is.EqualTo("s3cret\n\n"), "pas d'empreinte : certificat reconnu");
                Assert.That(HostBackupRules.Input("s3\ncret", null), Is.Null, "une ligne de plus serait lue comme l'empreinte");
                Assert.That(HostBackupRules.Input("", null), Is.Null);
                Assert.That(HostBackupRules.Input("s3cret", "zz:zz"), Is.Null);
                Assert.That(HostBackupRules.BackupArgument(14, "cobalt-pve1", "", Repo), Does.Not.Contain("s3cret"), "jamais en argument");
            });
        }

        void Repository_ShouldKeepOnlyWhatTheScriptAccepts()
        {
            var fautes = new List<string>();
            foreach (var (token, host, port, store, expected) in Repository_ShouldKeepOnlyWhatTheScriptAcceptsCases)
            {
                try { Check(token, host, port, store, expected); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({token}, {host}, {port}, {store}, {expected}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(string token, string host, int port, string store, string? expected)
            {
                Assert.That(HostBackupRules.Repository(token, host, port, store), Is.EqualTo(expected));
            }
        }

        void BackupArgument_WhenBuilt_ShouldStayWithinTheScriptBounds()
        {
            var fautes = new List<string>();
            foreach (var (keep, ns, expected) in BackupArgument_WhenBuilt_ShouldStayWithinTheScriptBoundsCases)
            {
                try { Check(keep, ns, expected); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({keep}, {ns}, {expected}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(int keep, string ns, string? expected)
            {
                Assert.That(HostBackupRules.BackupArgument(keep, "cobalt-pve1", ns, Repo), Is.EqualTo(expected));
            }
        }

        void ChooseStorageAndRefusal_ShouldFollowTheDatacenterDefault()
        {
            Assert.Multiple(() =>
            {
                Assert.That(HostBackupRules.ChooseStorage("pbs2", ["pbs1", "pbs2"]), Is.EqualTo("pbs2"));
                Assert.That(HostBackupRules.ChooseStorage("local", ["pbs1"]), Is.EqualTo("pbs1"), "le seul stockage PBS");
                Assert.That(HostBackupRules.ChooseStorage(null, ["pbs1", "pbs2"]), Is.Null, "plusieurs sans défaut");
                Assert.That(HostBackupRules.ChooseStorage(null, []), Is.Null);
                Assert.That(HostBackupRules.RestoreRefusal(new HostRestoreRequest { BackupTime = 1, Parts = [] }), Is.EqualTo(Messages.HostRestore_NoPart));
                Assert.That(HostBackupRules.RestoreRefusal(new HostRestoreRequest { Parts = [HostRestorePart.Etc] }), Is.EqualTo(Messages.HostRestore_NoCopy));
                Assert.That(HostBackupRules.RestoreRefusal(new HostRestoreRequest { BackupTime = 1, Parts = [HostRestorePart.Etc] }), Is.Null);
            });
        }

        void CopyDay_WhenTheCopyWasMadeDuringTheDay_ShouldNotSayTonight()
        {
            var now = new DateTimeOffset(2026, 10, 20, 14, 0, 0, TimeSpan.Zero); // 16:00 in Paris

            Assert.Multiple(() =>
            {
                Assert.That(HostBackupRules.CopyDay(new DateTimeOffset(2026, 10, 20, 1, 10, 0, TimeSpan.Zero), now, _Paris), Is.EqualTo(Messages.HostBackup_Day_Night), "03:10");
                Assert.That(HostBackupRules.CopyDay(new DateTimeOffset(2026, 10, 20, 8, 12, 0, TimeSpan.Zero), now, _Paris), Is.EqualTo(Messages.HostBackup_Day_Today),
                    "10:12, Sauvegarder maintenant");
                Assert.That(HostBackupRules.CopyDay(new DateTimeOffset(2026, 10, 20, 4, 0, 0, TimeSpan.Zero), now, _Paris), Is.EqualTo(Messages.HostBackup_Day_Today), "06:00");
                Assert.That(HostBackupRules.CopyDay(new DateTimeOffset(2026, 10, 19, 1, 10, 0, TimeSpan.Zero), now, _Paris), Is.EqualTo(Messages.HostBackup_Day_Yesterday));
                Assert.That(HostBackupRules.CopyDay(new DateTimeOffset(2026, 10, 17, 1, 10, 0, TimeSpan.Zero), now, _Paris), Is.EqualTo("le 17/10"));
            });
        }

        void Slots_ShouldFollowTheLocalNightTime()
        {
            var morning = new DateTimeOffset(2026, 10, 20, 8, 0, 0, TimeSpan.Zero);
            var early = new DateTimeOffset(2026, 10, 20, 0, 30, 0, TimeSpan.Zero);

            Assert.Multiple(() =>
            {
                Assert.That(HostBackupRules.LatestSlot(morning, _Paris, _Night), Is.EqualTo(new DateTimeOffset(2026, 10, 20, 3, 10, 0, TimeSpan.FromHours(2))));
                Assert.That(HostBackupRules.LatestSlot(early, _Paris, _Night), Is.EqualTo(new DateTimeOffset(2026, 10, 19, 3, 10, 0, TimeSpan.FromHours(2))));
                Assert.That(HostBackupRules.NextSlot(morning, _Paris, _Night), Is.EqualTo(new DateTimeOffset(2026, 10, 21, 3, 10, 0, TimeSpan.FromHours(2))));
                Assert.That(HostBackupRules.ParseTime("4:05", _Night), Is.EqualTo(new TimeOnly(4, 5)));
                Assert.That(HostBackupRules.ParseTime("25:00", _Night), Is.EqualTo(_Night), "illisible : l'heure par défaut");
            });
        }

        void BackupArgument_WhenTheIdWouldBeRefused_ShouldBeNull()
        {
            Assert.Multiple(() =>
            {
                Assert.That(HostBackupRules.BackupArgument(14, "a,b", "", Repo), Is.Null, "une virgule décalerait les champs");
                Assert.That(HostBackupRules.BackupArgument(14, "-pve1", "", Repo), Is.Null);
                Assert.That(HostBackupRules.BackupArgument(14, null, "", Repo), Is.Null);
                Assert.That(HostBackupRules.BackupArgument(14, new string('a', 101), "", Repo), Is.Null);
            });
        }

        void ScriptTooOld_WhenTheNodeScriptPredatesHostBackup_ShouldSaySoAndTryNothing()
        {
            Assert.Multiple(() =>
            {
                Assert.That(HostBackupRules.ScriptTooOld(17), Is.True);
                Assert.That(HostBackupRules.ScriptTooOld(18), Is.True);
                Assert.That(HostBackupRules.ScriptTooOld(19), Is.False);
                Assert.That(HostBackupRules.ScriptTooOld(null), Is.False, "version pas encore lue : relue avant la commande");
            });
        }

        void Nights_BeforeTonightsSlot_ShouldEndYesterday()
        {
            var now = new DateTimeOffset(2026, 10, 20, 0, 30, 0, TimeSpan.Zero); // 02:30 in Paris

            var nights = HostBackupRules.Nights([new DateTimeOffset(2026, 10, 19, 1, 10, 0, TimeSpan.Zero)], now, _Paris, _Night, 3);

            Assert.That(nights[^1], Is.EqualTo(new HostBackupNightDto { Date = new DateOnly(2026, 10, 19), State = HostBackupNightState.Ok }));
        }

        void PruneFailed_WhenTheScriptSaysSo_ShouldBeTrue(string? output, bool failed) =>
            Assert.That(HostBackupRules.PruneFailed(output), Is.EqualTo(failed));

        string? BackupId_WhenTwoClustersHaveTheSameNodeName_ShouldKeepThemApart(string datacenter, string node) =>
            HostBackupRules.LegacyBackupId(datacenter, node);
    }

    private static readonly (int keep, string ns, string? expected)[] BackupArgument_WhenBuilt_ShouldStayWithinTheScriptBoundsCases =
    [
        (14, "pve-paris", "14,cobalt-pve1,pve-paris," + Repo),
        (1, "", "1,cobalt-pve1,_," + Repo),
        (999, "a/b", "999,cobalt-pve1,a/b," + Repo),
        (0, "", null),
        (1000, "", null),
        (14, "ns;rm", null),
        (14, "/root", null),
    ];
}
