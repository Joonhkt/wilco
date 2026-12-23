using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Entities.Validation;

/// <summary>Validations of the Proxmox coverage actions (shared by front end and API; the API always revalidates).</summary>
public static partial class ProxmoxValidator
{
    /// <summary>Timeout and forced stop of a "Shut down": bounds of the timeout, and only for "Shut down"; null if they are valid.</summary>
    public static string? Shutdown(PowerAction action, ShutdownOptions? options) => ShutdownRules.Refusal(action, options);

    /// <summary>
    ///     Modified card: bridge, VLAN, model (VM), unicast MAC address (VM), rate, MTU (1, or from 576 to 65,520); first error message
    ///     or null. The bridge cannot be empty.
    /// </summary>
    public static string? UpdateNetwork(UpdateNetworkRequest request, GuestType type)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!RegexPatterns.Bridge().IsMatch(request.Bridge ?? ""))
            return Messages.Validation_Bridge;
        if (VlanTag(request.VlanTag) is { } vlanError)
            return vlanError;
        if (type == GuestType.Qemu && !string.IsNullOrEmpty(request.Model) && !NicEditRules.Models.Contains(request.Model, StringComparer.Ordinal))
            return Messages.Validation_NetModel;
        if (!string.IsNullOrEmpty(request.Mac) && (type != GuestType.Qemu || !NicEditRules.IsUnicastMac(request.Mac)))
            return Messages.Validation_NetMac;
        if (request.RateMbps is { } rate and (< 1 or > NicEditRules.MaxRateMbps))
            return string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Validation_NetRate, NicEditRules.MaxRateMbps);
        return request.Mtu is { } mtu and not 1 && mtu is < NicEditRules.MinMtu or > NicEditRules.MaxMtu
            ? string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Validation_NetMtu, NicEditRules.MinMtu, NicEditRules.MaxMtu)
            : null;
    }

    /// <summary>Options of a container: swap, DNS, domain, IPv6, features, console; first error message or null.</summary>
    public static string? ContainerOptions(UpdateContainerOptionsRequest request) => ContainerOptionsRules.Refusal(request);

    /// <summary>New mount point: storage, size, path (not a system folder, not already mounted, not a bind); first error message or null.</summary>
    public static string? MountPoint(AddMountPointRequest request, IEnumerable<string?> usedPaths) => MountPointRules.Refusal(request, usedPaths);
}
