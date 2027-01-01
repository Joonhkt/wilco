using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>Texts of MCP tools: reference of a Health point, certificates, probes, Docker containers, OS filter.</summary>
public static partial class InfraMcpRules
{
    /// <summary>"image" sort of the containers: most recent image first (the one of the Docker page), otherwise by name.</summary>
    public const string SortImageDate = "image-date";

    /// <summary>"out of support" value of the OS filter (end of support passed), in French or in English.</summary>
    public static bool IsOutOfSupport(string? os) =>
        os?.Trim().ToLowerInvariant() is InventoryFilterRules.OsOutOfSupport or "out-of-support" or "unsupported";

    /// <summary>OS filter of list_guests: system family ("Debian", "Windows Server") or "out of support", like the Inventory.</summary>
    public static bool OsMatches(GuestSummary guest, string? os)
    {
        ArgumentNullException.ThrowIfNull(guest);
        if (string.IsNullOrWhiteSpace(os))
            return true;
        var wanted = IsOutOfSupport(os) ? InventoryFilterRules.OsOutOfSupport : os.Trim();
        return InventoryFilterRules.OsValues(guest.OsLabel, guest.OsSupport?.State).Contains(wanted, StringComparer.OrdinalIgnoreCase);
    }

    // A point of a PBS server is never marked "action possible": fix_health_point only targets a datacenter.
    private static string HealthRef(HealthFindingDto finding, IReadOnlyDictionary<(string, string, string), string> targets, Func<string, bool>? fixable,
        ISet<string> pbsTargets) =>
        finding.Check is { } check && targets.TryGetValue((finding.DatacenterName ?? "", check, finding.Subject ?? ""), out var target)
            ? string.Format(C, Messages.Mcp_Health_Ref, target, check, finding.Subject is { Length: > 0 } subject ? $" subject={subject}" : "")
              + (fixable?.Invoke(check) == true && !pbsTargets.Contains(target) ? Messages.Mcp_Health_Fixable : "")
            : "";

    /// <summary>Diagnosis of a point: cause, suggested action and target, and whether fix_health_point can do it (never on a PBS).</summary>
    public static string HealthFix(HealthFixDto fix, bool onPbs = false, string? previewId = null)
    {
        ArgumentNullException.ThrowIfNull(fix);
        var lines = new List<string> { string.Format(C, Messages.Mcp_HealthFix_Cause, fix.Cause) };
        if (fix.Gesture is not { Length: > 0 } gesture)
            lines.Add(Messages.Mcp_HealthFix_NoGesture);
        else
        {
            lines.Add(string.Format(C, Messages.Mcp_HealthFix_Gesture, gesture, fix.TargetLabel ?? fix.Subject ?? fix.TargetId));
            // Retained and presented fingerprints: the one pinned by fix_health_point is seen before the approval.
            lines.AddRange(fix.Comparisons.Select(c => string.Format(C, Messages.Mcp_HealthFix_Compare, c.Label, c.Value)));
            lines.Add(onPbs ? Messages.Error_Mcp_HealthFixOutside
                : fix.Existing ? Messages.Mcp_HealthFix_Existing
                : fix.Blocker is { Length: > 0 } blocker ? string.Format(C, Messages.Mcp_HealthFix_Blocked, blocker)
                : Messages.Mcp_HealthFix_Ready);
            if (previewId is not null && !onPbs && HealthFixNeedsPreview(fix))
                lines.Add(string.Format(C, Messages.Mcp_HealthFix_PreviewId, previewId));
        }

        return string.Join(Environment.NewLine, lines);
    }

    /// <summary>
    ///     What fix_health_point will act on, to be named in the arming request: fingerprint to pin (whole), or list and choice shown by the
    ///     diagnosis (a long one: its start and its digest, another list never has the same name); null if the diagnosis shows none.
    /// </summary>
    public static string? HealthFixSeen(HealthFixDto fix)
    {
        ArgumentNullException.ThrowIfNull(fix);
        return fix.Comparisons.Count > 0 || fix.Shown is not { Length: > MaxSeen } shown
            ? fix.Shown
            : $"{shown[..MaxSeen]}… {McpPreviewRules.Digest(shown)}";
    }

    private const string FixTool = "fix_health_point";

    /// <summary>Longest list named whole in the arming request of a Health item.</summary>
    private const int MaxSeen = 60;

    /// <summary>Identifier of what the diagnosis shows (item, action, target, list): fix_health_point only does what was shown.</summary>
    public static string HealthFixPreviewId(string datacenterId, HealthFixDto fix)
    {
        ArgumentNullException.ThrowIfNull(fix);
        return McpPreviewRules.Id(FixTool, datacenterId, [$"check={fix.Check}", $"subject={fix.Subject}", $"gesture={fix.Gesture}", $"target={fix.TargetLabel}"], fix.Shown, false);
    }

    /// <summary>The action has a list or a choice that may change between the diagnosis and the fix: its previewId is asked.</summary>
    public static bool HealthFixNeedsPreview(HealthFixDto fix)
    {
        ArgumentNullException.ThrowIfNull(fix);
        return CanFix(fix) && !string.IsNullOrEmpty(fix.Shown);
    }

    /// <summary>Suggested action that fix_health_point can do: an action, no blocker, not an action opened elsewhere.</summary>
    public static bool CanFix(HealthFixDto? fix) => fix is { Gesture.Length: > 0, Blocker: null or "", Existing: false };

    /// <summary>Certificates of the Certificates page: interface, nodes, PBS, IPMI, Gatus; the closest to expiry first.</summary>
    public static string Certificates(CertificatesOverviewDto overview, int limit)
    {
        ArgumentNullException.ThrowIfNull(overview);
        var entries = overview.Entries.OrderBy(e => e.DaysLeft ?? int.MaxValue).ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ToList();
        var head = string.Format(C, Messages.Mcp_Cert_Head, entries.Count, overview.WarningDays, overview.CriticalDays);
        if (overview.Skipped.Count > 0)
            head += Environment.NewLine + string.Format(C, Messages.Mcp_Cert_Skipped, string.Join(Words.Semicolon, overview.Skipped));
        return entries.Count == 0 ? head : head + Environment.NewLine + Lines(entries, Certificate, limit);
    }

    public static string Certificate(CertificateEntryDto entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        // Group and state in the words of the screen (never "Wilco", "Valid"): lists of Messages in the order of the enumerations.
        var group = entry.Pbs ? "PBS" : entry.Ipmi ? "IPMI" : Nth(Messages.Mcp_Cert_Groups, (int)entry.Group, entry.Group.ToString());
        var state = Nth(Messages.Mcp_Cert_States, (int)entry.State, entry.State.ToString());
        var where = string.Join(" · ", new[] { entry.DatacenterName, entry.Node, entry.Context }.Where(w => !string.IsNullOrWhiteSpace(w)));
        var due = entry.DaysLeft is { } days ? string.Format(C, Messages.Mcp_Cert_Days, days) : Messages.Mcp_Cert_NoDate;
        return string.Format(C, Messages.Mcp_Cert_Line, group, entry.Name, where.Length > 0 ? $" ({where})" : "", state, due)
               + (entry.AcmeConfigured ? Messages.Mcp_Cert_Acme : "");
    }

    private static string Nth(string list, int index, string fallback) => list.Split('|') is var items && index >= 0 && index < items.Length ? items[index] : fallback;

    public static string Probe(ProbeDto probe)
    {
        ArgumentNullException.ThrowIfNull(probe);
        return string.Format(C, Messages.Mcp_Probe_Line, probe.Id, probe.Name, probe.Type, probe.Target, probe.ClientCode, probe.IntervalSeconds);
    }

    /// <summary>Containers read on a Docker host: by name, or most recent image first (<see cref="SortImageDate" />, unknown date last).</summary>
    public static string DockerContainers(DockerHostReadDto read, string? sort, int limit)
    {
        ArgumentNullException.ThrowIfNull(read);
        var byDate = string.Equals(sort?.Trim(), SortImageDate, StringComparison.OrdinalIgnoreCase);
        var containers = (byDate
            ? read.Containers.OrderByDescending(c => c.ImageCreatedAt.HasValue).ThenByDescending(c => c.ImageCreatedAt).ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
            : read.Containers.OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase)).ToList();
        if (containers.Count == 0)
            return read.Error ?? Messages.Mcp_Docker_None;
        return Lines(containers, c => string.Format(C, Messages.Mcp_Docker_Line, c.Name, c.Image, c.State,
            c.ImageCreatedAt is { } at ? string.Format(C, Messages.Mcp_Docker_ImageDate, at.ToLocalTime().ToString("d", C)) : ""), limit);
    }
}
