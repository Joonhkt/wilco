using System.Globalization;
using System.Text.Json;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Services;

/// <summary>Where the Helper-Scripts catalog comes from: the configured address (real), or the fake Proxmox (demo and tests).</summary>
internal interface IHelperScriptSource
{
    /// <summary>One page of the catalog (1: the first), as raw JSON; a reading error comes up.</summary>
    Task<string> PageAsync(int page, CancellationToken ct);
}

/// <summary>community-scripts catalog read at the configured address (Settings), response bounded like any outgoing call.</summary>
internal sealed class HttpHelperScriptSource(IHttpClientFactory http, ISettingsService settings) : IHelperScriptSource
{
    public const string ClientName = "helper-scripts";

    public async Task<string> PageAsync(int page, CancellationToken ct)
    {
        using var client = http.CreateClient(ClientName);
        return await client.GetStringAsync(HelperScriptRules.PageUrl(settings.GetText(HelperScriptsSettings.Source), page), ct);
    }
}

/// <summary>Demo and tests (Wilco:SimulatedNodeShell): the catalog played by the fake Proxmox of the first datacenter (fake-helper-scripts).</summary>
internal sealed class SimulatedHelperScriptSource(IDatacenterRepository datacenters, IProxmoxClientFactory clients) : IHelperScriptSource
{
    public async Task<string> PageAsync(int page, CancellationToken ct)
    {
        var all = await datacenters.GetAllAsync(ct);
        var datacenter = all.Count > 0 ? all[0] : throw ApiException.NotFound("aucun datacenter : catalogue de démo indisponible");
        var data = await clients.CreateReader(datacenter).GetAsync<JsonElement>("fake-helper-scripts",
            new Dictionary<string, string?> { ["page"] = page.ToString(CultureInfo.InvariantCulture), ["perPage"] = HelperScriptRules.PageSize.ToString(CultureInfo.InvariantCulture) }, ct);
        return data.GetRawText();
    }
}

/// <summary>
///     Helper-Scripts catalog kept in the database: read again in the background (at startup if missing, then each night at the set time), never
///     when the dialog opens; a failed reading keeps the previous one.
/// </summary>
internal sealed class HelperScriptCatalogService(
    IDbContextFactory<WilcoDbContext> contexts,
    IHelperScriptSource source,
    ISettingsService settings,
    TimeProvider time,
    ILogger<HelperScriptCatalogService> logger)
{
    private static readonly JsonSerializerOptions _Json = new(JsonSerializerDefaults.Web);
    private HelperScriptCatalogDto? _Cache;

    /// <summary>Kept catalog (empty if it has never been read).</summary>
    public async Task<HelperScriptCatalogDto> GetAsync(CancellationToken ct)
    {
        if (_Cache is { } cached)
            return cached;
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await db.HelperScriptCatalog.AsNoTracking().FirstOrDefaultAsync(ct);
        var catalog = row is null
            ? new HelperScriptCatalogDto()
            : new HelperScriptCatalogDto { Scripts = JsonSerializer.Deserialize<List<HelperScriptDto>>(row.ScriptsJson, _Json) ?? [], ReadAt = row.ReadAt };
        if (row is not null)
            _Cache = catalog;
        return catalog;
    }

    /// <summary>Reads all the pages again (bounded) and keeps the catalog if it is not empty; false: reading failed, the old one stays.</summary>
    public async Task<bool> RefreshAsync(CancellationToken ct)
    {
        var scripts = new List<HelperScriptDto>();
        var maxPages = (int)Math.Max(1, settings.GetInteger(HelperScriptsSettings.MaxPages));
        try
        {
            for (var page = 1; page <= maxPages; page++)
            {
                var read = HelperScriptRules.ParsePage(await source.PageAsync(page, ct));
                scripts.AddRange(read.Scripts);
                if (page >= read.TotalPages)
                    break;
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or ApiException or TaskCanceledException or JsonException or InvalidOperationException or UriFormatException or NotSupportedException && !ct.IsCancellationRequested)
        {
            logger.LogWarning("Catalogue Helper-Scripts illisible : {Message}", ex.Message);
            return false;
        }

        if (scripts.Count == 0)
        {
            if ((await GetAsync(ct)).ReadAt is null)
                logger.LogWarning("Catalogue Helper-Scripts sans aucun script, et aucun gardé : rien à proposer");
            else
                logger.LogWarning("Catalogue Helper-Scripts sans aucun script : le précédent est gardé");
            return false;
        }

        var merged = HelperScriptRules.Merge(scripts);
        var now = time.GetUtcNow();
        await using (var db = await contexts.CreateDbContextAsync(ct))
        {
            var row = await db.HelperScriptCatalog.FirstOrDefaultAsync(ct);
            if (row is null)
                db.HelperScriptCatalog.Add(row = new HelperScriptCatalogRow());
            row.ReadAt = now;
            row.Source = settings.GetText(HelperScriptsSettings.Source);
            row.ScriptsJson = JsonSerializer.Serialize(merged, _Json);
            await db.SaveChangesAsync(ct);
        }

        _Cache = new HelperScriptCatalogDto { Scripts = merged, ReadAt = now };
        logger.LogInformation("Catalogue Helper-Scripts relu : {Count} scripts LXC", merged.Count);
        return true;
    }
}

/// <summary>Reread of the catalog: at startup if missing, more than a day old or without the categories, then each night; after a failure, at
/// the configured retry.</summary>
internal sealed class HelperScriptScheduler(HelperScriptCatalogService catalog, ISettingsService settings, TimeProvider time, ILogger<HelperScriptScheduler> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();
        var ok = true;
        try
        {
            var current = await catalog.GetAsync(stoppingToken);
            // Catalog kept from before the categories: read again right away, so that the cards do not show the usage in English.
            if (current.ReadAt is not { } readAt || time.GetUtcNow() - readAt > TimeSpan.FromDays(1) || current.Scripts.Any(s => s.Category.Length == 0))
                ok = await catalog.RefreshAsync(stoppingToken);
        }
        catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Catalogue Helper-Scripts non relu au démarrage");
            ok = false;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            var now = time.GetUtcNow();
            var next = ok
                ? HelperScriptRules.NextRun(now, (int)settings.GetInteger(HelperScriptsSettings.Hour), TimeZoneInfo.Local)
                : now + TimeSpan.FromMinutes(Math.Max(1, settings.GetInteger(HelperScriptsSettings.RetryMinutes)));
            try
            {
                await Task.Delay(next - now, time, stoppingToken);
                ok = await catalog.RefreshAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Catalogue Helper-Scripts non relu");
                ok = false;
            }
        }
    }
}
