using System.Text.Json;

namespace Wilco.Api.Proxmox;

/// <summary>
///     Disarm HA before the full shutdown (no. 30, PVE 9.1: POST /cluster/ha/status/disarm-ha, then arm-ha), pure core. The state comes from
///     the "fencing" item of GET /cluster/ha/status/current ("armed-state": armed, standby, disarming, disarmed); absent: Proxmox too
///     old, the shutdown keeps waiting for the HA agents to be idle.
/// </summary>
internal static class HaFencingRules
{
    public const string Armed = "armed";
    public const string Disarmed = "disarmed";

    /// <summary>HA arming state; null: no "fencing" item (PVE before 9.1) or unreadable answer.</summary>
    public static string? ArmedState(JsonElement status) =>
        PveJson.Objects(status).Where(i => NodeParsers.Text(i, "type") == "fencing").Select(i => NodeParsers.Text(i, "armed-state")).FirstOrDefault(s => s is { Length: > 0 });

    /// <summary>At least one HA resource ("service" item): without it, nothing to disarm.</summary>
    public static bool HasResources(JsonElement status) => PveJson.Objects(status).Any(i => NodeParsers.Text(i, "type") == "service");

    /// <summary>
    ///     Disarm only if the quorum is not at risk: quorate and all nodes online. Otherwise false (the action is refused and reported,
    ///     the shutdown keeps the classic wait for the HA agents).
    /// </summary>
    public static bool MayDisarm(bool? quorate, int online, int total) => quorate == true && total > 0 && online == total;

    /// <summary>Disarming is offered in the full shutdown: HA armed (PVE 9.1+) with at least one resource.</summary>
    /// <summary>
    ///     Rearming after the shutdown: true = arm-ha to write (disarmed or in progress), false = already rearmed; null = unreadable state, never
    ///     taken for "armed" (the intent stays recorded, HA is never silently left disarmed).
    /// </summary>
    public static bool? ArmNeeded(string? state) => state switch { null => null, Disarmed or "disarming" => true, _ => false };

    /// <summary>Wait for rearming: only a state read as "armed" ends it (unreadable = keep waiting).</summary>
    public static bool BackArmed(string? state) => state == Armed;

    public static bool Offered(JsonElement status) => ArmedState(status) == Armed && HasResources(status);

    /// <summary>
    ///     HA resources ("vm:101") of a node whose watchdog is held (GET cluster/ha/status/manager_status); null: not held, a node that loses the
    ///     cluster is not restarted. As pve-ha-manager does: held while the local agent is "active" or "lost_agent_lock", whatever its resources
    ///     (stopped ones too, for about ten minutes after the last one left); at rest or in maintenance, as long as a resource runs there or comes.
    /// </summary>
    public static IReadOnlyList<string>? Watched(JsonElement status, string node)
    {
        var agent = Child(Child(status, "lrm_status"), node);
        var services = Child(Child(status, "manager_status"), "service_status");
        var here = services.ValueKind != JsonValueKind.Object
            ? []
            : services.EnumerateObject().Where(s => NodeParsers.Text(s.Value, "node") == node || NodeParsers.Text(s.Value, "target") == node).ToList();
        var held = NodeParsers.Text(agent, "state") switch
        {
            "active" or "lost_agent_lock" => true,
            "wait_for_agent_lock" when NodeParsers.Text(agent, "mode") == "disarm" => false,
            _ => here.Any(s => NodeParsers.Text(s.Value, "state") is not ("stopped" or "freeze" or "error" or "request_start"))
        };
        return held ? [.. here.Select(s => s.Name).Order(StringComparer.Ordinal)] : null;
    }

    private static JsonElement Child(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var child) ? child : default;
}
