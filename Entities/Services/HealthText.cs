using System.Globalization;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     Texts of the Health header (page, and any screen that reuses the last result): "Checked on 03/10 at 14:20 (scheduled, 42 s) · next
///     check on 04/10 at 14:20", progress of a run under way. Local times.
/// </summary>
public static class HealthText
{
    private static CultureInfo _Culture => CultureInfo.CurrentCulture;

    /// <summary>"03/10 at 14:20" (local time).</summary>
    public static string When(DateTimeOffset value) => Text.T("{0:dd/MM} à {0:HH:mm}", value.ToLocalTime());

    /// <summary>"05/10 06:00" (local time): last and next check, history.</summary>
    public static string Short(DateTimeOffset value) => value.ToLocalTime().ToString("dd/MM HH:mm", _Culture);

    /// <summary>Date of a block: "06:00" on the same day (local time of <paramref name="now" />), "04/10 06:00" on another day.</summary>
    public static string Stamp(DateTimeOffset value, DateTimeOffset now)
    {
        var local = value.ToLocalTime();
        return local.Date == now.ToLocalTime().Date ? local.ToString("HH:mm", _Culture) : Short(value);
    }

    /// <summary>"1 critical, 4 warnings, 2 information" (severities without a point are omitted); "nothing to report" without a point.</summary>
    public static string Counts(int critical, int warnings, int infos)
    {
        var parts = new List<string>(3);
        if (critical > 0)
            parts.Add(Words.Format(critical, Messages.Sante_Ui_CriticalOne, Messages.Sante_Ui_CriticalMany));
        if (warnings > 0)
            parts.Add(Words.Format(warnings, Messages.Sante_Ui_WarningOne, Messages.Sante_Ui_WarningMany));
        if (infos > 0)
            parts.Add(Words.Format(infos, Messages.Sante_Ui_InfoOne, Messages.Sante_Ui_InfoMany));
        return parts.Count == 0 ? Messages.Sante_Ui_NothingToReport : string.Join(", ", parts);
    }

    /// <summary>
    ///     Label of the button leading to the page of a point, according to its link: "Ceph page", "Node sheet", "Datacenter sheet",
    ///     "VM page", "PBS page", "Datastore contents", "DR capacity", "Inventory", "Tasks", "API tokens"; "See" for another page.
    /// </summary>
    /// <summary>"Disks" view of the Ceph page (?view=disques): "See the disks" link of Health (OSD encryption).</summary>
    public const string DisksView = "disques";

    /// <summary>"Network" action of the Ceph page (?action=reseau): opens "Encrypt the Ceph network" (Health link).</summary>
    public const string NetworkAction = "reseau";

    public static string LinkLabel(string? link)
    {
        if (string.IsNullOrWhiteSpace(link))
            return Messages.Sante_Link_Other;
        // Permissions of the Entra ID application (members of the linked groups not read): the action that fixes the point.
        if (link.StartsWith(SignInRules.GraphConsentPrefix, StringComparison.Ordinal))
            return Messages.Sante_Link_EntraConsent;
        var query = link.IndexOf('?', StringComparison.Ordinal);
        var path = query < 0 ? link : link[..query];
        var parameters = query < 0 ? "" : link[(query + 1)..];
        var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return segments switch
        {
            ["datacenters", _, "ceph"] => Messages.Sante_Link_Ceph,
            ["datacenters", _] when HasParameter(parameters, "tab", AppLinks.CephTab) && HasParameter(parameters, "view", DisksView) => Messages.Sante_DiskEncryptionAction,
            ["datacenters", _] when HasParameter(parameters, "tab", AppLinks.CephTab) && HasParameter(parameters, "action", NetworkAction) => Messages.Sante_CephNetworkAction,
            ["datacenters", _] when HasParameter(parameters, "tab", AppLinks.CephTab) => Messages.Sante_Link_Ceph,
            ["datacenters", _, "nodes", _] => Messages.Sante_Link_Node,
            ["datacenters", _, "vms", _] => Messages.Sante_Link_Vm,
            ["datacenters", _] => Messages.Sante_Link_Datacenter,
            ["pbs", _] when HasParameter(parameters, "store") => Messages.Sante_Link_Datastore,
            ["pbs", _] => Messages.Sante_Link_Pbs,
            ["reports"] when HasParameter(parameters, "tab", "capacity") => Messages.Sante_Link_Capacity,
            ["reports", "pra" or "capacity"] => Messages.Sante_Link_Capacity,
            ["reports"] => Messages.Sante_Link_Reports,
            ["inventory"] => Messages.Sante_Link_Inventory,
            ["tasks"] when HasParameter(parameters, "upid") => Messages.Sante_Link_TaskLog,
            ["tasks"] => Messages.Sante_Link_Tasks,
            ["infrastructure"] when HasParameter(parameters, "tab", "token") => Messages.Sante_Link_Tokens,
            _ => Messages.Sante_Link_Other
        };
    }

    private static bool HasParameter(string query, string name, string? value = null) =>
        query.Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(pair => pair.Split('=', 2))
            .Any(pair => pair[0] == name && (value is null || (pair.Length == 2 && Uri.UnescapeDataString(pair[1]) == value)));

    /// <summary>"42 s", "3 min 05 s", "1 h 07 min".</summary>
    public static string Duration(double seconds)
    {
        return Durations.Format(TimeSpan.FromSeconds(Math.Max(0, Math.Round(seconds))));
    }

    /// <summary>
    ///     "scheduled", "at startup", "manual, by utilisateur@example.com". <paramref name="mayName" /> false: the person reading cannot see
    ///     another account's identifier (nor the audit); they read "manual, by another person".
    /// </summary>
    public static string Trigger(HealthTrigger trigger, string? requestedBy, bool mayName = true) => trigger switch
    {
        HealthTrigger.Startup => Messages.Sante_Ui_TriggerStartup,
        HealthTrigger.Scheduled => Messages.Sante_Ui_TriggerScheduled,
        HealthTrigger.AfterChange => Messages.Sante_Ui_TriggerAfterChange,
        _ when string.IsNullOrEmpty(requestedBy) => Messages.Sante_Ui_TriggerManual,
        _ when !mayName => Messages.Sante_Ui_TriggerManualOther,
        _ => string.Format(_Culture, Messages.Sante_Ui_TriggerManualBy, requestedBy)
    };

    /// <summary>
    ///     Last full check and next deadline: "Checked on 03/10 at 14:20 (scheduled, 42 s) · next check on 04/10 at 14:20"; before the very
    ///     first one: "No check completed yet · next check on …".
    /// </summary>
    public static string Header(HealthStatusDto status)
    {
        var next = status.NextRunAt is { } at ? string.Format(_Culture, Messages.Sante_Ui_Next, When(at)) : null;
        var checkedText = status.LastFull is { FinishedAt: { } finished } last
            ? string.Format(_Culture, Messages.Sante_Ui_Checked, When(finished), Trigger(last.Trigger, last.RequestedBy), Duration(last.DurationSeconds ?? 0))
            : Messages.Sante_Ui_NeverChecked;
        return next is null ? checkedText : $"{checkedText} · {next}";
    }

    /// <summary>"Check in progress (manual, by …): 3 / 7 block(s), launched at 14:20"; null if nothing is running.</summary>
    public static string? Progress(HealthStatusDto status, Func<string?, bool>? mayName = null) => status.Current is { } run
        ? string.Format(_Culture, Messages.Sante_Ui_Running, Trigger(run.Trigger, run.RequestedBy, mayName?.Invoke(run.RequestedBy) ?? true), run.Done, run.Total,
            run.StartedAt.ToLocalTime().ToString("HH:mm", _Culture))
        : null;

    /// <summary>Progress 0..1 of the run under way (0 without a block to check).</summary>
    public static double ProgressFraction(HealthStatusDto status) =>
        status.Current is { Total: > 0 } run ? Math.Clamp((double)run.Done / run.Total, 0, 1) : 0;

    /// <summary>
    ///     Real term kept in small print next to the family (grey badge) when the title is written in plain words: "DR", "N+1", "noout",
    ///     "ACME", "fingerprint"; null for the other points. Key: check identifier (<c>Check</c>).
    /// </summary>
    public static string? Term(string? check) => check switch
    {
        "capacity-n1" or "capacity-n1-configured" => "N+1",
        "capacity-not-relocatable" => Text.T("PRA"),
        "ceph-noout" or "ceph-noout-old" => "noout",
        "certificate" => "ACME",
        "ipmi-certificate" => Text.T("empreinte"),
        _ => null
    };

    /// <summary>Command to run on a node to fix the point by hand, collapsed by default behind "Command"; null without a command.</summary>
    public static string? Command(string? check) => check switch
    {
        "ceph-noout" or "ceph-noout-old" => "ceph osd unset noout",
        "ceph-delete-allowed" => "ceph config rm mon mon_allow_pool_delete",
        "certificate" => "pvenode acme cert order",
        _ => null
    };
}
