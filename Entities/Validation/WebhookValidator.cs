using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Entities.Validation;

/// <summary>
///     Outgoing webhook (Integrations), shared by the UI and the API (which always revalidates): name, format, http(s) address
///     mandatory at creation (empty afterwards: the saved one), token and branch in the address of a GitLab trigger.
/// </summary>
public static class WebhookValidator
{
    public const int NameMax = FieldLimits.NameMax;
    public const int UrlMax = 1000;
    public const int SecretMax = 500;

    public static string? Validate(WebhookRequest request, WebhookDto? saved)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.Name))
            return Messages.Validation_Webhook_Name;
        if (HiddenCharacters.In(request.Name))
            return Messages.Validation_Webhook_NameHidden;
        if (request.Name.Trim().Length > NameMax)
            return string.Format(CultureInfo.CurrentCulture, Messages.Validation_Network_TooLong, NameMax);
        if ((request.Url?.Trim().Length ?? 0) > UrlMax)
            return string.Format(CultureInfo.CurrentCulture, Messages.Validation_Network_TooLong, UrlMax);
        if ((request.Secret?.Length ?? 0) > SecretMax)
            return string.Format(CultureInfo.CurrentCulture, Messages.Validation_Network_TooLong, SecretMax);
        if (!Enum.IsDefined(request.Format))
            return Messages.Validation_Webhook_Format;

        var url = request.Url?.Trim() ?? "";
        if (url.Length == 0)
        {
            if (saved is null)
                return Messages.Validation_Webhook_Url;
            // The saved address is not read back: switching to the GitLab trigger requires typing it again (token and branch).
            return request.Format == WebhookFormat.GitLabTrigger && saved.Format != WebhookFormat.GitLabTrigger ? Messages.Validation_Webhook_GitLab : null;
        }

        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) || uri.Host.Length == 0)
            return Messages.Validation_Webhook_Url;
        if (OutboundAddressRules.IsForbiddenHost(uri.Host))
            return Messages.Validation_Webhook_Forbidden;
        return request.Format == WebhookFormat.GitLabTrigger && !(HasParameter(uri, "token") && HasParameter(uri, "ref")) ? Messages.Validation_Webhook_GitLab : null;
    }

    /// <summary>
    ///     The kept signing secret only goes to the saved address: another one (or a saved one that is not readable) asks to type the secret
    ///     again, or to remove it; null: nothing to ask. <paramref name="savedUrl" />: known by the API only.
    /// </summary>
    public static string? StoredSecretDestination(WebhookRequest request, string? savedUrl, bool hasSecret)
    {
        ArgumentNullException.ThrowIfNull(request);
        return hasSecret && !string.IsNullOrWhiteSpace(request.Url) && string.IsNullOrEmpty(request.Secret) && !request.ClearSecret
               && !string.Equals(request.Url.Trim(), savedUrl, StringComparison.Ordinal)
            ? Messages.Validation_Network_SecretNewDestination
            : null;
    }

    /// <summary>True if a webhook other than <paramref name="id" /> already has this name (case ignored): two identical badges in the notification rules.</summary>
    public static bool NameTaken(IEnumerable<WebhookDto> others, string? id, string name)
    {
        ArgumentNullException.ThrowIfNull(others);
        ArgumentNullException.ThrowIfNull(name);
        return others.Any(w => !string.Equals(w.Id, id, StringComparison.Ordinal) && string.Equals(w.Name.Trim(), name.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Parameter present and not empty in the query of the address ("?token=abc&amp;ref=main").</summary>
    public static bool HasParameter(Uri uri, string name)
    {
        ArgumentNullException.ThrowIfNull(uri);
        return uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.Split('=', 2))
            .Any(p => p.Length == 2 && string.Equals(Uri.UnescapeDataString(p[0]), name, StringComparison.Ordinal) && p[1].Length > 0);
    }
}
