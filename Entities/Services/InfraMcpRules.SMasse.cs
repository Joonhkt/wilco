using System.Globalization;
using System.Text;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>A VM of a mass action shown in the preview: its name, its number, and what will happen to it (state, snapshot, node, RAM).</summary>
public sealed record McpMassItem(string Name, int VmId, string Detail);

/// <summary>
///     MCP tools "Sensitive: mass actions and Tools": preview of a mass action (the VMs named, those excluded only
///     counted), its identifier derived from what it shows, result VM by VM, and the "VMID=MB" of "Reduce RAM". Nothing is written here.
/// </summary>
public static partial class InfraMcpRules
{
    /// <summary>
    ///     Identifier of the preview: the tool, the datacenter, each VM with what will happen to it, the choice and the option. One VM more or less,
    ///     a changed state or snapshot give another identifier: the application then refuses and returns the new preview.
    /// </summary>
    public static string MassPreviewId(string tool, string datacenterId, IEnumerable<McpMassItem> items, string? choice = null, bool option = false) =>
        McpPreviewRules.Id(tool, datacenterId, items.Select(i => string.Create(CultureInfo.InvariantCulture, $"{i.VmId}={i.Name}={i.Detail}")), choice, option);

    /// <summary>
    ///     Preview of a mass action: the action and the number of VMs, one line per permitted VM, those left aside (named: the person
    ///     sees them), those excluded (counted, never named), then the identifier to give back and, for a destructive action, the text to copy.
    /// </summary>
    public static string MassPreview(string what, string datacenter, IReadOnlyList<McpMassItem> items, IReadOnlyList<string> aside, int refused,
        string previewId, string? confirm, int limit, string? applyTool = null)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(aside);
        var text = new StringBuilder(string.Format(C, Messages.Mcp_SMasse_PreviewHead, what, items.Count, datacenter)).AppendLine();
        if (items.Count > 0)
            text.AppendLine(Lines(items, i => $"{i.Name} ({i.VmId}) : {i.Detail}", limit));
        foreach (var line in aside.ShownSelect(limit, a => string.Format(C, Messages.Mcp_SMasse_Aside, a)))
            text.AppendLine(line);
        if (refused > 0)
            text.AppendLine(string.Format(C, Messages.Mcp_SMasse_Refused, refused));
        // A preview-only tool (preview_cpu_bulk) names the tool that applies; "call the tool again" would make it call itself again.
        text.Append(confirm is null
            ? applyTool is not null ? string.Format(C, Messages.Mcp_SMasse_PreviewIdFor, previewId, applyTool) : string.Format(C, Messages.Mcp_SMasse_PreviewId, previewId)
            : string.Format(C, Messages.Mcp_SMasse_PreviewIdConfirm, previewId, confirm));
        return text.ToString();
    }

    /// <summary>Result of a mass action done VM by VM: the summary, then one line per VM (Proxmox task, failure and its reason, left aside).</summary>
    public static string MassResult(string what, BulkPowerResult result, int limit)
    {
        ArgumentNullException.ThrowIfNull(result);
        var text = new StringBuilder(string.Format(C, Messages.Mcp_SMasse_ResultHead, what, result.Succeeded, result.Failed, result.Skipped));
        if (result.OperationNumber is { Length: > 0 } number)
            text.Append(string.Format(C, Messages.Mcp_Op_Number, number));
        if (result.Items.Count > 0)
            text.AppendLine().Append(Lines(result.Items, i =>
            {
                var name = $"{i.Name ?? "?"} ({i.VmId})";
                return !i.Success ? string.Format(C, Messages.Mcp_SMasse_ResultFailed, name, i.Error?.Message ?? "—")
                    : i.Skipped ? string.Format(C, Messages.Mcp_SMasse_ResultSkipped, name)
                    : string.Format(C, Messages.Mcp_SMasse_ResultTask, name, i.Upid ?? i.Task?.Upid ?? "—");
            }, limit));
        return text.ToString();
    }

    /// <summary>
    ///     RAM to set per VM, written "VMID=MB" ("101=2048"); null and the readable refusal at the first badly written or duplicate item. The rule
    ///     of the reduction (never more, never below what is used) remains that of the service.
    /// </summary>
    public static (IReadOnlyList<(int VmId, long MemoryMb)>? Items, string? Error) MemoryItems(IEnumerable<string> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        var list = new List<(int, long)>();
        foreach (var raw in items)
        {
            var parts = (raw ?? "").Split('=', 2, StringSplitOptions.TrimEntries);
            if (parts.Length != 2 || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var vmId)
                                  || !long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var mb) || mb <= 0
                                  || list.Any(i => i.Item1 == vmId))
                return (null, string.Format(C, Messages.Mcp_SMasse_MemoryItemInvalid, raw));
            list.Add((vmId, mb));
        }

        return list.Count > 0 ? (list, null) : (null, string.Format(C, Messages.Mcp_SMasse_MemoryItemInvalid, ""));
    }
}
