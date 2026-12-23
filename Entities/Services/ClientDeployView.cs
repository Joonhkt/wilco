using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>Tile of a list choice (size S, M, L…): large text, detail below, full tooltip.</summary>
/// <param name="Title">Main text ("M").</param>
/// <param name="Detail">Detail ("6 vCPU, 16 GB"), null if there is none.</param>
/// <param name="Tooltip">Full label ("Medium (6 vCPU, 16 GB)").</param>
public sealed record ClientChoiceTile(string Title, string? Detail, string Tooltip);

/// <summary>
///     Pure core of the visual plan of the New client wizard: collisions attached to each block of the plan (pool, VLAN, each VM,
///     Semaphore environment, registry record), collision count, icon of a VM according to its role, tiles for short lists.
/// </summary>
public static class ClientDeployView
{
    /// <summary>A list of 2 to this number of choices is shown as tiles rather than as a dropdown.</summary>
    public const int MaxTileChoices = 4;

    /// <summary>Length beyond which the value of a choice is no longer used as the large text (the label takes its place).</summary>
    public const int ShortValueLength = 3;

    private static readonly string[] _DatabaseWords = ["db", "sql", "maria", "postgres"];

    /// <summary>Pool collisions (pool already present).</summary>
    public static IReadOnlyList<ClientCollisionDto> Pool(ClientDeployPlanDto plan) => Of(plan, ClientCollisionKind.Pool);

    /// <summary>VLAN collisions (already given to another client).</summary>
    public static IReadOnlyList<ClientCollisionDto> Vlan(ClientDeployPlanDto plan) => Of(plan, ClientCollisionKind.Vlan);

    /// <summary>Semaphore environment collisions (same name already present).</summary>
    public static IReadOnlyList<ClientCollisionDto> Environment(ClientDeployPlanDto plan) => Of(plan, ClientCollisionKind.Environment);

    /// <summary>Registry record collisions (code already in the registry).</summary>
    public static IReadOnlyList<ClientCollisionDto> Registry(ClientDeployPlanDto plan) => Of(plan, ClientCollisionKind.Code);

    /// <summary>Collisions of a VM: its VMID or name already taken (attached by the name of the VM).</summary>
    public static IReadOnlyList<ClientCollisionDto> Vm(ClientDeployPlanDto plan, ClientDeployVmDto vm) =>
    [
        .. plan.Collisions.Where(c => (c.Kind is ClientCollisionKind.VmId or ClientCollisionKind.VmName)
                                      && string.Equals(c.Subject, vm.Name, StringComparison.OrdinalIgnoreCase))
    ];

    /// <summary>Collisions without a block to show them in (no free range left, VM not attached): shown under the plan.</summary>
    public static IReadOnlyList<ClientCollisionDto> Unplaced(ClientDeployPlanDto plan) =>
    [
        .. plan.Collisions.Where(c => c.Kind == ClientCollisionKind.NoSlot
                                      || ((c.Kind is ClientCollisionKind.VmId or ClientCollisionKind.VmName)
                                          && !plan.Vms.Any(v => string.Equals(c.Subject, v.Name, StringComparison.OrdinalIgnoreCase))))
    ];

    /// <summary>Collision count ("0 collisions", "1 collision", "3 collisions").</summary>
    public static string CollisionCount(int count) =>
        Words.Format(count, Messages.ClientDeployView_Collision, Messages.ClientDeployView_Collisions);

    /// <summary>Tooltip of a block: "free" if it has no collision, otherwise the collision messages.</summary>
    public static string Tooltip(IReadOnlyList<ClientCollisionDto> collisions, string free) =>
        collisions.Count == 0 ? free : string.Join(" ", collisions.Select(c => c.Message));

    /// <summary>Bootstrap icon of a VM according to its role and template: database, Windows server, otherwise a server.</summary>
    public static string RoleIcon(string role, string? template)
    {
        var text = role + " " + template;
        if (_DatabaseWords.Any(w => text.Contains(w, StringComparison.OrdinalIgnoreCase)))
            return "bi-database-fill";
        var windows = string.Equals(role.Trim(), "app", StringComparison.OrdinalIgnoreCase) || text.Contains("win", StringComparison.OrdinalIgnoreCase);
        return windows ? "bi-windows" : "bi-hdd-rack-fill";
    }

    /// <summary>Is the list shown as tiles (2 to <see cref="MaxTileChoices" /> choices)?</summary>
    public static bool UsesTiles(ClientOperationParameter parameter) =>
        parameter.Type == ClientParameterType.Choice && parameter.Choices.Count is >= 2 and <= MaxTileChoices;

    /// <summary>
    ///     Tile of a choice: a short value ("M") in large text, the content of the label's parentheses ("6 vCPU, 16 GB") as the detail; a
    ///     long value gives way to the label without its parentheses.
    /// </summary>
    public static ClientChoiceTile Tile(ClientParameterChoice choice)
    {
        var label = choice.Label.Trim();
        var value = choice.Value.Trim();
        var open = label.IndexOf('(', StringComparison.Ordinal);
        var close = label.LastIndexOf(')');
        var detail = open >= 0 && close > open ? label[(open + 1)..close].Trim() : null;
        var bare = open > 0 ? label[..open].Trim() : label;
        var shortValue = value.Length is > 0 and <= ShortValueLength && !string.Equals(value, bare, StringComparison.OrdinalIgnoreCase);
        var title = shortValue || bare.Length == 0 ? value : bare;
        if (detail is null && !string.Equals(title, bare, StringComparison.Ordinal))
            detail = bare;
        return new ClientChoiceTile(title, string.IsNullOrEmpty(detail) ? null : detail, label.Length > 0 ? label : value);
    }

    private static IReadOnlyList<ClientCollisionDto> Of(ClientDeployPlanDto plan, ClientCollisionKind kind) => [.. plan.Collisions.Where(c => c.Kind == kind)];
}
