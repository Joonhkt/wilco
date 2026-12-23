using Entities.Localization;
using Entities.Services;
using Microsoft.AspNetCore.Localization;

namespace Wilco.Services;

/// <summary>
///     Interface language: /langue/{code} sets the culture cookie then returns to the page; the culture of a circuit is fixed when
///     it opens, hence this trip through a full page (choice in My account, or language found again by LanguageSync).
/// </summary>
internal static class LanguageCookie
{
    internal const string Path = "/langue";

    /// <summary>Address that switches the interface to this language then returns to the given page (local address only).</summary>
    internal static string Url(string language, string returnUrl) =>
        $"{Path}/{Languages.Effective(language, null)}?retour={Uri.EscapeDataString(LocalLoginRules.SafeReturnUrl(returnUrl))}";

    /// <summary>Value of the culture cookie for this language (date and number culture included).</summary>
    internal static string Value(string language)
    {
        var culture = Languages.CultureOf(language);
        return CookieRequestCultureProvider.MakeCookieValue(new RequestCulture(culture, culture));
    }

    public static void MapLanguageCookie(this WebApplication app) =>
        app.MapGet(Path + "/{language}", (string language, string? retour, HttpContext context) =>
        {
            context.Response.Cookies.Append(CookieRequestCultureProvider.DefaultCookieName, Value(language), new CookieOptions
            {
                Expires = (context.RequestServices.GetService<TimeProvider>() ?? TimeProvider.System).GetUtcNow().AddYears(1), HttpOnly = true, Secure = context.Request.IsHttps, SameSite = SameSiteMode.Lax, IsEssential = true
            });
            return Results.LocalRedirect(LocalLoginRules.SafeReturnUrl(retour));
        });
}
