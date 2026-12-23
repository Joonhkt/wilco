using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>VM page: tab labels and badges (cores VmDetailLabelRules and VmDetailTabRules).</summary>
[TestFixture]
public sealed class VmDetailRulesTests
{
    private static readonly DateTimeOffset _Now = new(2026, 10, 26, 12, 0, 0, TimeSpan.Zero);

    private static GuestSummary Guest(GuestType type = GuestType.Qemu) =>
        new() { DatacenterId = "dc", DatacenterName = "DC", VmId = 213, Name = "compta2", Node = "pve1", Type = type };

    private static GuestPlan Plan(GuestPlanState state) => new(state, [], [], []);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("IsShown_WhenTab_ShouldFollowWhatIsRead", IsShown_WhenTab_ShouldFollowWhatIsRead),
            ("ReadCause_WhenNothingIsRead_ShouldSayWhy", ReadCause_WhenNothingIsRead_ShouldSayWhy),
            ("LiveState_WhenTheSampleContradictsTheSheet_ShouldReloadAfterTwoSamplesAndNotTooOften", LiveState_WhenTheSampleContradictsTheSheet_ShouldReloadAfterTwoSamplesAndNotTooOften),
            ("LockIcon_WhenLockOrTask_ShouldPickTheIcon", LockIcon_WhenLockOrTask_ShouldPickTheIcon),
            ("SoftwareBadge_WhenFindings_ShouldShowThemInTheRiskTone", SoftwareBadge_WhenFindings_ShouldShowThemInTheRiskTone),
            ("CliCommands_WhenContainer_ShouldUsePct", CliCommands_WhenContainer_ShouldUsePct),
            ("Badges_WhenCounts_ShouldPluralizeTheTitle", Badges_WhenCounts_ShouldPluralizeTheTitle),
            ("BackupTone_WhenSeverity_ShouldMapToTone", BackupTone_WhenSeverity_ShouldMapToTone),
            ("Current_WhenUnknownOrMissing_ShouldFallBackToSummary", Current_WhenUnknownOrMissing_ShouldFallBackToSummary),
            ("FirewallBadge_WhenDisabled_ShouldWarn", FirewallBadge_WhenDisabled_ShouldWarn),
            ("Titles_WhenTheGuestIsAContainer_ShouldNameTheContainer", Titles_WhenTheGuestIsAContainer_ShouldNameTheContainer),
            ("PowerTitle_WhenPowerTaskRunning_ShouldKeepOnlyForceStop", PowerTitle_WhenPowerTaskRunning_ShouldKeepOnlyForceStop),
            ("BackupsBadge_WhenUncovered_ShouldBeOrangeNonCouverte", BackupsBadge_WhenUncovered_ShouldBeOrangeNonCouverte),
            ("BackupsBadge_WhenTemplate_ShouldBeGreyWithTheReason", BackupsBadge_WhenTemplate_ShouldBeGreyWithTheReason),
            ("BackupsBadge_WhenNoPlanAndNoBackup_ShouldBeCriticalAucune", BackupsBadge_WhenNoPlanAndNoBackup_ShouldBeCriticalAucune),
            ("FirstIpv4_WhenIpv6First_ShouldSkipIt", FirstIpv4_WhenIpv6First_ShouldSkipIt),
            ("""Scope_WhenGuestType_ShouldNameTheTarget (GuestType.Qemu, "VM 213 « compta2 » sur pve1")""", () => Scope_WhenGuestType_ShouldNameTheTarget(GuestType.Qemu, "VM 213 « compta2 » sur pve1")),
            ("""Scope_WhenGuestType_ShouldNameTheTarget (GuestType.Lxc, "CT 213 « compta2 » sur pve1")""", () => Scope_WhenGuestType_ShouldNameTheTarget(GuestType.Lxc, "CT 213 « compta2 » sur pve1")),
            ("StateTitle_WhenLocked_ShouldAppendTheLock", StateTitle_WhenLocked_ShouldAppendTheLock),
            ("PowerTitle_WhenLocked_ShouldGiveTheLockTooltip", PowerTitle_WhenLocked_ShouldGiveTheLockTooltip),
            ("PowerTitle_WhenViewingAs_ShouldBeReadOnly", PowerTitle_WhenViewingAs_ShouldBeReadOnly),
            ("PendingPower_WhenDialogTab_ShouldBeListedAsDialogTab", PendingPower_WhenDialogTab_ShouldBeListedAsDialogTab),
            ("SoftwareBadge_WhenNothingAtRisk_ShouldHaveNoBadge", SoftwareBadge_WhenNothingAtRisk_ShouldHaveNoBadge),
            ("""BackupsBadge_WhenCovered_ShouldColorByAge (1, "ok")""", () => BackupsBadge_WhenCovered_ShouldColorByAge(1, "ok")),
            ("""BackupsBadge_WhenCovered_ShouldColorByAge (30, "warning")""", () => BackupsBadge_WhenCovered_ShouldColorByAge(30, "warning")),
            ("""BackupsBadge_WhenCovered_ShouldColorByAge (100, "critical")""", () => BackupsBadge_WhenCovered_ShouldColorByAge(100, "critical")));

        void LiveState_WhenTheSampleContradictsTheSheet_ShouldReloadAfterTwoSamplesAndNotTooOften()
        {
            var t0 = new DateTimeOffset(2026, 11, 2, 8, 0, 0, TimeSpan.Zero);
            LiveSampleDto Sample(DateTimeOffset at, params LiveGuestPoint[] guests) => new() { DatacenterId = "dc", At = at, Guests = guests };
            var running = new LiveGuestPoint(7, "pve1", new LiveMeasures());
            Assert.Multiple(() =>
            {
                Assert.That(GuestLiveStateRules.Contradicts(false, "pve1", Sample(t0, running), 7), Is.True, "arrêtée sur la fiche, en marche au direct");
                Assert.That(GuestLiveStateRules.Contradicts(true, "pve1", Sample(t0), 7), Is.True, "en marche sur la fiche, absente du direct");
                Assert.That(GuestLiveStateRules.Contradicts(true, "pve2", Sample(t0, running), 7), Is.True, "migrée sur un autre nœud");
                Assert.That(GuestLiveStateRules.Contradicts(true, "pve1", Sample(t0, running), 7), Is.False);
                Assert.That(GuestLiveStateRules.Contradicts(false, "pve1", Sample(t0), 7), Is.False);
                Assert.That(GuestLiveStateRules.Contradicts(true, "pve1", new LiveSampleDto { DatacenterId = "dc", At = t0, Reachable = false }, 7), Is.False, "datacenter injoignable");
                Assert.That(GuestLiveStateRules.Contradicts(true, "pve1", null, 7), Is.False);
                Assert.That(GuestLiveStateRules.ShouldReload(null, t0, null, t0), Is.False, "un seul relevé ne suffit pas");
                Assert.That(GuestLiveStateRules.ShouldReload(t0, t0, null, t0), Is.False, "le même relevé deux fois");
                Assert.That(GuestLiveStateRules.ShouldReload(t0, t0.AddSeconds(3), null, t0.AddSeconds(3)), Is.True);
                Assert.That(GuestLiveStateRules.ShouldReload(t0, t0.AddSeconds(3), t0.AddSeconds(-5), t0.AddSeconds(3)), Is.False, "relue il y a moins de 15 s");
                Assert.That(GuestLiveStateRules.ShouldReload(t0, t0.AddSeconds(30), t0.AddSeconds(-5), t0.AddSeconds(30)), Is.True);
            });
        }

        void ReadCause_WhenNothingIsRead_ShouldSayWhy() =>
            Assert.Multiple(() =>
            {
                Assert.That(VmDetailLabelRules.ReadCause(GuestType.Qemu, true, false, null), Does.Contain("Agent QEMU désactivé"));
                Assert.That(VmDetailLabelRules.ReadCause(GuestType.Qemu, true, true, "L'agent ne répond pas"), Is.EqualTo("L'agent ne répond pas"));
                Assert.That(VmDetailLabelRules.ReadCause(GuestType.Qemu, false, false, null), Is.Null, "VM arrêtée : le texte de l'onglet le dit déjà");
                Assert.That(VmDetailLabelRules.ReadCause(GuestType.Lxc, true, null, null), Is.Null);
            });

        void IsShown_WhenTab_ShouldFollowWhatIsRead()
        {
            (string key, bool services, bool software, bool firewall, string current, bool expected)[] table =
            [
                ("services", false, false, false, "summary", false),
                ("services", true, false, false, "summary", true),
                ("services", false, false, false, "services", true),
                ("software", false, false, false, "summary", false),
                ("software", false, true, false, "summary", true),
                ("firewall", true, true, false, "summary", false),
                ("firewall", false, false, true, "summary", true),
                ("tasks", false, false, false, "summary", true),
            ];
            var fautes = new List<string>();
            foreach (var (key, services, software, firewall, current, expected) in table)
                try { IsShown_WhenTab_ShouldFollowWhatIsReadCas(key, services, software, firewall, current, expected); }
                catch (Exception ecart) when (Scenarios.EstUneFaute(ecart)) { fautes.Add($"({key}, {services}, {software}, {firewall}, {current}, {expected}) : {ecart.Message}"); }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void LockIcon_WhenLockOrTask_ShouldPickTheIcon()
        {
            (string? lockName, string? taskType, string expected)[] table =
            [
                ("backup", null, "bi-archive"),
                (null, "vzdump", "bi-archive"),
                ("migrate", null, "bi-arrow-left-right"),
                (null, "hamigrate", "bi-arrow-left-right"),
                (null, "qmmove", "bi-device-hdd"),
                ("rollback", null, "bi-camera"),
                (null, null, "bi-hourglass-split"),
            ];
            var fautes = new List<string>();
            foreach (var (lockName, taskType, expected) in table)
                try { LockIcon_WhenLockOrTask_ShouldPickTheIconCas(lockName, taskType, expected); }
                catch (Exception ecart) when (Scenarios.EstUneFaute(ecart)) { fautes.Add($"({lockName}, {taskType}, {expected}) : {ecart.Message}"); }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void SoftwareBadge_WhenFindings_ShouldShowThemInTheRiskTone()
        {
            var high = VmDetailTabRules.SoftwareBadge(new GuestSoftwareDto { AtRisk = 2, Risk = SoftwareRisk.High }, 3, "élevé")!;
            Assert.That(high.Text, Is.EqualTo("3"));
            Assert.That(high.Tone, Is.EqualTo("critical"));
            Assert.That(high.Title, Does.Contain("élevé"));
            var low = VmDetailTabRules.SoftwareBadge(new GuestSoftwareDto { AtRisk = 2, Risk = SoftwareRisk.Low }, 0, "faible")!;
            Assert.That(low.Text, Is.EqualTo("2"));
            Assert.That(low.Tone, Is.EqualTo("warning"));
        }

        void CliCommands_WhenContainer_ShouldUsePct()
        {
            var commands = VmDetailLabelRules.CliCommands(GuestType.Lxc, "pve2", 105);
            Assert.That(commands[0].Item1, Is.EqualTo("pct config 105"));
            Assert.That(commands[3].Item1, Is.EqualTo("pvesh get /nodes/pve2/lxc/105/rrddata --timeframe hour"));
            Assert.That(VmDetailLabelRules.CliCommands(null, null, 7)[0].Item1, Is.EqualTo("qm config 7"));
            Assert.That(VmDetailLabelRules.CliCommands(null, null, 7)[3].Item1, Does.Contain("<nœud>/qemu/7"));
        }

        void Badges_WhenCounts_ShouldPluralizeTheTitle()
        {
            Assert.That(VmDetailTabRules.ServicesBadge(1).Title, Is.EqualTo("1 service"));
            Assert.That(VmDetailTabRules.ServicesBadge(3).Title, Is.EqualTo("3 services"));
            Assert.That(VmDetailTabRules.SnapshotsBadge(1).Title, Is.EqualTo("1 snapshot"));
            Assert.That(VmDetailTabRules.SnapshotsBadge(2), Is.EqualTo(new VmTabBadge("2", null, "2 snapshots")));
        }

        void BackupTone_WhenSeverity_ShouldMapToTone()
        {
            Assert.That(VmDetailLabelRules.BackupTone(HealthSeverity.Critical), Is.EqualTo("critical"));
            Assert.That(VmDetailLabelRules.BackupTone(HealthSeverity.Warning), Is.EqualTo("warning"));
            Assert.That(VmDetailLabelRules.BackupTone(null), Is.EqualTo("ok"));
        }

        void Current_WhenUnknownOrMissing_ShouldFallBackToSummary()
        {
            Assert.That(VmDetailTabRules.Current(null), Is.EqualTo("summary"));
            Assert.That(VmDetailTabRules.Current("migration"), Is.EqualTo("summary"));
            Assert.That(VmDetailTabRules.Current("backups"), Is.EqualTo("backups"));
        }

        void FirewallBadge_WhenDisabled_ShouldWarn()
        {
            Assert.That(VmDetailTabRules.FirewallBadge(false, null).Tone, Is.EqualTo("warning"));
            Assert.That(VmDetailTabRules.FirewallBadge(true, null).Tone, Is.EqualTo("ok"));
            Assert.That(VmDetailTabRules.FirewallBadge(true, 4).Text, Does.StartWith("4"));
        }

        // Two tooltips of a CT still said "VM".
        void Titles_WhenTheGuestIsAContainer_ShouldNameTheContainer()
        {
            Assert.That(VmDetailTabRules.FirewallBadge(true, null, container: true).Title, Does.Contain("conteneur").And.Not.Contain("VM"));
            Assert.That(VmDetailTabRules.FirewallBadge(false, null, container: true).Title, Does.Contain("conteneur").And.Not.Contain("VM"));
            Assert.That(VmDetailTabRules.BackupsBadge(null, null, _Now, 24, 48, container: true).Title, Does.Contain("conteneur").And.Not.Contain("VM"));
            Assert.That(VmDetailTabRules.FirewallBadge(true, null).Title, Does.Contain("VM"), "une VM reste « VM »");
        }

        void PowerTitle_WhenPowerTaskRunning_ShouldKeepOnlyForceStop()
        {
            Assert.That(VmDetailLabelRules.PowerTitle(PowerAction.Start, false, "qmstart", false, null), Is.Not.Null);
            Assert.That(VmDetailLabelRules.PowerTitle(PowerAction.Stop, false, "qmstart", true, null), Is.Not.EqualTo(
                VmDetailLabelRules.PowerTitle(PowerAction.Start, false, "qmstart", false, null)));
        }

        void BackupsBadge_WhenUncovered_ShouldBeOrangeNonCouverte()
        {
            var badge = VmDetailTabRules.BackupsBadge(Plan(GuestPlanState.Uncovered), null, _Now, 24, 48);
            Assert.That(badge.Tone, Is.EqualTo("warning"));
            Assert.That(badge.Text, Is.EqualTo("non couverte"));
        }

        void BackupsBadge_WhenTemplate_ShouldBeGreyWithTheReason()
        {
            var badge = VmDetailTabRules.BackupsBadge(Plan(GuestPlanState.Template), null, _Now, 24, 48);
            Assert.That(badge.Tone, Is.Null);
            Assert.That(badge.Title, Is.EqualTo(VmDetailLabelRules.NotExpectedTitle(GuestPlanState.Template)));
        }

        void BackupsBadge_WhenNoPlanAndNoBackup_ShouldBeCriticalAucune()
        {
            var badge = VmDetailTabRules.BackupsBadge(null, null, _Now, 24, 48);
            Assert.That(badge.Text, Is.EqualTo("aucune"));
            Assert.That(badge.Tone, Is.EqualTo("critical"));
        }

        void FirstIpv4_WhenIpv6First_ShouldSkipIt()
        {
            Assert.That(VmDetailLabelRules.FirstIpv4([new GuestIpAddress("fe80::1", null), new GuestIpAddress("10.0.0.5", "eth0")]), Is.EqualTo("10.0.0.5"));
            Assert.That(VmDetailLabelRules.FirstIpv4([]), Is.EqualTo(""));
        }

        void Scope_WhenGuestType_ShouldNameTheTarget(GuestType type, string expected) =>
            Assert.That(VmDetailLabelRules.Scope(Guest(type)), Is.EqualTo(expected));

        void StateTitle_WhenLocked_ShouldAppendTheLock() =>
            Assert.That(VmDetailLabelRules.StateTitle(Guest(), "stopped", "sauvegarde"), Does.EndWith(" · sauvegarde"));

        void PowerTitle_WhenLocked_ShouldGiveTheLockTooltip() =>
            Assert.That(VmDetailLabelRules.PowerTitle(PowerAction.Start, true, null, false, null), Is.EqualTo(GuestLockRules.Tooltip));

        void PowerTitle_WhenViewingAs_ShouldBeReadOnly() =>
            Assert.That(VmDetailLabelRules.PowerTitle(PowerAction.Start, false, null, true, null), Is.EqualTo("Lecture seule (voir comme)"));

        void PendingPower_WhenDialogTab_ShouldBeListedAsDialogTab() =>
            Assert.That(VmDetailTabRules.PendingPower.Keys, Is.SubsetOf(VmDetailTabRules.DialogTabs));

        void SoftwareBadge_WhenNothingAtRisk_ShouldHaveNoBadge() =>
            Assert.That(VmDetailTabRules.SoftwareBadge(new GuestSoftwareDto(), 0, "élevé"), Is.Null);

        void BackupsBadge_WhenCovered_ShouldColorByAge(int hoursAgo, string tone) =>
            Assert.That(VmDetailTabRules.BackupsBadge(Plan(GuestPlanState.Covered), _Now.AddHours(-hoursAgo), _Now, 24, 48).Tone, Is.EqualTo(tone));
    }

    private static void LockIcon_WhenLockOrTask_ShouldPickTheIconCas(string? lockName, string? taskType, string expected) =>
        Assert.That(VmDetailLabelRules.LockIcon(lockName, taskType), Is.EqualTo(expected));

    private static void IsShown_WhenTab_ShouldFollowWhatIsReadCas(string key, bool services, bool software, bool firewall, string current, bool expected) =>
        Assert.That(VmDetailTabRules.IsShown(key, current, services, software, firewall), Is.EqualTo(expected));
}
