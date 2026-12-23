using Entities.Interfaces;

namespace Wilco.Services;

/// <summary>
///     Files of a theme (logo, backgrounds) served to the pages, sign-in included: only those cited by the manifest, already
///     checked when added; cached by the browser (the version is in the address); an SVG opened on its own cannot execute anything.
/// </summary>
internal static class ThemeFiles
{
    public static void MapThemeFiles(this WebApplication app) =>
        app.MapGet(ThemeCatalog.FilePath + "/{id}/{**path}", async (string id, string path, HttpContext context, ThemeCatalog catalog, CancellationToken ct) =>
        {
            if (!Entities.Services.ThemeTokens.IsId(id) || string.IsNullOrEmpty(path) || path.Length > 120)
                return Results.NotFound();
            var api = context.User.Identity?.IsAuthenticated == true ? context.RequestServices.GetService<IProxmoxApiClient>() : null;
            var file = await catalog.FileAsync(id, path, api, ct);
            if (file is null)
                return Results.NotFound();
            var headers = context.Response.Headers;
            headers.CacheControl = "public, max-age=31536000, immutable";
            headers.XContentTypeOptions = "nosniff";
            headers.ContentSecurityPolicy = "default-src 'none'; style-src 'unsafe-inline'; sandbox";
            return Results.File(file.Content, file.ContentType);
        }).AllowAnonymous();
}
