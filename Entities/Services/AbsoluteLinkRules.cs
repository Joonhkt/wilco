namespace Entities.Services;

/// <summary>
///     Pure core: absolute link of an outgoing message (mail, card, webhook). Shared by the sending (API) and by the "What is sent" preview
///     (interface), so that the example shows the link the message really carries.
/// </summary>
public static class AbsoluteLinkRules
{
    /// <summary>
    ///     Absolute link to the object: an http(s) URL as is, an application path ("/lab/…") resolved against its public
    ///     address, otherwise null (no link in the message, never an invented address).
    /// </summary>
    public static string? Absolute(string? publicUrl, string? link)
    {
        if (string.IsNullOrWhiteSpace(link))
            return null;
        var value = link.Trim();
        if (Uri.TryCreate(value, UriKind.Absolute, out var absolute) && absolute.Scheme is "http" or "https")
            return absolute.ToString();
        if (!value.StartsWith('/') || value.StartsWith("//", StringComparison.Ordinal) || string.IsNullOrWhiteSpace(publicUrl))
            return null;
        var root = publicUrl.Trim().TrimEnd('/');
        return Uri.TryCreate(root, UriKind.Absolute, out var rootUri) && rootUri.Scheme is "http" or "https" ? root + value : null;
    }
}
