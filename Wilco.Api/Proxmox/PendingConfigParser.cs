using System.Text.Json;
using Entities.Models;

namespace Wilco.Api.Proxmox;

/// <summary>
///     Reading of GET /nodes/{node}/{qemu|lxc}/{vmid}/pending: an array of { key, value?, pending?, delete? } (text or number values,
///     delete at 1 or 2 for a pending deletion). What counts as a change: <see cref="Entities.Services.PendingConfigRules" />.
/// </summary>
internal static class PendingConfigParser
{
    public static IReadOnlyList<PendingConfigItem> Parse(JsonElement data)
    {
        if (data.ValueKind != JsonValueKind.Array)
            return [];
        var items = new List<PendingConfigItem>();
        foreach (var row in data.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Object || !row.TryGetProperty("key", out var key) || PveJson.Text(key) is not { Length: > 0 } name)
                continue;
            string? Read(string property) => row.TryGetProperty(property, out var value) ? PveJson.Text(value) : null;
            var delete = Read("delete") is { } flag && flag is not ("0" or "false" or "");
            items.Add(new PendingConfigItem(name, Read("value"), Read("pending"), delete));
        }

        return items;
    }
}
