using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>"Explain" solutions: line format, parsing, round trip, "It doesn't work", text to copy.</summary>
[TestFixture]
public sealed class AiFixRulesTests
{
    private static readonly IReadOnlyList<AiScreen> _AllScreens = AiFixRules.Screens(true);

    private static AiFixParse Parse(string answer, IReadOnlyList<AiSolutionAction>? actions = null) =>
        AiFixRules.Parse(answer, actions ?? AiSolutionRules.GuestActions, _AllScreens);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Parse_WhenALegacyActionLineIsFormatted_ShouldReadAndRemoveIt", Parse_WhenALegacyActionLineIsFormatted_ShouldReadAndRemoveIt),
            ("Parse_WhenTheAnswerHasAGestureACommandAndALink_ShouldKeepTheFirstTwoInOrder", Parse_WhenTheAnswerHasAGestureACommandAndALink_ShouldKeepTheFirstTwoInOrder),
            ("Handoff_ShouldHoldTheRoleTheContextWhatWasTriedTheFullLogAndTheFormat", Handoff_ShouldHoldTheRoleTheContextWhatWasTriedTheFullLogAndTheFormat),
            ("RetryPrompt_ShouldRecallWhatWasTriedTheGestureAndTheAttempt", RetryPrompt_ShouldRecallWhatWasTriedTheGestureAndTheAttempt),
            ("DemoAnswer_WhenAFailedStartOffersActions_ShouldProposeToStartAgainAndACommand", DemoAnswer_WhenAFailedStartOffersActions_ShouldProposeToStartAgainAndACommand),
            ("DemoAnswer_WhenItDoesNotWork_ShouldNeverProposeTheSameSolutionAgain", DemoAnswer_WhenItDoesNotWork_ShouldNeverProposeTheSameSolutionAgain),
            ("Guide_ShouldListOnlyTheOfferedGesturesAndScreens", Guide_ShouldListOnlyTheOfferedGesturesAndScreens),
            ("ParsePasted_WhenTheHandoffItselfIsPasted_ShouldNotReadTheGuideAsSolutions", ParsePasted_WhenTheHandoffItselfIsPasted_ShouldNotReadTheGuideAsSolutions),
            ("FormatThenParse_ShouldGiveBackTheSameSolutions", FormatThenParse_ShouldGiveBackTheSameSolutions),
            ("""Parse_WhenNoKnownActionIsProposed_ShouldGiveNoSolution ("Attendre.\nACTION: aucune")""", () => Parse_WhenNoKnownActionIsProposed_ShouldGiveNoSolution("Attendre.\nACTION: aucune")),
            ("""Parse_WhenNoKnownActionIsProposed_ShouldGiveNoSolution ("Attendre.\nACTION: supprimer")""", () => Parse_WhenNoKnownActionIsProposed_ShouldGiveNoSolution("Attendre.\nACTION: supprimer")),
            ("""Parse_WhenNoKnownActionIsProposed_ShouldGiveNoSolution ("Attendre.")""", () => Parse_WhenNoKnownActionIsProposed_ShouldGiveNoSolution("Attendre.")),
            ("Parse_WhenTheActionWasNotOffered_ShouldRejectIt", Parse_WhenTheActionWasNotOffered_ShouldRejectIt),
            ("ParsePasted_WhenAGestureIsNotAllowed_ShouldRefuseWithTheReason", ParsePasted_WhenAGestureIsNotAllowed_ShouldRefuseWithTheReason),
            ("ParsePasted_WhenACommandSpansSeveralLines_ShouldOnlyReadTheFirst", ParsePasted_WhenACommandSpansSeveralLines_ShouldOnlyReadTheFirst),
            ("Fill_WhenTheSlotIsUnknownInEnglish_ShouldUseTheEnglishPlaceholder", Fill_WhenTheSlotIsUnknownInEnglish_ShouldUseTheEnglishPlaceholder),
            ("DemoAnswer_WhenAClientVmIsStopped_ShouldProposeToStartIt", DemoAnswer_WhenAClientVmIsStopped_ShouldProposeToStartIt),
            ("Parse_WhenTheSameSolutionComesTwice_ShouldKeepItOnce", Parse_WhenTheSameSolutionComesTwice_ShouldKeepItOnce),
            ("Parse_WhenTheVmScreenIsNotOffered_ShouldRejectIt", Parse_WhenTheVmScreenIsNotOffered_ShouldRejectIt),
            ("""ParsePasted_WhenNothingCanBeRead_ShouldSayWhy ("", "Ai_Paste_Empty")""", () => ParsePasted_WhenNothingCanBeRead_ShouldSayWhy("", "Ai_Paste_Empty")),
            ("""ParsePasted_WhenNothingCanBeRead_ShouldSayWhy ("Une réponse sans format.", "Ai_Paste_NoSolution")""", () => ParsePasted_WhenNothingCanBeRead_ShouldSayWhy("Une réponse sans format.", "Ai_Paste_NoSolution")),
            ("ParsePasted_WhenTheCommandIsTooLong_ShouldRefuse", ParsePasted_WhenTheCommandIsTooLong_ShouldRefuse),
            ("DemoAnswer_WhenNoActionIsOffered_ShouldProposeNoGesture", DemoAnswer_WhenNoActionIsOffered_ShouldProposeNoGesture),
            ("""Fill_ShouldReplaceTheSlotsKnownAndNeverLeaveARawSlot ("qm config {vmid}", 104, "pve1", "qm config 104")""", () => Fill_ShouldReplaceTheSlotsKnownAndNeverLeaveARawSlot("qm config {vmid}", 104, "pve1", "qm config 104")),
            ("""Fill_ShouldReplaceTheSlotsKnownAndNeverLeaveARawSlot ("pvesh get /nodes/{noeud}/status", 104, "pve1", "pvesh get /nodes/pve1/status")""", () => Fill_ShouldReplaceTheSlotsKnownAndNeverLeaveARawSlot("pvesh get /nodes/{noeud}/status", 104, "pve1", "pvesh get /nodes/pve1/status")),
            ("""Fill_ShouldReplaceTheSlotsKnownAndNeverLeaveARawSlot ("pvesh get /nodes/{noeud}/status", null, null, "pvesh get /nodes/<nœud de la VM>/status")""", () => Fill_ShouldReplaceTheSlotsKnownAndNeverLeaveARawSlot("pvesh get /nodes/{noeud}/status", null, null, "pvesh get /nodes/<nœud de la VM>/status")),
            ("""Fill_ShouldReplaceTheSlotsKnownAndNeverLeaveARawSlot ("qm config {vmid}", null, "pve1", "qm config <n° de la VM>")""", () => Fill_ShouldReplaceTheSlotsKnownAndNeverLeaveARawSlot("qm config {vmid}", null, "pve1", "qm config <n° de la VM>")),
            ("""ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead ("free -h && swapon --show", false)""", () => ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead("free -h && swapon --show", false)),
            ("""ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead ("swapon --show=NAME,SIZE,USED --bytes", false)""", () => ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead("swapon --show=NAME,SIZE,USED --bytes", false)),
            ("""ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead ("swapon -s", false)""", () => ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead("swapon -s", false)),
            ("""ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead ("swapon /dev/sdb2", true)""", () => ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead("swapon /dev/sdb2", true)),
            ("""ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead ("swapon -a", true)""", () => ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead("swapon -a", true)),
            ("""ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead ("swapon --show /dev/sdb2", true)""", () => ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead("swapon --show /dev/sdb2", true)),
            ("""ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead ("free -h && swapoff -a", true)""", () => ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead("free -h && swapoff -a", true)),
            ("""ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead ("top -bn1 | head -20", false)""", () => ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead("top -bn1 | head -20", false)),
            ("""ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead ("cat /proc/meminfo; uptime", false)""", () => ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead("cat /proc/meminfo; uptime", false)),
            ("""ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead ("qm config 104", false)""", () => ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead("qm config 104", false)),
            ("""ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead ("qm agent 104 ping", false)""", () => ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead("qm agent 104 ping", false)),
            ("""ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead ("ceph -s", false)""", () => ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead("ceph -s", false)),
            ("""ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead ("corosync-cfgtool -s", false)""", () => ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead("corosync-cfgtool -s", false)),
            ("""ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead ("corosync-cfgtool -R", true)""", () => ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead("corosync-cfgtool -R", true)),
            ("""ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead ("corosync-cfgtool -s -k 2", true)""", () => ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead("corosync-cfgtool -s -k 2", true)),
            ("""ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead ("corosync-cfgtool -s -R", true)""", () => ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead("corosync-cfgtool -s -R", true)),
            ("""ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead ("proxmox-backup-client snapshot forget vm/104/2026-10-01T00:00:00Z", true)""", () => ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead("proxmox-backup-client snapshot forget vm/104/2026-10-01T00:00:00Z", true)),
            ("""ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead ("proxmox-backup-client snapshot list", false)""", () => ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead("proxmox-backup-client snapshot list", false)),
            ("""ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead ("proxmox-backup-manager datastore remove store1", true)""", () => ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead("proxmox-backup-manager datastore remove store1", true)),
            ("""ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead ("ceph osd out 3", true)""", () => ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead("ceph osd out 3", true)),
            ("""ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead ("ceph osd tree", false)""", () => ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead("ceph osd tree", false)),
            ("""ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead ("ceph health mute OSD_DOWN", true)""", () => ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead("ceph health mute OSD_DOWN", true)),
            ("""ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead ("pvenode cert delete", true)""", () => ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead("pvenode cert delete", true)),
            ("""ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead ("ip link set vmbr0 down", true)""", () => ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead("ip link set vmbr0 down", true)),
            ("""ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead ("ip addr add 10.0.0.9/24 dev vmbr0", true)""", () => ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead("ip addr add 10.0.0.9/24 dev vmbr0", true)),
            ("""ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead ("date -s 12:00", true)""", () => ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead("date -s 12:00", true)),
            ("""ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead ("hostname pve9", true)""", () => ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead("hostname pve9", true)),
            ("""ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead ("timedatectl set-timezone UTC", true)""", () => ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead("timedatectl set-timezone UTC", true)),
            ("""ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead ("journalctl --vacuum-size=100M", true)""", () => ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead("journalctl --vacuum-size=100M", true)),
            ("""ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead ("find /var/log -name *.gz -delete", true)""", () => ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead("find /var/log -name *.gz -delete", true)),
            ("""ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead ("find / -name core -exec rm", true)""", () => ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead("find / -name core -exec rm", true)),
            ("""ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead ("mount /dev/sdb1 /mnt", true)""", () => ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead("mount /dev/sdb1 /mnt", true)),
            ("""ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead ("dmesg -C", true)""", () => ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead("dmesg -C", true)),
            ("""ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead ("smartctl -t long /dev/sda", true)""", () => ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead("smartctl -t long /dev/sda", true)),
            ("""ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead ("curl -X POST https://pve1:8006", true)""", () => ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead("curl -X POST https://pve1:8006", true)),
            ("""ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead ("curl -d a=1 https://pve1:8006", true)""", () => ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead("curl -d a=1 https://pve1:8006", true)),
            ("""ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead ("sort -o /etc/hosts list", true)""", () => ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead("sort -o /etc/hosts list", true)),
            ("""ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead ("lvs", false)""", () => ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead("lvs", false)),
            ("""ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead ("vgs -o +lv_count --units g", false)""", () => ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead("vgs -o +lv_count --units g", false)),
            ("""ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead ("ip -br a", false)""", () => ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead("ip -br a", false)),
            ("""ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead ("ip addr show vmbr0", false)""", () => ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead("ip addr show vmbr0", false)),
            ("""ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead (find /var/log -name '*.gz' -mtime -2, false)""", () => ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead("find /var/log -name '*.gz' -mtime -2", false)),
            ("""ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead (find /var/log -name *.gz -mtime -2, true)""", () => ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead("find /var/log -name *.gz -mtime -2", true)),
            ("""ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead (find / -name x *, true)""", () => ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead("find / -name x *", true)),
            ("""ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead (find / [-]delete, true)""", () => ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead("find / [-]delete", true)),
            ("""ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead (sort ?ofoo /etc/hosts, true)""", () => ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead("sort ?ofoo /etc/hosts", true)),
            ("""ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead (grep -r "a*b" /var/log, false)""", () => ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead("grep -r \"a*b\" /var/log", false)),
            ("""ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead (sort *, true)""", () => ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead("sort *", true)),
            ("""ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead (ls ?x, true)""", () => ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead("ls ?x", true)),
            ("""ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead (grep 'a*b' fichier, false)""", () => ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead("grep 'a*b' fichier", false)),
            ("""ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead ("smartctl -a /dev/sda", false)""", () => ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead("smartctl -a /dev/sda", false)),
            ("""ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead ("curl -sk https://pve1:8006", false)""", () => ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead("curl -sk https://pve1:8006", false)),
            ("""ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead ("ls -la /etc/pve", false)""", () => ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead("ls -la /etc/pve", false)),
            ("""ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead ("timedatectl", false)""", () => ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead("timedatectl", false)),
            ("""ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead ("journalctl -u pve-cluster -n 50 | grep error", false)""", () => ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead("journalctl -u pve-cluster -n 50 | grep error", false)),
            ("""ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead ("sudo pvesm status", false)""", () => ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead("sudo pvesm status", false)),
            ("""ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead ("qm unlock 104", true)""", () => ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead("qm unlock 104", true)),
            ("""ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead ("qm agent 104 exec rm", true)""", () => ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead("qm agent 104 exec rm", true)),
            ("""ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead ("systemctl restart pve-cluster", true)""", () => ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead("systemctl restart pve-cluster", true)),
            ("""ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead ("cat /etc/pve/storage.cfg > /tmp/x", true)""", () => ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead("cat /etc/pve/storage.cfg > /tmp/x", true)),
            ("""ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead ("ls; rm -rf /tmp/x", true)""", () => ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead("ls; rm -rf /tmp/x", true)),
            ("""ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead ("echo $(reboot)", true)""", () => ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead("echo $(reboot)", true)),
            ("""ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead (find / '-delete', true)""", () => ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead("find / '-delete'", true)),
            ("""ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead (find / "-delete", true)""", () => ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead("find / \"-delete\"", true)),
            ("""ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead (sort '-ofichier' /etc/hosts, true)""", () => ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead("sort '-ofichier' /etc/hosts", true)),
            ("""ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead (find / \-delete, true)""", () => ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead(@"find / \-delete", true)),
            ("""ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead (find / -de''lete, true)""", () => ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead("find / -de''lete", true)),
            ("""ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead (find / ${X:--delete}, true)""", () => ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead("find / ${X:--delete}", true)),
            ("""ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead (find / {-delete,}, true)""", () => ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead("find / {-delete,}", true)),
            ("""ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead (find / ''{-delete,-print}, true)""", () => ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead("find / ''{-delete,-print}", true)),
            ("""ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead (find . ""{-delete,-print}, true)""", () => ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead("find . \"\"{-delete,-print}", true)),
            ("""ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead (find . '{-delete,-print}', false)""", () => ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead("find . '{-delete,-print}'", false)),
            ("""ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead (find / '{'-delete,}, true)""", () => ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead("find / '{'-delete,}", true)),
            ("""ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead (find / {-de''lete,}, true)""", () => ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead("find / {-de''lete,}", true)),
            ("""ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead (find / ""{-delete,}, true)""", () => ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead("find / \"\"{-delete,}", true)),
            ("""ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead (grep 'connection refused' /var/log/syslog, false)""", () => ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead("grep \"connection refused\" /var/log/syslog", false)),
            ("""ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead (awk '{print $1}' /etc/hosts, false)""", () => ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead("awk '{print $1}' /etc/hosts", false)),
            ("""ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead (find / $X, true)""", () => ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead("find / $X", true)),
            ("""ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead (ls $OPT, true)""", () => ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead("ls $OPT", true)),
            ("""ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead (grep "it's" $X, true)""", () => ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead("grep \"it's\" $X", true)),
            ("""ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead (journalctl "$ARGS", true)""", () => ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead("journalctl \"$ARGS\"", true)),
            ("""ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead (df $((1)), true)""", () => ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead("df $((1))", true)),
            ("""ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead (ls & reboot, true)""", () => ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead("ls & reboot", true)),
            ("""ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead (ls&reboot, true)""", () => ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead("ls&reboot", true)),
            ("""ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead (ls /tmp (retour à la ligne) reboot, true)""", () => ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead("ls /tmp\nreboot", true)),
            ("""ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead (cat <(reboot), true)""", () => ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead("cat <(reboot)", true)),
            ("""ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead (df -h && ls /var/log, false)""", () => ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead("df -h && ls /var/log", false)),
            ("Guide_WhenNoGestureIsOffered_ShouldNotAskForAnAction", Guide_WhenNoGestureIsOffered_ShouldNotAskForAnAction));

        void Parse_WhenALegacyActionLineIsFormatted_ShouldReadAndRemoveIt()
        {
            string[] answers =
            [
                "La VM n'a pas démarré. Relancez-la. ACTION: demarrer",
                "La VM n'a pas démarré. Relancez-la.\n1. ACTION: demarrer",
                "La VM n'a pas démarré. Relancez-la. **ACTION:** demarrer.",
                "La VM n'a pas démarré. Relancez-la.\nACTION: demarrer",
                "La VM n'a pas démarré. Relancez-la.\n**ACTION:** demarrer",
                "La VM n'a pas démarré. Relancez-la.\n**ACTION: demarrer**",
                "La VM n'a pas démarré. Relancez-la.\n`ACTION: demarrer`",
                "La VM n'a pas démarré. Relancez-la.\n- *ACTION* : demarrer.",
            ];
            var fautes = new List<string>();
            foreach (var answer in answers)
            {
                var parsed = Parse(answer);
                var solution = parsed.Solutions.SingleOrDefault();
                if (parsed.Text != "La VM n'a pas démarré. Relancez-la.")
                    fautes.Add($"({answer}) : texte restant « {parsed.Text} »");
                if (solution?.Action != AiSolutionAction.Start)
                    fautes.Add($"({answer}) : action lue {solution?.Action}");
                if (solution is not null && solution.Title is not { Length: 0 })
                    fautes.Add($"({answer}) : titre non vide, le front met le nom du geste");
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void Parse_WhenTheAnswerHasAGestureACommandAndALink_ShouldKeepTheFirstTwoInOrder()
        {
            var parsed = Parse("""
                               L'arrêt n'a pas abouti. Forcez-le.
                               ACTION: Forcer l'arrêt de la VM :: forcer-arret
                               COMMANDE: Tester l'agent invité :: `qm agent {vmid} ping`
                               LIEN: Ouvrir la Santé :: sante
                               """);

            Assert.Multiple(() =>
            {
                Assert.That(parsed.Text, Is.EqualTo("L'arrêt n'a pas abouti. Forcez-le."));
                Assert.That(parsed.Solutions, Has.Count.EqualTo(AiFixRules.MaxSolutions));
                Assert.That(parsed.Solutions[0], Is.EqualTo(new AiSolutionDto { Kind = AiSolutionKind.Action, Action = AiSolutionAction.Stop, Title = "Forcer l'arrêt de la VM" }));
                Assert.That(parsed.Solutions[1].Command, Is.EqualTo("qm agent {vmid} ping"), "accents graves retirés");
                Assert.That(parsed.Solutions[1].Title, Is.EqualTo("Tester l'agent invité"));
            });
        }

        void Handoff_ShouldHoldTheRoleTheContextWhatWasTriedTheFullLogAndTheFormat()
        {
            AiSolutionDto[] tried = [new() { Kind = AiSolutionKind.Command, Title = "Lire", Command = "pvesm status" }];

            var text = AiFixRules.Handoff(Input(tried, "ligne 1\nTASK ERROR: <secret>"));

            Assert.Multiple(() =>
            {
                Assert.That(text, Does.Contain("Éteindre <nom>"));
                Assert.That(text, Does.Contain("Vérification : qmshutdown"));
                Assert.That(text, Does.Contain("- COMMANDE: Lire :: pvesm status"));
                Assert.That(text, Does.Contain("<journal>\nligne 1\nTASK ERROR: <secret>\n</journal>"));
                Assert.That(text, Does.Contain("forcer-arret"), "gestes permis");
                Assert.That(text, Does.Contain("fiche-vm"), "écrans permis");
            });
        }

        void RetryPrompt_ShouldRecallWhatWasTriedTheGestureAndTheAttempt()
        {
            AiSolutionDto[] tried = [new() { Kind = AiSolutionKind.Action, Title = "Forcer", Action = AiSolutionAction.Stop }];

            var prompt = AiFixRules.RetryPrompt("Vérification : qmshutdown", tried, AiSolutionAction.Stop, "échec : VM verrouillée", 2, 3, "GUIDE");

            Assert.Multiple(() =>
            {
                Assert.That(prompt, Does.StartWith("Vérification : qmshutdown"));
                Assert.That(prompt, Does.Contain("- ACTION: Forcer :: forcer-arret"));
                Assert.That(prompt, Does.Contain("forcer-arret").And.Contain("échec : VM verrouillée"));
                Assert.That(prompt, Does.Contain("2").And.Contain("3"));
                Assert.That(prompt, Does.EndWith("GUIDE"));
            });
        }

        void DemoAnswer_WhenAFailedStartOffersActions_ShouldProposeToStartAgainAndACommand()
        {
            var prompt = AiExplainRules.UserPrompt("qmstart", "Tâche", "TASK ERROR") + "\n" + AiFixRules.Guide(AiSolutionRules.GuestActions, _AllScreens);

            var parsed = Parse(DemoAiAnswers.For(prompt));

            Assert.Multiple(() =>
            {
                Assert.That(parsed.Solutions[0].Action, Is.EqualTo(AiSolutionAction.Start));
                Assert.That(parsed.Solutions[1].Kind, Is.EqualTo(AiSolutionKind.Command));
                Assert.That(parsed.Rejected, Is.Empty);
            });
        }

        void DemoAnswer_WhenItDoesNotWork_ShouldNeverProposeTheSameSolutionAgain()
        {
            var first = Parse(DemoAiAnswers.For(AiFixRules.RetryPrompt("Vérification : qmstart\nType d'objet : Tâche", [], null, null, 1, 3, "G"))).Solutions;
            var second = Parse(DemoAiAnswers.For(AiFixRules.RetryPrompt("Vérification : qmstart\nType d'objet : Tâche", first, null, null, 2, 3, "G"))).Solutions;

            Assert.Multiple(() =>
            {
                Assert.That(first, Is.Not.Empty);
                Assert.That(second, Is.Not.Empty);
                Assert.That(second.Any(s => first.Any(f => AiFixRules.Same(s, f))), Is.False);
            });
        }

        void Guide_ShouldListOnlyTheOfferedGesturesAndScreens()
        {
            var guide = AiFixRules.Guide([AiSolutionAction.Start, AiSolutionAction.Start], AiFixRules.Screens(false));

            Assert.Multiple(() =>
            {
                Assert.That(guide, Does.Contain("demarrer").And.Not.Contain("debloquer"));
                Assert.That(guide, Does.Contain("sante, taches").And.Not.Contain("fiche-vm"));
                Assert.That(guide, Does.Contain(AiFixRules.VmIdSlot).And.Contain(AiFixRules.NodeSlot));
            });
        }

        void ParsePasted_WhenTheHandoffItselfIsPasted_ShouldNotReadTheGuideAsSolutions()
        {
            var handoff = AiFixRules.Handoff(Input([], null));

            var (solutions, error) = AiFixRules.ParsePasted(handoff, AiSolutionRules.GuestActions, _AllScreens);

            Assert.Multiple(() =>
            {
                Assert.That(solutions, Is.Empty);
                Assert.That(error, Is.Not.Null, "les exemples du format (« <geste> ») ne sont pas des solutions");
            });
        }

        void FormatThenParse_ShouldGiveBackTheSameSolutions()
        {
            IReadOnlyList<AiSolutionDto> solutions =
            [
                new() { Kind = AiSolutionKind.Command, Title = "Relire les remotes", Command = "proxmox-backup-manager remote list | grep offsite" },
                new() { Kind = AiSolutionKind.Action, Title = "Débloquer", Action = AiSolutionAction.Unlock }
            ];

            var parsed = Parse("Explication.\n" + AiFixRules.Format(solutions));

            Assert.That(parsed.Solutions, Is.EqualTo(solutions));
        }

        void Parse_WhenNoKnownActionIsProposed_ShouldGiveNoSolution(string answer)
        {
            var parsed = Parse(answer);

            Assert.Multiple(() =>
            {
                Assert.That(parsed.Text, Is.EqualTo("Attendre."));
                Assert.That(parsed.Solutions, Is.Empty);
            });
        }

        void Parse_WhenTheActionWasNotOffered_ShouldRejectIt()
        {
            var parsed = Parse("Débloquez.\naction : debloquer", [AiSolutionAction.Start]);

            Assert.Multiple(() =>
            {
                Assert.That(parsed.Solutions, Is.Empty, "seuls les gestes offerts comptent");
                Assert.That(parsed.Rejected.Single(), Does.Contain("debloquer"));
            });
        }

        void ParsePasted_WhenAGestureIsNotAllowed_ShouldRefuseWithTheReason()
        {
            var (solutions, error) = AiFixRules.ParsePasted("Cause.\nACTION: Supprimer :: supprimer", AiSolutionRules.GuestActions, _AllScreens);

            Assert.Multiple(() =>
            {
                Assert.That(solutions, Is.Empty);
                Assert.That(error, Does.Contain("supprimer").And.Contain("2"));
            });
        }

        void ParsePasted_WhenACommandSpansSeveralLines_ShouldOnlyReadTheFirst()
        {
            var (solutions, error) = AiFixRules.ParsePasted("COMMANDE: Lire :: pvesm status\nrm -rf /", [], _AllScreens);

            Assert.Multiple(() =>
            {
                Assert.That(error, Is.Null);
                Assert.That(solutions.Single().Command, Is.EqualTo("pvesm status"), "la ligne suivante reste du texte, jamais une commande");
            });
        }

        void Fill_WhenTheSlotIsUnknownInEnglish_ShouldUseTheEnglishPlaceholder() =>
            Assert.Multiple(() =>
            {
                Assert.That(LanguageScope.Render("en", () => AiFixRules.Fill("pvesh get /nodes/{noeud}/status", null, null)), Is.EqualTo("pvesh get /nodes/<VM node>/status"));
                Assert.That(LanguageScope.Render("en", () => AiFixRules.Fill("qm config {vmid}", null, null, vmTargeted: false)), Is.EqualTo("qm config <VM ID>"));
                Assert.That(AiFixRules.Fill("pvesh get /nodes/{noeud}/status", null, null, vmTargeted: false), Is.EqualTo("pvesh get /nodes/<nœud>/status"));
            });

        void DemoAnswer_WhenAClientVmIsStopped_ShouldProposeToStartIt()
        {
            var request = AiSolutionRules.ForClientVm("delta-web-01 arrêtée", "delta-web-01", "delta");
            var prompt = AiExplainRules.UserPrompt(request.Check, request.Kind, request.Text) + "\n" + AiFixRules.Guide(request.Actions, _AllScreens);

            Assert.That(Parse(DemoAiAnswers.For(prompt), request.Actions).Solutions[0].Action, Is.EqualTo(AiSolutionAction.Start));
        }

        void Parse_WhenTheSameSolutionComesTwice_ShouldKeepItOnce()
        {
            var parsed = Parse("Texte.\nCOMMANDE: A :: pvesm status\nCOMMANDE: B :: pvesm  status\nLIEN: Santé :: sante");

            Assert.That(parsed.Solutions.Select(s => s.Kind), Is.EqualTo(new[] { AiSolutionKind.Command, AiSolutionKind.Link }));
        }

        void Parse_WhenTheVmScreenIsNotOffered_ShouldRejectIt()
        {
            var parsed = AiFixRules.Parse("Texte.\nLIEN: Fiche :: fiche-vm", [], AiFixRules.Screens(false));

            Assert.That(parsed.Rejected, Has.Count.EqualTo(1));
        }

        void ParsePasted_WhenNothingCanBeRead_ShouldSayWhy(string pasted, string message)
        {
            var (_, error) = AiFixRules.ParsePasted(pasted, AiSolutionRules.GuestActions, _AllScreens);

            Assert.That(error, Is.EqualTo(Messages.ResourceManager.GetString(message, Messages.Culture)));
        }

        void ParsePasted_WhenTheCommandIsTooLong_ShouldRefuse()
        {
            var (_, error) = AiFixRules.ParsePasted("COMMANDE: Lire :: " + new string('a', AiFixRules.MaxCommand + 1), [], _AllScreens);

            Assert.That(error, Does.StartWith("Ligne 1 : commande vide, sur plusieurs lignes ou de plus de 3"));
        }

        void DemoAnswer_WhenNoActionIsOffered_ShouldProposeNoGesture() =>
            Assert.That(DemoAiAnswers.For(AiExplainRules.UserPrompt("qmstart", "Tâche", "TASK ERROR") + "\n" + AiFixRules.Guide([], _AllScreens)),
                Does.Not.Contain("ACTION"));

        void Fill_ShouldReplaceTheSlotsKnownAndNeverLeaveARawSlot(string command, int? vmId, string? node, string expected) =>
            Assert.That(AiFixRules.Fill(command, vmId, node), Is.EqualTo(expected));

        void ChangesSomething_ShouldWarnUnlessEveryPartIsAKnownRead(string command, bool expected) =>
            Assert.That(AiFixRules.ChangesSomething(command), Is.EqualTo(expected));

        void Guide_WhenNoGestureIsOffered_ShouldNotAskForAnAction() =>
            Assert.That(AiFixRules.Guide([], AiFixRules.Screens(false)), Does.Not.Contain("ACTION:"));
    }

    private static AiHandoffInput Input(IReadOnlyList<AiSolutionDto> tried, string? log) =>
        new("Éteindre <nom>", "Vérification : qmshutdown\nType d'objet : Tâche", log, tried, AiSolutionAction.Stop, "lancé", AiSolutionRules.GuestActions,
            _AllScreens);

    [Test]
    public void Parse_WhenCommandWithoutTitleContainsDoubleColon_ShouldKeepTheWholeCommand()
    {
        var ipv6 = Parse("Explication.\nCOMMANDE: ping6 fe80::1%eth0");
        var perl = Parse("Explication.\nCOMMANDE: perl -MFoo::Bar -e1");
        var titled = Parse("Explication.\nCOMMANDE: Joindre la voisine :: ping6 fe80::1%eth0");
        var bare = Parse("Explication.\nCOMMANDE: Statut::pvesm status");
        var halfSpaced = Parse("Explication.\nCOMMANDE: Voir l'état ::pvesm status");
        var action = Parse("Explication.\nACTION: Arrêter la VM::forcer-arret");

        Assert.Multiple(() =>
        {
            Assert.That(ipv6.Solutions.Single().Command, Is.EqualTo("ping6 fe80::1%eth0"));
            Assert.That(ipv6.Solutions.Single().Title, Is.Empty);
            Assert.That(perl.Solutions.Single().Command, Is.EqualTo("perl -MFoo::Bar -e1"));
            Assert.That(titled.Solutions.Single().Title, Is.EqualTo("Joindre la voisine"));
            Assert.That(titled.Solutions.Single().Command, Is.EqualTo("ping6 fe80::1%eth0"));
            Assert.That(bare.Solutions.Single().Title, Is.EqualTo("Statut"), "séparateur collé, titre d'un seul mot : toujours lu");
            Assert.That(bare.Solutions.Single().Command, Is.EqualTo("pvesm status"));
            Assert.That(halfSpaced.Solutions.Single().Title, Is.EqualTo("Voir l'état"));
            Assert.That(halfSpaced.Solutions.Single().Command, Is.EqualTo("pvesm status"));
            Assert.That(action.Solutions.Single().Action, Is.EqualTo(AiSolutionAction.Stop), "un titre de plusieurs mots collé au « :: » reste lu pour un geste");
            Assert.That(action.Solutions.Single().Title, Is.EqualTo("Arrêter la VM"));
        });
    }
}
