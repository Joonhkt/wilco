using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Entities.Validation;

/// <summary>
///     Network report: access of a firewall (entered on the card of its gateway) and UniFi controller, shared by the UI and the API (which
///     always revalidates). A saved secret only goes to the saved address: changing the address requires typing it again. Like the
///     reverse proxy: never the loopback or a metadata service (<see cref="OutboundAddressRules" />), except in demo
///     (<c>allowLocalHosts</c>, decided by the API: fake local appliances).
/// </summary>
public static class NetworkAccessValidator
{
    public const int AddressMax = FieldLimits.AddressMax;
    public const int UsernameMax = FieldLimits.UsernameMax;
    public const int SecretMax = FieldLimits.SecretMax;
    public const int SiteMax = 64;

    public static string? Firewall(NetworkFirewallRequest request, NetworkFirewallDto? saved, bool allowLocalHosts = false)
    {
        if (string.IsNullOrWhiteSpace(request.Name))
            return Messages.Validation_Network_FirewallName;
        if (request.Name.Trim().Length > NetworkValidator.NameMax)
            return TooLong(NetworkValidator.NameMax);
        if (HiddenCharacters.NameError(request.Name) is { } hidden)
            return hidden;
        if (NetworkValidator.Ip(request.GatewayIp) is { } ip)
            return ip;
        if (!Enum.IsDefined(request.Kind) || !Enum.IsDefined(request.Mode))
            return Messages.Validation_Network_FirewallKind;
        // Stormshield is only read through its API; strongSwan only through SSH.
        if ((request.Kind == FirewallKind.Stormshield && request.Mode != FirewallAccessMode.Api) || (request.Kind == FirewallKind.StrongSwan && request.Mode != FirewallAccessMode.Ssh))
            return Messages.Validation_Network_FirewallMode;
        if (string.IsNullOrWhiteSpace(request.Address))
            return Messages.Validation_Network_FirewallAddress;
        if (request.Address.Trim().Length > AddressMax || (request.Username?.Trim().Length ?? 0) > UsernameMax || (request.Secret?.Length ?? 0) > SecretMax)
            return TooLong(AddressMax);
        if (request.Mode == FirewallAccessMode.Api)
        {
            if (!IsHttpUrl(request.Address))
                return Messages.Validation_Network_FirewallUrl;
            if (!allowLocalHosts && IsForbiddenUrl(request.Address))
                return Messages.Validation_Webhook_Forbidden;
            if (request.Kind == FirewallKind.Stormshield && string.IsNullOrWhiteSpace(request.Username))
                return Messages.Validation_Network_FirewallUser;
            if (string.IsNullOrEmpty(request.Secret) && saved is not { HasSecret: true })
                return request.Kind == FirewallKind.Stormshield ? Messages.Validation_Network_FirewallPassword : Messages.Validation_Network_FirewallKey;
            if (string.IsNullOrEmpty(request.Secret) && saved is not null && !KeepsDestination(saved, request))
                return Messages.Validation_Network_SecretNewDestination;
            return null;
        }

        if (request.Address.Contains("://", StringComparison.Ordinal) || request.Address.Trim().Contains(' ', StringComparison.Ordinal))
            return Messages.Validation_Network_FirewallHost;
        if (!allowLocalHosts && OutboundAddressRules.IsForbiddenHost(request.Address))
            return Messages.Validation_Webhook_Forbidden;
        if (string.IsNullOrWhiteSpace(request.Username) || !RegexPatterns.SshUser().IsMatch(request.Username.Trim()))
            return Messages.Validation_Network_FirewallSshUser;
        return request.Port is null or (>= 1 and <= 65535) ? null : Messages.Validation_Network_FirewallPort;
    }

    /// <summary>Does the input keep the destination of the saved secret (type, mode, address, certificate verification)?</summary>
    public static bool KeepsDestination(NetworkFirewallDto saved, NetworkFirewallRequest request) =>
        saved.Kind == request.Kind && saved.Mode == request.Mode && SameUrl(saved.Address, request.Address) && saved.SkipTlsVerification == request.SkipTlsVerification;

    public static string? Unifi(NetworkUnifiRequest request, NetworkUnifiControllerDto? saved, bool allowLocalHosts = false)
    {
        if (string.IsNullOrWhiteSpace(request.Name))
            return Messages.Validation_Network_UnifiName;
        if (request.Name.Trim().Length > NetworkValidator.NameMax)
            return TooLong(NetworkValidator.NameMax);
        if (HiddenCharacters.NameError(request.Name) is { } hidden)
            return hidden;
        if (!IsHttpUrl(request.Url) || request.Url.Trim().Length > AddressMax)
            return Messages.Validation_Network_UnifiUrl;
        if (!allowLocalHosts && IsForbiddenUrl(request.Url))
            return Messages.Validation_Webhook_Forbidden;
        if (string.IsNullOrWhiteSpace(request.Site) || request.Site.Trim().Length > SiteMax || !RegexPatterns.UnifiSite().IsMatch(request.Site.Trim()))
            return Messages.Validation_Network_UnifiSite;
        if ((request.ApiKey?.Length ?? 0) > SecretMax)
            return TooLong(SecretMax);
        if (string.IsNullOrEmpty(request.ApiKey) && saved is not { HasApiKey: true })
            return Messages.Validation_Network_UnifiKey;
        return string.IsNullOrEmpty(request.ApiKey) && saved is not null
                                                     && (!SameUrl(saved.Url, request.Url) || saved.SkipTlsVerification != request.SkipTlsVerification)
            ? Messages.Validation_Network_SecretNewDestination
            : null;
    }

    private static bool IsHttpUrl(string? url) =>
        Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp) && uri.Host.Length > 0;

    private static bool IsForbiddenUrl(string url) => OutboundAddressRules.IsForbiddenHost(new Uri(url.Trim()).Host);

    private static bool SameUrl(string a, string b) =>
        string.Equals(a.Trim().TrimEnd('/'), b.Trim().TrimEnd('/'), StringComparison.OrdinalIgnoreCase);

    private static string TooLong(int max) => string.Format(CultureInfo.CurrentCulture, Messages.Validation_Network_TooLong, max);
}
