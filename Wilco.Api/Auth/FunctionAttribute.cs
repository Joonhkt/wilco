namespace Wilco.Api.Auth;

/// <summary>Where the API checks the function of an action, in addition to the role set of its <c>[Authorize]</c>.</summary>
public enum FunctionCheck
{
    /// <summary>
    ///     The role derived from the function is enough to get in (<c>[Authorize]</c> set): the service then filters by scope what it
    ///     returns (lists), or checks on its own (lab, clients, grouped actions).
    /// </summary>
    Role,

    /// <summary>The function on "all" (PBS servers, which serve several datacenters).</summary>
    Everything,

    /// <summary>The function on the whole datacenter of the route (nodes, storages, reports, tools, Ceph).</summary>
    Datacenter,

    /// <summary>The function somewhere in the datacenter of the route: itself, one of its pools or one of its VMs (page, arming).</summary>
    InDatacenter,

    /// <summary>The function on the VM of the route: its datacenter, its pool or its VMID (the VM is read again to find its pool).</summary>
    Guest,

    /// <summary>
    ///     The function on the whole PBS server of the route ("all" or member server); with <see cref="FunctionAttribute.StoreRoute" />,
    ///     on the whole datastore of the route ("all", its server, or itself a member).
    /// </summary>
    Pbs,

    /// <summary>
    ///     The function somewhere in the PBS server of the route: itself, a member datastore, or a datastore of its datacenters;
    ///     with <see cref="FunctionAttribute.StoreRoute" />, somewhere in that datastore. The service then filters by namespace.
    /// </summary>
    InPbs,

    /// <summary>
    ///     The function given somewhere (list of PBS servers): "all", a member server or datastore, a datacenter; nowhere:
    ///     403 recorded (a raw claim that passes the role set is not enough). The service then filters the list.
    /// </summary>
    AnyPbs,

    /// <summary>
    ///     The function on the node of the route: "all", its whole datacenter, or the node as a member of an object group; never through a VM
    ///     or a pool. Node of an OSD (<see cref="FunctionAttribute.OsdRoute" />) not found: the whole datacenter, as before.
    /// </summary>
    Node
}

/// <summary>
///     Attaches a controller action (or a whole controller) to a function of the catalogue (<see cref="Entities.Services.FunctionCatalog" />)
///     and says where to check it (<see cref="FunctionFilter" />). Every API action carries one: a test checks it, and checks that
///     the role set of the action admits the role derived from its function.
/// </summary>
/// <param name="function">Identifier of the function (<see cref="Entities.Constants.Capabilities" />).</param>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class FunctionAttribute(string function) : Attribute
{
    public string Function { get; private set; } = function;

    public FunctionCheck Check { get; init; } = FunctionCheck.Role;

    /// <summary>Route parameter that carries the datacenter.</summary>
    public string DatacenterRoute { get; init; } = "datacenterId";

    /// <summary>Route parameter that carries the node (<see cref="FunctionCheck.Node" />).</summary>
    public string NodeRoute { get; init; } = "node";

    /// <summary>Route parameter that carries an OSD number: the node checked is the one that carries it (<see cref="FunctionCheck.Node" />).</summary>
    public string? OsdRoute { get; init; }

    /// <summary>Route parameter that carries the VMID.</summary>
    public string VmIdRoute { get; init; } = "vmId";

    /// <summary>Route parameter that carries the PBS server (<see cref="FunctionCheck.Pbs" />, <see cref="FunctionCheck.InPbs" />).</summary>
    public string PbsRoute { get; init; } = "id";

    /// <summary>Route parameter that carries the PBS datastore, or null: check at the server level.</summary>
    public string? StoreRoute { get; init; }

    /// <summary>
    ///     Reading also allowed to whoever reads the whole datacenter of the route ("See the infrastructure" on all or on this datacenter): it
    ///     shows nodes or storages, which this reader already sees (migration plan), but not a pool or VM scope without the function.
    /// </summary>
    public bool WholeDatacenterReaders { get; init; }

    /// <summary>
    ///     Another function that also opens the action, checked at the same place ("Restore" from PBS: "VM backups" or "VM
    ///     creation"); the service then decides what each one allows.
    /// </summary>
    public string? Or { get; init; }

    /// <summary>
    ///     Query parameter that picks the function checked, through the "value=function" pairs of <see cref="QueryFunctions" />:
    ///     "disk-storages?use=backups" asks for "Backups", not "Disk moves". Absent or unknown:
    ///     <see cref="Function" />.
    /// </summary>
    public string? Query { get; init; }

    /// <summary>"value=function" pairs of <see cref="Query" />.</summary>
    public string[] QueryFunctions { get; init; } = [];

    /// <summary>The attribute to check for this value of <see cref="Query" />: a copy with the function of the pair, otherwise itself.</summary>
    internal FunctionAttribute ForQuery(string? value)
    {
        var prefix = value + "=";
        if (value is null || QueryFunctions.FirstOrDefault(p => p.StartsWith(prefix, StringComparison.Ordinal)) is not { } pair)
            return this;
        var copy = (FunctionAttribute)MemberwiseClone();
        copy.Function = pair[prefix.Length..];
        return copy;
    }
}

/// <summary>
///     POST that changes nothing: it reruns readings (checks of the Health page). Its read function is enough; the coverage
///     test does not count it among the writes. Only to be used for an action with no effect at all on Proxmox or on the data.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class ReadOnlyActionAttribute : Attribute;

/// <summary>
///     Action that gives root inside the guest outside the "commands" domain (privileged Docker stack, "/" mounted): a key must carry the
///     right <see cref="Entities.Services.ApiTokenScopes.CommandsGrant" />, never inferred from "Write everything"
///     (<see cref="ApiTokenScopeMap.AllowsAction" />).
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class NeedsCommandsGrantAttribute : Attribute;

/// <summary>Action open to any signed-in person (their own account, their rights, the public settings): no function to check.</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class AnyAuthenticatedAttribute : Attribute;
