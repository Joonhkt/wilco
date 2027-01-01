using System.Globalization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     MCP tools "Sensitive: nodes": hardware of a mapping read from the tool, and short replies (checks of a new host,
///     preview of an addition, SSH key, test, mappings). Never a password: the add request carries it, no reply repeats it.
/// </summary>
public static partial class InfraMcpRules
{
    /// <summary>
    ///     Hardware of a mapping, one per node: "node=path", "node=path=vendor:model" or "…=IOMMU group" (PCI path or USB port,
    ///     without "="); the first badly written entry is returned, nothing is created.
    /// </summary>
    public static (IReadOnlyList<HardwareMappingEntryDto> Entries, string? Error) MappingEntries(IEnumerable<string>? entries)
    {
        var parsed = new List<HardwareMappingEntryDto>();
        foreach (var raw in entries ?? [])
        {
            var parts = (raw ?? "").Split('=', StringSplitOptions.TrimEntries);
            int? group = null;
            if (parts.Length == 4 && int.TryParse(parts[3], NumberStyles.None, CultureInfo.InvariantCulture, out var iommu))
                group = iommu;
            if (parts.Length is < 2 or > 4 || parts[0].Length == 0 || parts[1].Length == 0 || (parts.Length == 4 && group is null))
                return ([], string.Format(C, Messages.Mcp_SNoeuds_BadEntry, raw));
            parsed.Add(new HardwareMappingEntryDto
            {
                Node = parts[0], Path = parts[1], VendorDevice = parts.Length > 2 && parts[2].Length > 0 ? parts[2] : null, IommuGroup = group
            });
        }

        return (parsed, null);
    }

    /// <summary>Mappings of the datacenter read again after the creation: one line per mapping, its type and one device per node.</summary>
    public static string Mappings(HardwareMappingsDto mappings, int limit)
    {
        ArgumentNullException.ThrowIfNull(mappings);
        return Lines(mappings.Mappings, m => string.Format(C, Messages.Mcp_SNoeuds_MappingLine, m.Name, m.Type,
            string.Join(", ", m.Entries.Select(e => $"{e.Node} {e.Path}".Trim()))), limit);
    }

    /// <summary>Preview of the addition of a node: cluster, entry node, read version, what blocks, then one line per check.</summary>
    public static string NodeJoinPreview(NodeJoinPreviewDto preview)
    {
        ArgumentNullException.ThrowIfNull(preview);
        var lines = new List<string>
        {
            string.Format(C, Messages.Mcp_SNoeuds_Preview, preview.ClusterName ?? "?", preview.Member ?? "?", preview.Version ?? "?",
                preview.Links.ToString(C)),
            preview.Blocked is { Length: > 0 } blocked ? string.Format(C, Messages.Mcp_SNoeuds_Blocked, blocked) : Messages.Mcp_SNoeuds_Possible
        };
        if (preview.InstallCommand is { Length: > 0 } install)
            lines.Add(string.Format(C, Messages.Mcp_SNoeuds_Install, install));
        if (preview.HostKey is { Length: > 0 } hostKey)
            lines.Add(string.Format(C, Messages.Mcp_SNoeuds_HostKey, hostKey, NodeJoinRules.HostKeyCommand));
        lines.AddRange(preview.Checks.Select(c => string.Format(C, Messages.Mcp_SNoeuds_Check, c.Label, ValueText(c.Status), c.Message)));
        return string.Join(Environment.NewLine, lines);
    }

    /// <summary>Outcome of a fix: its message, the host that reboots or the job started, then the checks read again.</summary>
    public static string NodeFix(string what, NodeFixResultDto result)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (result.Job is { } job)
            return EcrJob(what, job);
        var lines = new List<string> { string.Format(C, Messages.Mcp_Op_Saved, what) };
        if (result.Message is { Length: > 0 } message)
            lines.Add(message);
        if (result.Rebooting)
            lines.Add(Messages.Mcp_SNoeuds_Rebooting);
        if (result.Checks is { } checks)
        {
            if (checks.Error is { Length: > 0 } error)
                lines.Add(error);
            lines.AddRange(checks.Checks.Select(c => string.Format(C, Messages.Mcp_SNoeuds_Check, c.Label, ValueText(c.State), c.Message)
                                                     + (c.Change is { Length: > 0 } change ? string.Format(C, Messages.Mcp_SNoeuds_Change, change) : "")));
        }

        return string.Join(Environment.NewLine, lines);
    }

    /// <summary>Maintenance SSH key: public key and fingerprint (the private one is never returned), script version, retained hosts, command to paste.</summary>
    public static string NodeSshStatus(NodeSshStatusDto status)
    {
        ArgumentNullException.ThrowIfNull(status);
        if (!status.HasKey)
            return Messages.Mcp_SNoeuds_NoKey;
        var text = string.Format(C, Messages.Mcp_SNoeuds_Key, status.Fingerprint ?? "?", NodeScriptVersion.Text(status.ScriptVersion), status.Hosts.Count.ToString(C));
        return status.InstallCommand is { Length: > 0 } install ? text + Environment.NewLine + string.Format(C, Messages.Mcp_SNoeuds_Install, install) : text;
    }

    /// <summary>Test of the key or update of the script on a host: succeeded or not, and the message of the screen.</summary>
    public static string NodeSshTest(string what, NodeSshTestDto test)
    {
        ArgumentNullException.ThrowIfNull(test);
        return string.Format(C, test.Success ? Messages.Mcp_SNoeuds_TestOk : Messages.Mcp_SNoeuds_TestFailed, what, test.Message);
    }

    /// <summary>Optimizations of a node after a setting: wanted governor, banner to remove, script version; the read error if there is one.</summary>
    public static string NodeTuning(string what, NodeTuningDto node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return string.Format(C, Messages.Mcp_Op_Saved, what) + Environment.NewLine
                                                             + string.Format(C, Messages.Mcp_SNoeuds_Tuning, node.Label, node.WantedGovernor,
                                                                 NodeScriptVersion.Text(node.ScriptVersion))
                                                             + (node.Error is { Length: > 0 } error ? Environment.NewLine + error : "");
    }
}
