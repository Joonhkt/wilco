using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>VMs and storages a limited account sees in a tool (null: everything, nothing changes).</summary>
internal sealed record ToolGuestPerimeter(Func<GuestSummary, bool> Guest, Func<string, bool> Storage)
{
    public static bool Keeps(ToolGuestPerimeter? perimeter, GuestSummary guest) => perimeter is null || perimeter.Guest(guest);
}

/// <summary>
///     Tools of an account limited to pools or VMs (<see cref="ToolPerimeterRules" />): preview of the "VM object" tools reduced to
///     its VMs, launch checked again VM by VM (a VM from elsewhere answers like a nonexistent VM). Whoever reads (preview) or has "Tools"
///     (launch) on the whole datacenter: unchanged.
/// </summary>
internal sealed partial class ToolsService
{
    /// <summary>Scope of the preview; null: the caller reads the whole datacenter. Infrastructure tool or action held nowhere: 403, as before.</summary>
    private ToolGuestPerimeter? PreviewPerimeter(DatacenterRecord datacenter, string tool)
    {
        var read = access.Scope(Capabilities.Infrastructure);
        if (!ToolPerimeterRules.Limited(read, datacenter.Id))
            return null;
        if (!ToolPerimeterRules.Opens(tool, access.Scope, datacenter.Id))
            throw Denied(Capabilities.Infrastructure, datacenter);
        var function = ToolPerimeterRules.GuestFunction(tool)!;
        return Perimeter(datacenter.Id, read, [access.Scope(function)], function);
    }

    /// <summary>
    ///     Launch by someone without "Tools" on the whole datacenter: "VM object" tool, each ticked VM visible (otherwise 404, like a
    ///     nonexistent VM) and the action's function on it (otherwise 403 naming it), target storage within their groups.
    /// </summary>
    private async Task EnsureLaunchPerimeterAsync(DatacenterRecord datacenter, string tool, ToolApplyRequest request, IReadOnlySet<int> selected,
        CancellationToken ct)
    {
        if (!ToolPerimeterRules.Limited(access.Scope(Capabilities.Tools), datacenter.Id))
            return;
        // Whoever reads the whole datacenter without "Tools": refused as before; only a limited account goes through its VMs.
        var read = access.Scope(Capabilities.Infrastructure);
        if (!ToolPerimeterRules.Limited(read, datacenter.Id) || !ToolPerimeterRules.Opens(tool, access.Scope, datacenter.Id))
            throw Denied(Capabilities.Tools, datacenter);

        var functions = ToolPerimeterRules.LaunchFunctions(tool, request.Option);
        var byId = (await inventory.GetGuestsAsync(datacenter, ct)).ToDictionary(g => g.VmId);
        foreach (var vmId in selected.Order())
        {
            if (!byId.TryGetValue(vmId, out var guest) || !read.CoversGuest(datacenter.Id, vmId, guest.Pool))
                throw ApiException.NotFound(F(Messages.Error_Guest_NotFound, vmId, datacenter.Name));
            if (functions.FirstOrDefault(f => !access.Scope(f).CoversGuest(datacenter.Id, vmId, guest.Pool)) is { } missing)
                throw ApiException.Forbidden(F(Messages.Roles_Error_FunctionDenied, FunctionCatalog.Find(missing)?.Label ?? missing,
                    F(Messages.Roles_Scope_Guest, $"{guest.Name} ({vmId})")));
        }

        if (tool == ToolIds.DiskMove && !string.IsNullOrWhiteSpace(request.Choice)
                                     && !ResourceScopeRules.CoversStorage(access.Scope(Capabilities.VmDisks), datacenter.Id, request.Choice))
            throw ApiException.Forbidden(F(Messages.ResourceScope_StorageRefused, request.Choice.Trim()));
    }

    private static ToolGuestPerimeter Perimeter(string datacenterId, AccessScope read, IReadOnlyList<AccessScope> gestures, string function) =>
        new(g => ToolPerimeterRules.Covers(read, gestures, datacenterId, g.VmId, g.Pool),
            storage => function != Capabilities.VmDisks || ResourceScopeRules.CoversStorage(gestures[0], datacenterId, storage));

    /// <summary>Refusal of the function on the whole datacenter: the same text as the previous entry check (nothing new is said).</summary>
    private static ApiException Denied(string function, DatacenterRecord datacenter) =>
        ApiException.Forbidden(F(Messages.Roles_Error_FunctionDenied, FunctionCatalog.Find(function)?.Label ?? function,
            F(Messages.Roles_Scope_Datacenter, datacenter.Name)));
}
