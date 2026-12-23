using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Microsoft.Extensions.Options;
using Wilco.Api.Configuration;

namespace Wilco.Api.Services.PublicAddress;

/// <summary>
///     Application address, the only read for every {app} (email links, cards, tickets, OpenID and Entra ID return addresses,
///     MCP, Health): the setting in Settings › Security, otherwise the server's PUBLIC_URL variable.
/// </summary>
public interface IPublicAddress
{
    /// <summary>Address in effect, null if none.</summary>
    string? Url { get; }

    PublicAddressSource Source { get; }

    /// <summary>PUBLIC_URL variable of the server (fallback).</summary>
    string? EnvironmentUrl { get; }
}

internal sealed class PublicAddressReader(ISettingsService settings, IOptions<NotificationOptions> options) : IPublicAddress
{
    public string? Url => Current.Url;

    public PublicAddressSource Source => Current.Source;

    public string? EnvironmentUrl => TextRules.NullIfBlank(options.Value.PublicUrl);

    private (string? Url, PublicAddressSource Source) Current =>
        PublicAddressRules.Effective(settings.GetText(SecuritySettings.PublicAddress), options.Value.PublicUrl);
}
