namespace Wilco.Api.Services;

/// <summary>
///     File of an application template served to the VM through a single-use link (relayed by the interface, <c>/app-files/&lt;jeton&gt;</c>):
///     anonymous, the token in a header (never in the address, which would end up in a log); unknown, expired or already served token: 404, nothing else.
/// </summary>
internal static class AppFileEndpoint
{
    public const string Path = "/api/app-files";
    public const string Header = "X-Wilco-Link";

    public static async Task<IResult> ServeAsync(HttpContext http, AppTemplateService templates)
    {
        http.Response.Headers.CacheControl = "no-store";
        var file = await templates.OpenLinkAsync(http.Request.Headers[Header].ToString(), http.RequestAborted);
        return file is null ? Results.NotFound() : Results.File(file.Path, "application/octet-stream", file.FileName);
    }
}
