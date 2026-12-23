using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     MCP tools "Writes: infrastructure": response texts (action done, object read again) and reading of text arguments
///     (nodes of an HA rule, datacenter options as JSON). Nothing is written here: the tools call the services of the screen.
/// </summary>
public static partial class InfraMcpRules
{
    private static readonly JsonSerializerOptions _OptionsJson = new(JsonSerializerDefaults.Web);

    /// <summary>Action done, then the object read again (one line per fact): "HA rule web: done." and the list returned by the screen.</summary>
    public static string Done(string what, string? after = null) =>
        string.Format(C, Messages.Mcp_Op_Saved, what) + (string.IsNullOrWhiteSpace(after) ? "" : Environment.NewLine + after);

    /// <summary>Scheduled backups read again after an action: one line per job.</summary>
    public static string BackupJobs(BackupJobsDto jobs, int limit)
    {
        ArgumentNullException.ThrowIfNull(jobs);
        return Lines(jobs.Jobs, Job, limit);
    }

    /// <summary>
    ///     Nodes of an HA rule written "pve1" or "pve1:2" (priority, 0 by default): the list of the screen; null and the readable refusal if a
    ///     node is unreadable.
    /// </summary>
    public static (IReadOnlyList<HaNodePriorityDto> Nodes, string? Error) HaNodes(IEnumerable<string>? nodes)
    {
        var list = new List<HaNodePriorityDto>();
        foreach (var raw in nodes ?? [])
        {
            var text = (raw ?? "").Trim();
            if (text.Length == 0)
                continue;
            var colon = text.LastIndexOf(':');
            var name = colon < 0 ? text : text[..colon].Trim();
            var priority = 0;
            if ((colon >= 0 && !int.TryParse(text[(colon + 1)..].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out priority)) || name.Length == 0
                || priority > 1000)
                return ([], string.Format(C, Messages.Mcp_EcrInfra_HaNodeInvalid, text));
            list.Add(new HaNodePriorityDto(name, priority));
        }

        return (list, null);
    }

    /// <summary>
    ///     Datacenter options to save: the current values, and on top of them the fields given as JSON (API names, in camelCase:
    ///     "migrationType", "bwMigration"…); an absent field keeps its value, like the screen window that shows everything. Null and the
    ///     readable refusal if the text is not a JSON object of these fields.
    /// </summary>
    public static (ClusterOptionsValues? Values, string? Error) MergeOptions(ClusterOptionsValues current, string? json)
    {
        ArgumentNullException.ThrowIfNull(current);
        try
        {
            if (JsonNode.Parse(json ?? "") is not JsonObject changes || changes.Count == 0)
                return (null, Messages.Mcp_EcrInfra_OptionsInvalid);
            var merged = JsonSerializer.SerializeToNode(current, _OptionsJson)!.AsObject();
            var known = merged.Select(p => p.Key).ToDictionary(k => k, StringComparer.OrdinalIgnoreCase);
            foreach (var (key, value) in changes.ToList())
            {
                if (!known.TryGetValue(key, out var name))
                    return (null, string.Format(C, Messages.Mcp_EcrInfra_OptionUnknown, key));
                merged[name] = value?.DeepClone();
            }

            return (merged.Deserialize<ClusterOptionsValues>(_OptionsJson), null);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
            return (null, Messages.Mcp_EcrInfra_OptionsInvalid);
        }
    }

    /// <summary>File name of an ISO volume ("local:iso/debian.iso" → "debian.iso").</summary>
    public static string IsoFile(string volId)
    {
        var text = (volId ?? "").Trim();
        var slash = text.LastIndexOf('/');
        var colon = text.LastIndexOf(':');
        return text[(Math.Max(slash, colon) + 1)..];
    }

    /// <summary>Name typed back for an infrastructure object (rule, job, pool, ISO): its exact name, or for an ISO its whole volume.</summary>
    public static bool ConfirmsObject(string? typed, params string?[] names) =>
        names.Any(n => !string.IsNullOrWhiteSpace(n) && ConfirmNameRules.Matches(typed, n));
}
