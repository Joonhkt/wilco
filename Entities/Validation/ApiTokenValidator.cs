using Entities.Services;
using System.Globalization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Validation;

/// <summary>Creation of a personal API token, shared by the UI and the API (which always revalidates).</summary>
public static class ApiTokenValidator
{
    public const int NameMaxLength = 64;

    public static string? Create(ApiTokenCreateRequest request, int days, long maxDays)
    {
        ArgumentNullException.ThrowIfNull(request);
        // Controls, writing direction and invisible space: the name reads as is in the administrators' list and in the audit. Joiners
        // (ZWJ of composed emojis, Persian ZWNJ) remain allowed.
        if (string.IsNullOrWhiteSpace(request.Name) || request.Name.Trim().Length > NameMaxLength || HiddenCharacters.In(request.Name))
            return Messages.Validation_ApiTokenName;
        if (days < 1 || days > maxDays)
            return string.Format(CultureInfo.CurrentCulture, Messages.Validation_ApiTokenDays, maxDays);
        return AllowedIps(request.AllowedIps);
    }

    /// <summary>Allowed addresses: IP addresses or comma-separated CIDR networks; empty, all.</summary>
    public static string? AllowedIps(string? list)
    {
        ApiTokenIps.Normalize(list, out var valid);
        return valid ? null : Messages.Validation_ApiTokenIps;
    }
}
