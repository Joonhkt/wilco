using System.Globalization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     MCP tools "Sensitive actions: node maintenance, power and management cards": identifier of the preview
///     of a maintenance (of a node or of the whole cluster), text returned as long as the approval is not given, time of a schedule and
///     parts of a host restore read from text. Nothing is written here: the tools call the services of the screen.
/// </summary>
public static partial class InfraMcpRules
{
    /// <summary>
    ///     Identifier of the preview of a node's maintenance: what will be done (retained operations, mode, refusals) and each VM with its target
    ///     and its fate; it changes as soon as a VM arrives, leaves, changes target or the maintenance gets blocked.
    /// </summary>
    /// <remarks><paramref name="runAt" />: time of a scheduled maintenance, which is part of what was seen.</remarks>
    public static string MaintenancePreviewId(string tool, string datacenterId, MaintenancePreviewDto preview, DateTimeOffset? runAt = null)
    {
        ArgumentNullException.ThrowIfNull(preview);
        var i = CultureInfo.InvariantCulture;
        return McpPreviewRules.Id(tool, datacenterId,
        [
            "ops=" + preview.Operations, "mode=" + preview.UpdateMode, "blocked=" + preview.Blocked, "hidden=" + preview.HiddenGuests.ToString(i),
            "returns=" + preview.PendingReturn.Count.ToString(i), "packages=" + preview.PackagesPending.ToString(i),
            .. preview.Guests.Select(g => string.Create(i, $"vm={g.VmId}:{g.Status}:{g.Target}:{g.ShutdownChosen}:{g.StayChosen}:{g.Migratable}")),
            .. (runAt is { } at ? [string.Create(i, $"at={at.ToUnixTimeSeconds()}")] : Array.Empty<string>())
        ], preview.Node, false);
    }

    /// <summary>
    ///     Identifier of the plan for updating the whole cluster: verdict, reason, and each step (server, verdict, VMs and their target) in
    ///     order; the choice (action, mode) is part of it.
    /// </summary>
    public static string ClusterPlanPreviewId(string datacenterId, ClusterPlanDto plan, string choice)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var i = CultureInfo.InvariantCulture;
        return McpPreviewRules.Id("start_maintenance_cluster", datacenterId,
        [
            "verdict=" + plan.Verdict, "reason=" + plan.Reason,
            .. plan.Steps.Select(s => string.Create(i, $"step={s.Number}:{s.Node}:{s.Verdict}:")
                                      + string.Join('|', s.Guests.Select(g => string.Create(i, $"{g.VmId}>{g.Target}"))))
        ], choice, plan.KeepMoved);
    }

    /// <summary>Action not done yet: the identifier to give back (stale preview: said first), then the preview itself.</summary>
    public static string PreviewAsk(string previewId, bool stale, string preview) =>
        (stale ? Messages.Mcp_SMasse_PreviewChanged + Environment.NewLine : "")
        + string.Format(C, Messages.Mcp_SMasse_PreviewId, previewId) + Environment.NewLine + preview;

    /// <summary>Time of a schedule in ISO 8601 (with or without time zone: without, the host's one); null if unreadable.</summary>
    public static DateTimeOffset? RunAt(string? text) =>
        DateTimeOffset.TryParse(text?.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var at) ? at : null;

    /// <summary>Parts of a host restore given as text ("Network", "ssh"…), without duplicates; null if one is unknown.</summary>
    public static IReadOnlyList<HostRestorePart>? HostRestoreParts(IEnumerable<string> parts)
    {
        var read = new List<HostRestorePart>();
        foreach (var part in parts ?? [])
        {
            if (!Enum.TryParse<HostRestorePart>(part?.Trim(), true, out var value) || !Enum.IsDefined(value))
                return null;
            if (!read.Contains(value))
                read.Add(value);
        }

        return read;
    }
}
