using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Entities.Validation;

/// <summary>
///     IPMI of a node (iDRAC, iLO, Redfish, IPMI), shared by the UI and the API (which always revalidates): type, readable address
///     (Redfish URL, or IPMI host), account, password (IPMI 2.0: 16 and 20 characters at most). A saved password only goes to
///     the saved type, address and account: changing them requires typing it again.
/// </summary>
public static class NodeHardwareValidator
{
    public const int AddressMax = FieldLimits.AddressMax;
    public const int UsernameMax = FieldLimits.UsernameMax;
    public const int PasswordMax = 256;

    /// <summary>Account and password of an IPMI 2.0 card (protocol limits).</summary>
    public const int IpmiUsernameMax = 16;

    public const int IpmiPasswordMax = 20;

    public static string? Validate(ManagementCardRequest request, ManagementCardDto? saved)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!Enum.IsDefined(request.Kind))
            return Messages.Validation_Hardware_Kind;
        var ipmi = request.Kind == ManagementCardKind.Ipmi;
        if (string.IsNullOrWhiteSpace(request.Address) || request.Address.Trim().Length > AddressMax || !NodeHardwareRules.AddressValid(request.Kind, request.Address))
            return ipmi ? Messages.Validation_Hardware_IpmiAddress : Messages.Validation_Hardware_Address;
        if (string.IsNullOrWhiteSpace(request.Username) || request.Username.Trim().Length > (ipmi ? IpmiUsernameMax : UsernameMax) || request.Username.Any(char.IsControl)
            || (ipmi && System.Text.Encoding.UTF8.GetByteCount(request.Username.Trim()) > IpmiUsernameMax))
            return ipmi ? Messages.Validation_Hardware_IpmiUsername : Messages.Validation_Hardware_Username;
        if (ipmi ? request.Password is { } secret && System.Text.Encoding.UTF8.GetByteCount(secret) > IpmiPasswordMax : (request.Password?.Length ?? 0) > PasswordMax)
            return ipmi ? Messages.Validation_Hardware_IpmiPassword : Messages.Validation_Hardware_Password;
        if (string.IsNullOrEmpty(request.Password))
        {
            if (saved is not { HasPassword: true })
                return ipmi ? Messages.Validation_Hardware_IpmiPassword : Messages.Validation_Hardware_Password;
            if (!KeepsDestination(saved, request))
                return Messages.Validation_Network_SecretNewDestination;
        }

        return null;
    }

    /// <summary>Does the input keep the destination of the saved password (protocol, address and account)?</summary>
    public static bool KeepsDestination(ManagementCardDto saved, ManagementCardRequest request)
    {
        ArgumentNullException.ThrowIfNull(saved);
        ArgumentNullException.ThrowIfNull(request);
        return NodeHardwareRules.DestinationOf(saved.Kind, saved.Address) is { } before
               && string.Equals(before, NodeHardwareRules.DestinationOf(request.Kind, request.Address), StringComparison.Ordinal)
               && string.Equals(saved.Username, request.Username.Trim(), StringComparison.Ordinal);
    }
}
