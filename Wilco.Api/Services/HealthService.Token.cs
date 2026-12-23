using System.Globalization;
using System.Text.Json;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Services;

/// <summary>"API token" check: the token of a datacenter expires soon.</summary>
internal sealed partial class HealthService
{
    /// <summary>
    ///     Reads the token expiry (GET /access/users/{utilisateur}/token/{nom}): item "Token expires in less than N days"
    ///     ("sante.jeton-expiration"). No expiry: nothing. Refused reading (a token often lacks the User.Modify right) or
    ///     unexpected identifier: "unknown", without error or item.
    /// </summary>
    private async Task CheckTokenExpiryAsync(ProxmoxClient reader, DatacenterRecord dc, AddFinding add, CancellationToken ct)
    {
        if (TokenExpiryRules.Parse(dc.TokenId) is not { } token)
            return;
        JsonElement data;
        try
        {
            data = await reader.GetAsync<JsonElement>($"access/users/{Uri.EscapeDataString(token.User)}/token/{Uri.EscapeDataString(token.Name)}", ct: ct);
        }
        catch (ApiException ex)
        {
            logger.LogInformation("Expiration du jeton de {Datacenter} illisible pour la Santé : {Message}", dc.Name, ex.Message);
            return;
        }

        var now = time.GetUtcNow();
        var days = (int)settings.GetInteger(HealthSettings.TokenExpiryDays);
        if (TokenExpiryRules.Expiry(data) is { } expiry && TokenExpiryRules.Soon(expiry, now, days))
            AddAll(add, () => [TokenExpiryFinding(dc, expiry, now)]);
    }

    /// <summary>"Token expires soon" item of a datacenter (pure core): critical if it has already expired, warning otherwise; leads to the
    /// datacenter page.</summary>
    internal static HealthFindingDto TokenExpiryFinding(DatacenterRecord dc, DateTimeOffset expiry, DateTimeOffset now, TimeZoneInfo? zone = null)
    {
        // Local calendar days: 22:00 for 08:00 tomorrow = tomorrow (not "today"), 1.5 days = 2 calendar days, never "1 days".
        zone ??= TimeZoneInfo.Local;
        var left = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(expiry, zone).DateTime).DayNumber - DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime).DayNumber;
        return new HealthFindingDto
        {
            Severity = expiry <= now ? HealthSeverity.Critical : HealthSeverity.Warning,
            Check = HealthCheckIds.TokenExpiry,
            Category = Messages.Sante_Category_Datacenter,
            // Expired (time passed), "today", "tomorrow", otherwise the number of days (at least 2).
            Title = expiry <= now
                ? string.Format(CultureInfo.CurrentCulture, Messages.Sante_TokenExpired, dc.TokenId, dc.Name)
                : left < 1
                    ? string.Format(CultureInfo.CurrentCulture, Messages.Sante_TokenExpiryToday, dc.TokenId, dc.Name)
                    : left == 1
                        ? string.Format(CultureInfo.CurrentCulture, Messages.Sante_TokenExpiryTomorrow, dc.TokenId, dc.Name)
                        : string.Format(CultureInfo.CurrentCulture, Messages.Sante_TokenExpiry, dc.TokenId, dc.Name, left),
            Detail = Messages.Sante_TokenExpiryDetail,
            DatacenterName = dc.Name,
            Link = dc.Kind == EndpointKind.Pbs ? AppLinks.Pbs(dc.Id) : AppLinks.Datacenter(dc.Id)
        };
    }
}
