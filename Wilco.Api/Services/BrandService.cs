using System.Globalization;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;

namespace Wilco.Api.Services;

/// <summary>
///     Branding of the application: name and support link (catalog parameters), logo kept in the database (<c>brand_assets</c> table),
///     read by the interface before any sign-in (sign-in page, sidebar logo).
/// </summary>
public interface IBrandService
{
    /// <summary>Name, support link and logo stamp.</summary>
    Task<BrandDto> GetAsync(CancellationToken ct);

    /// <summary>Saved logo (content, type, stamp), or null: default logo.</summary>
    Task<BrandLogo?> LogoAsync(CancellationToken ct);

    /// <summary>Replaces the logo (checked: PNG or SVG without script, 1 MB at most), recorded in the audit like a parameter.</summary>
    Task<BrandDto> SetLogoAsync(byte[] content, AppUser user, CancellationToken ct);

    /// <summary>Removes the logo: back to the default logo.</summary>
    Task<BrandDto> RemoveLogoAsync(AppUser user, CancellationToken ct);

    /// <summary>Forgets the logo kept in memory (<c>brand_assets</c> table replaced by an import): it is read from the database again at the next call.</summary>
    void Forget();
}

/// <summary>Saved logo; <see cref="Stamp" /> changes on every upload.</summary>
public sealed record BrandLogo(byte[] Content, string ContentType, string Stamp);

internal sealed class BrandService(IDbContextFactory<WilcoDbContext> contexts, ISettingsService settings, IAuditService audit, TimeProvider time)
    : IBrandService, IDisposable
{
    /// <summary>Identifier of the logo row, and name of the "parameter" in the audit.</summary>
    internal const string LogoId = "logo";

    internal const string LogoAuditKey = "identite.logo";

    private readonly SemaphoreSlim _Load = new(1, 1);
    private volatile LogoCache? _Logo;

    public async Task<BrandDto> GetAsync(CancellationToken ct) => new()
    {
        Name = AppIdentity.Name,
        SupportUrl = settings.GetText(IdentitySettings.SupportUrl),
        LogoStamp = (await LogoAsync(ct))?.Stamp
    };

    public async Task<BrandLogo?> LogoAsync(CancellationToken ct)
    {
        if (_Logo is { } cached)
            return cached.Logo;
        await _Load.WaitAsync(ct);
        try
        {
            if (_Logo is { } loaded)
                return loaded.Logo;
            await using var db = await contexts.CreateDbContextAsync(ct);
            var row = await db.BrandAssets.AsNoTracking().FirstOrDefaultAsync(a => a.Id == LogoId, ct);
            var logo = row is null ? null : new BrandLogo(row.Content, row.ContentType, Stamp(row.UpdatedAt));
            _Logo = new LogoCache(logo);
            return logo;
        }
        finally
        {
            _Load.Release();
        }
    }

    public async Task<BrandDto> SetLogoAsync(byte[] content, AppUser user, CancellationToken ct)
    {
        var (type, error) = BrandRules.CheckLogo(content);
        if (error is not null)
            throw ApiException.Validation(error);
        // Under the loading lock: two uploads do not create two rows, and a load in progress does not put the old logo back in the cache.
        await _Load.WaitAsync(ct);
        try
        {
            await using var db = await contexts.CreateDbContextAsync(ct);
            var row = await db.BrandAssets.FirstOrDefaultAsync(a => a.Id == LogoId, ct);
            if (row is null)
            {
                row = new BrandAssetRow { Id = LogoId, ContentType = type!, Content = content };
                db.BrandAssets.Add(row);
            }
            else
            {
                row.ContentType = type!;
                row.Content = content;
            }

            row.UpdatedAt = time.GetUtcNow();
            row.UpdatedBy = user.Email;
            await db.SaveChangesAsync(ct);
            _Logo = null;
        }
        finally
        {
            _Load.Release();
        }

        await audit.LogAsync(user, AuditActions.SettingUpdate, AuditEntityTypes.Setting, LogoAuditKey, new AuditContext
        {
            EntityName = "Marque : logo",
            Detail = AuditDetail.Of(nameof(Messages.AuditText_Brand_Logo), type == BrandRules.SvgType ? "SVG" : "PNG", content.Length.ToString("N0", CultureInfo.InvariantCulture))
        });
        return await GetAsync(ct);
    }

    public void Forget() => _Logo = null;

    public async Task<BrandDto> RemoveLogoAsync(AppUser user, CancellationToken ct)
    {
        int removed;
        await _Load.WaitAsync(ct);
        try
        {
            await using var db = await contexts.CreateDbContextAsync(ct);
            removed = await db.BrandAssets.Where(a => a.Id == LogoId).ExecuteDeleteAsync(ct);
            _Logo = null;
        }
        finally
        {
            _Load.Release();
        }

        // Already the default logo: nothing recorded.
        if (removed > 0)
            await audit.LogAsync(user, AuditActions.SettingUpdate, AuditEntityTypes.Setting, LogoAuditKey,
                new AuditContext { EntityName = "Marque : logo", Detail = AuditDetail.Of(nameof(Messages.AuditText_Brand_LogoRemoved)) });
        return await GetAsync(ct);
    }

    public void Dispose() => _Load.Dispose();

    private static string Stamp(DateTimeOffset at) => at.UtcTicks.ToString("x", CultureInfo.InvariantCulture);

    private sealed record LogoCache(BrandLogo? Logo);
}
