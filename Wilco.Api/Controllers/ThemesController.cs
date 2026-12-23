using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Settings;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;
using static Entities.Localization.Text;

namespace Wilco.Api.Controllers;

/// <summary>
///     Themes of Settings › Interface: check, add, replace, delete and download a .zip, reserved to
///     administrators; an added theme is offered to everyone.
/// </summary>
[ApiController]
[Route("api/themes")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ManageThemes)]
[Function(Capabilities.SettingsManage)]
public sealed class ThemesController(IThemeService themes, IThemeFolderService folder, ISettingsService settings, ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>Folder where themes are dropped: its path, the last reading and its outcome (refusals and reasons included).</summary>
    /// <response code="200">State of the folder.</response>
    [HttpGet("folder")]
    [ProducesResponseType(typeof(ApiResponse<ThemeFolderStatusDto>), StatusCodes.Status200OK)]
    public ActionResult<ApiResponse<ThemeFolderStatusDto>> FolderAsync() => Ok(ApiResponse<ThemeFolderStatusDto>.Ok(folder.Status()));

    /// <summary>Reads the folder again now: each valid .zip is imported and offered to everyone; an already imported .zip is not imported again.</summary>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">State of the folder after the reading.</response>
    [HttpPost("folder/scan")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<ThemeFolderStatusDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ThemeFolderStatusDto>>> ScanFolderAsync(CancellationToken ct) =>
        Ok(ApiResponse<ThemeFolderStatusDto>.Ok(await folder.ScanAsync(ct)));

    /// <summary>Checks a .zip (body: the file, application/octet-stream) without saving anything.</summary>
    /// <param name="fileName">Name of the uploaded file.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Check lines, first error, previews.</response>
    [HttpPost("check")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<ThemeCheckDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ThemeCheckDto>>> CheckAsync([FromQuery] string fileName, CancellationToken ct) =>
        Ok(ApiResponse<ThemeCheckDto>.Ok(themes.Check(await BodyAsync(ct), fileName)));

    /// <summary>Adds a theme (body: the .zip), offered to everyone in My account.</summary>
    /// <param name="fileName">Name of the uploaded file.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Theme added.</response>
    /// <response code="400">Invalid .zip.</response>
    /// <response code="409">A theme with this name already exists.</response>
    [HttpPost]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<ThemeDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ThemeDto>>> AddAsync([FromQuery] string fileName, CancellationToken ct) =>
        Ok(ApiResponse<ThemeDto>.Ok(await themes.AddAsync(await BodyAsync(ct), fileName, users.Current, User.FindFirst("name")?.Value, ct)));

    /// <summary>Replaces the .zip of an added theme; the people who chose it keep it.</summary>
    /// <param name="id">Theme.</param>
    /// <param name="fileName">Name of the uploaded file.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Theme replaced.</response>
    /// <response code="400">Invalid .zip, or base theme.</response>
    /// <response code="404">Theme not found.</response>
    [HttpPut("{id}")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<ThemeDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ThemeDto>>> ReplaceAsync(string id, [FromQuery] string fileName, CancellationToken ct) =>
        Ok(ApiResponse<ThemeDto>.Ok(await themes.ReplaceAsync(id, await BodyAsync(ct), fileName, users.Current, User.FindFirst("name")?.Value, ct)));

    /// <summary>Deletes an added theme; whoever had chosen it goes back to the default theme.</summary>
    /// <param name="id">Theme.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Theme deleted.</response>
    /// <response code="409">It is the default theme.</response>
    [HttpDelete("{id}")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<bool>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<bool>>> DeleteAsync(string id, CancellationToken ct)
    {
        await themes.DeleteAsync(id, users.Current, ct);
        return Ok(ApiResponse<bool>.Ok(true));
    }

    /// <summary>.zip of a theme, the base theme included (content in base64).</summary>
    /// <param name="id">Theme.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">File.</response>
    [HttpGet("{id}/zip")]
    [ProducesResponseType(typeof(ApiResponse<ThemeFileDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ThemeFileDto>>> DownloadAsync(string id, CancellationToken ct)
    {
        var (zip, _) = await themes.DownloadAsync(id, ct);
        return Ok(ApiResponse<ThemeFileDto>.Ok(new ThemeFileDto { Content = zip, ContentType = "application/zip" }));
    }

    /// <summary>Request body, read up to one byte more than the allowed size (the check then says "too big").</summary>
    private async Task<byte[]> BodyAsync(CancellationToken ct)
    {
        var max = settings.GetInteger(SecuritySettings.ThemeMaxMegabytes) * 1024 * 1024;
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await Request.Body.ReadAsync(chunk, ct)) > 0)
        {
            buffer.Write(chunk, 0, read);
            if (buffer.Length > max)
                break;
        }

        return buffer.Length == 0 ? throw ApiException.Validation(Messages.Theme_Error_Empty) : buffer.ToArray();
    }
}

/// <summary>
///     Themes for everyone: the list (My account), the catalogue and the files served by the interface (login included, on
///     behalf of the interface), and each person's theme.
/// </summary>
[ApiController]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize]
[AnyAuthenticated]
public sealed class ThemeCatalogController(IThemeService themes, ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>Offered themes: the added ones then wilco, with their previews.</summary>
    /// <response code="200">Themes.</response>
    [HttpGet("api/themes")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<ThemeDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<ThemeDto>>>> ListAsync(CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<ThemeDto>>.Ok(await themes.ListAsync(ct)));

    /// <summary>Manifests, versions and default theme, for the stylesheet of each theme.</summary>
    /// <response code="200">Catalogue.</response>
    [HttpGet("api/themes/catalog")]
    [ProducesResponseType(typeof(ApiResponse<ThemeCatalogDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ThemeCatalogDto>>> CatalogAsync(CancellationToken ct) =>
        Ok(ApiResponse<ThemeCatalogDto>.Ok(await themes.CatalogAsync(ct)));

    /// <summary>File of a theme referenced by its manifest (logo, background).</summary>
    /// <param name="id">Theme.</param>
    /// <param name="path">Path of the file in the .zip.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">File.</response>
    /// <response code="404">File not found.</response>
    [HttpGet("api/themes/{id}/file")]
    [ProducesResponseType(typeof(ApiResponse<ThemeFileDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ThemeFileDto>>> FileAsync(string id, [FromQuery] string path, CancellationToken ct) =>
        Ok(ApiResponse<ThemeFileDto>.Ok(await themes.FileAsync(id, path, ct)
                                         ?? throw ApiException.NotFound(F(Messages.Theme_Error_NotFound, $"{id}/{path}"))));

    /// <summary>Theme of the person: their choice, the default, the one retained.</summary>
    /// <response code="200">Theme.</response>
    [HttpGet("api/me/theme")]
    [ProducesResponseType(typeof(ApiResponse<MyThemeDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<MyThemeDto>>> GetMineAsync(CancellationToken ct) =>
        Ok(ApiResponse<MyThemeDto>.Ok(await themes.GetMineAsync(users.Current, ct)));

    /// <summary>Chooses one's theme, on all one's devices; empty: the default theme.</summary>
    /// <response code="200">Theme saved.</response>
    /// <response code="404">Unknown theme.</response>
    [HttpPut("api/me/theme")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<MyThemeDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<MyThemeDto>>> SetMineAsync([FromBody] MyThemeRequest request, CancellationToken ct) =>
        Ok(ApiResponse<MyThemeDto>.Ok(await themes.SetMineAsync(users.Current, request.Theme, ct)));
}
