using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Entities.Validation;

/// <summary>Network report: devices, tunnels and VLANs entered by hand, shared by the UI and the API (which always revalidates).</summary>
public static class NetworkValidator
{
    public const int NameMax = FieldLimits.NameMax;
    public const int DescriptionMax = 200;
    public const int EndpointMax = 100;
    public const int NetworksMax = 500;
    public const int NotesMax = 300;
    public const int VlanNameMax = 32;

    public static string? Device(NetworkDeviceRequest request) =>
        Required(request.Name, NameMax, Messages.Validation_Network_DeviceName)
        ?? Ip(request.Ip)
        ?? (Enum.IsDefined(request.Role) ? null : Messages.Validation_Network_Role)
        ?? Optional(request.Description, DescriptionMax);

    public static string? Ip(string? ip) => NetworkAddress.Ip(ip) is null ? Messages.Validation_Network_Ip : null;

    public static string? Tunnel(NetworkTunnelRequest request) =>
        Required(request.Name, NameMax, Messages.Validation_Network_TunnelName)
        ?? Required(request.EndpointA, EndpointMax, Messages.Validation_Network_Endpoint)
        ?? Required(request.EndpointB, EndpointMax, Messages.Validation_Network_Endpoint)
        ?? Networks(request.NetworksA)
        ?? Networks(request.NetworksB)
        ?? Optional(request.Notes, NotesMax);

    /// <summary>Networks on one side of a tunnel: at least one, each in CIDR (or a single address).</summary>
    public static string? Networks(string? text)
    {
        var networks = NetworkAddress.Split(text);
        if (networks.Count == 0)
            return Messages.Validation_Network_NetworksRequired;
        if (networks.FirstOrDefault(n => !NetworkAddress.TryParse(n, out _, out _)) is { } wrong)
            return string.Format(CultureInfo.CurrentCulture, Messages.Validation_Network_Network, wrong);
        return string.Join(", ", networks).Length > NetworksMax ? string.Format(CultureInfo.CurrentCulture, Messages.Validation_Network_TooLong, NetworksMax) : null;
    }

    public static string? Vlan(int tag, NetworkVlanRequest request) =>
        (tag is >= 1 and <= 4094 ? null : Messages.Validation_Network_VlanTag)
        ?? Optional(request.Name, VlanNameMax)
        ?? (string.IsNullOrEmpty(request.Color) || RegexPatterns.HexColor().IsMatch(request.Color) ? null : Messages.Validation_Network_Color);

    private static string? Required(string? value, int max, string missing) =>
        string.IsNullOrWhiteSpace(value) ? missing : Optional(value, max);

    private static string? Optional(string? value, int max) =>
        (value?.Trim().Length ?? 0) > max ? string.Format(CultureInfo.CurrentCulture, Messages.Validation_Network_TooLong, max) : null;
}
