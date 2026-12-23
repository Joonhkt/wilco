namespace Entities.Models;

/// <summary>HA resource of a VM (GET /cluster/ha/resources): state, group, restart and relocation limits (null: not set).</summary>
public sealed record GuestHaFact(string? State, string? Group, int? MaxRestart, int? MaxRelocate);

/// <summary>HA affinity rule (GET /cluster/ha/rules, PVE 9): "node-affinity" (nodes) or "resource-affinity" (positive or negative).</summary>
public sealed record GuestHaRuleFact(string Name, string? Type, string? Resources, string? Nodes, int? Strict, bool Disabled, string? Affinity);

/// <summary>
///     Facts read for the lines added to the MCP page of a VM: the configuration as Proxmox gives it, the HA resource and the affinity rules
///     that mention the VM.
/// </summary>
/// <param name="IsLxc">Container: no QEMU-specific field.</param>
/// <param name="Sid">"vm:104" or "ct:200", as in the HA resources and rules.</param>
/// <param name="Config">Raw configuration (key → text).</param>
/// <param name="Ha">HA resource; null: the VM is not managed by HA (or unreadable, see <paramref name="HaReadable" />).</param>
/// <param name="HaReadable">False: the HA resources could not be read.</param>
/// <param name="Rules">Affinity rules of the cluster; null: unreadable (or no rules before PVE 9).</param>
public sealed record GuestSheetFacts(bool IsLxc, string Sid, IReadOnlyDictionary<string, string> Config, GuestHaFact? Ha, bool HaReadable,
    IReadOnlyList<GuestHaRuleFact>? Rules);
