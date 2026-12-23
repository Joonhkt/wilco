using System.Globalization;
using Entities.Models;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>Badge of a VM page tab: short text, color (<c>ok</c>, <c>warning</c>, <c>critical</c>; null: neutral) and tooltip.</summary>
public sealed record VmTabBadge(string Text, string? Tone, string Title);

/// <summary>VM page tabs: list, displayed tab, shown tabs, old addresses and badges.</summary>
public static class VmDetailTabRules
{
    /// <summary>All possible tabs: key, label, icon.</summary>
    public static (string Key, string Label, string Icon)[] Tabs =>
    [
        ("summary", T("Résumé"), "bi-grid"), ("services", T("Services"), "bi-globe2"), ("software", T("Logiciels"), "bi-box-seam"), ("console", T("Console"), "bi-terminal"), ("snapshots", T("Snapshots"), "bi-camera"),
        ("backups", T("Sauvegarde"), "bi-archive"), ("firewall", T("Pare-feu"), "bi-shield"), ("tasks", T("Tâches"), "bi-list-check"),
        // Module tabs (Entities/Modules), after them.
        .. Modules.ModuleCatalog.VmTabs.Select(t => (t.Id, T(t.Label), t.Icon))
    ];

    /// <summary>
    ///     Old addresses of tabs that became windows (links, bookmarks, right-click menu): open the window over the summary
    ///     (Migrate, HA, Move the disks).
    /// </summary>
    public static readonly string[] DialogTabs = ["migration", "ha", "disks", "stop", "shutdown", "reboot", "start"];

    /// <summary>Actions requested by the address ("?tab=stop", readable address "?shutdown").</summary>
    public static readonly IReadOnlyDictionary<string, PowerAction> PendingPower = new Dictionary<string, PowerAction>(StringComparer.Ordinal)
    {
        ["stop"] = PowerAction.Stop, ["shutdown"] = PowerAction.Shutdown, ["reboot"] = PowerAction.Reboot, ["start"] = PowerAction.Start
    };

    /// <summary>Displayed tab: the one of the address if it exists, otherwise the summary (an old Migration or HA address too).</summary>
    public static string Current(string? tab) => tab is not null && Tabs.Any(t => t.Key == tab) ? tab : "summary";

    /// <summary>Tab shown: Services if there are any, Software once read, Firewall with its state; the open tab always is.</summary>
    public static bool IsShown(string key, string current, bool hasServices, bool softwareRead, bool firewallKnown) => key switch
    {
        "services" => hasServices || current == "services",
        "software" => softwareRead || current == "software",
        "firewall" => firewallKnown,
        _ => true
    };

    /// <summary>Services: their number.</summary>
    public static VmTabBadge ServicesBadge(int count) =>
        new(count.ToString(CultureInfo.CurrentCulture), null, count > 1 ? $"{count} services" : "1 service");

    /// <summary>Snapshots: their number.</summary>
    public static VmTabBadge SnapshotsBadge(int count) =>
        new(count.ToString(CultureInfo.CurrentCulture), null, count > 1 ? $"{count} snapshots" : $"{count} snapshot");

    /// <summary>Firewall: the state (rules, enabled, disabled), "of the container" for a <paramref name="container" />; null: state unknown, no badge.</summary>
    public static VmTabBadge FirewallBadge(bool enabled, int? rules, bool container = false) =>
        new(enabled ? rules is { } n ? Words.N(n, T("règle"), T("règles")) : T("activé") : T("désactivé"), enabled ? "ok" : "warning",
            (enabled, container) switch
            {
                (true, true) => T("Pare-feu Proxmox du conteneur activé"),
                (true, false) => T("Pare-feu Proxmox de la VM activé"),
                (false, true) => T("Pare-feu Proxmox du conteneur désactivé : les cartes cochées « firewall » ne filtrent rien"),
                _ => T("Pare-feu Proxmox de la VM désactivé : les cartes cochées « firewall » ne filtrent rien")
            });

    /// <summary>
    ///     Software: the detected vulnerabilities (like the tab's section), otherwise the risky software; null if there is neither.
    ///     <paramref name="riskLabel" />: the worst risk, in words.
    /// </summary>
    public static VmTabBadge? SoftwareBadge(GuestSoftwareDto software, int findings, string riskLabel)
    {
        if (findings == 0 && software.AtRisk == 0)
            return null;
        // No fixable vulnerability: grey badge; says nothing about pending packages (never "up to date").
        if (software.Tally.AwaitingFix)
            return new VmTabBadge(software.Tally.Waiting.ToString(CultureInfo.CurrentCulture), null,
                T("Aucune faille corrigeable, en attente de correctif : {0}", Words.N(software.Tally.Waiting, T("faille sans correctif publié"), T("failles sans correctif publié"))));
        return new VmTabBadge((findings > 0 ? findings : software.AtRisk).ToString(CultureInfo.CurrentCulture),
            software.Risk >= SoftwareRisk.High ? "critical" : "warning",
            findings > 0
                ? T("{0} (pire : {1})", Words.N(findings, T("faille détectée"), T("failles détectées")), riskLabel)
                : T("{0} à risque (pire : {1})", Words.N(software.AtRisk, T("logiciel"), T("logiciels")), riskLabel));
    }

    /// <summary>
    ///     Backups: not covered (orange), outside expected coverage (grey), otherwise the age of the last one with the threshold color.
    ///     <paramref name="plan" />: null until the scheduled backups are read.
    /// </summary>
    public static VmTabBadge BackupsBadge(GuestPlan? plan, DateTimeOffset? last, DateTimeOffset now, double warningHours, double criticalHours,
        bool container = false)
    {
        var title = VmDetailLabelRules.BackupTitle(last, warningHours, criticalHours, container);
        if (plan is { Alarm: true })
            return new VmTabBadge(T("non couverte"), "warning", T("Dans aucune sauvegarde programmée active : Proxmox ne la sauvegarde pas tout seul. {0}", title));
        var age = last is { } at ? GuestSheetRules.AgeLabel(now - at) : T("aucune");
        if (plan is { State: not GuestPlanState.Covered } grey)
            return new VmTabBadge(age, null, VmDetailLabelRules.NotExpectedTitle(grey.State));
        return new VmTabBadge(age, VmDetailLabelRules.BackupTone(GuestSheetRules.BackupAge(last, now, warningHours, criticalHours)), title);
    }
}
