using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Entities.Validation;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.LinkedModules;
using Wilco.Api.Services.PublicAddress;
using Wilco.Connecteur.Ssh;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>Add, edit, remove a site of a reverse proxy from wilco: what the dialog offers, the preview, then the write.</summary>
public interface IReverseProxyWriteService
{
    /// <summary>Entry points, certificates, middlewares of the proxy, wilco's address and, for "Edit", the site as written.</summary>
    Task<ReverseProxyEditOptionsDto> OptionsAsync(string proxyId, string? site, AppUser user, CancellationToken ct);

    /// <summary>
    ///     After "Connect", once an order of wilco has worked: does the key of the write account, or of the read account of a HAProxy, refuse any
    ///     other order? Null, or what is wrong.
    /// </summary>
    Task<string?> CheckKeyAsync(string proxyId, bool write, AppUser user, CancellationToken ct);

    /// <summary>Reads the file touched and returns its changed lines, without writing anything; the returned identifier applies it as is (10 min).</summary>
    Task<ReverseProxySitePreviewDto> PreviewAsync(string proxyId, ReverseProxySiteRequest request, string? pageHost, AppUser user, CancellationToken ct);

    /// <summary>Preview of a bulk action on ticked wilco sites: remove, or change their target (same IP:port for all).</summary>
    Task<ReverseProxySitePreviewDto> PreviewBatchAsync(string proxyId, ReverseProxySiteBatchRequest request, string? pageHost, AppUser user, CancellationToken ct);

    /// <summary>Applies a preview: armed on production, name typed for wilco's address, file unchanged since the preview; audited.</summary>
    Task<ReverseProxySiteResultDto> ApplyAsync(string proxyId, ReverseProxySiteApplyRequest request, AppUser user, CancellationToken ct);

    /// <summary>
    ///     Is the pending preview that of this action on this site (a single site)? MCP: a previewId of another tool ("remove" preview
    ///     applied by add_proxy_site) passed without the typed name and under an arming approval that named another action.
    /// </summary>
    bool IsPreviewOf(string proxyId, string? previewId, AppUser user, ReverseProxySiteRequest request);

    /// <summary>
    ///     Names of the site of a pending preview (a single site), as read on the proxy; empty otherwise. MCP "remove": the name copied is one
    ///     of them (after "Edit", the first name is no longer that of the site's key).
    /// </summary>
    IReadOnlyList<string> PreviewNames(string proxyId, string? previewId, AppUser user);
}

/// <summary>
///     Write of a site on Traefik (a "wilco-&lt;site&gt;.yml" file in the directory of the "file" provider, router awaited then
///     rolled back if refused) or HAProxy (marked blocks of haproxy.cfg, haproxy -c before any reload, old file put back in
///     case of failure), over SSH with wilco's key on the set write account and only the catalogue of <see cref="ReverseProxyEditRules" />.
///     A hand-written site is never touched; wilco's address requires its typed name; each write is armed (production) and
///     audited, success as well as failure (nos. 4451 to 4453).
/// </summary>
internal sealed partial class ReverseProxyWriteService(
    IReverseProxyStore store,
    IReverseProxyService proxies,
    IReverseProxyShell shell,
    ProxyModules modules,
    NetworkApplianceHttp http,
    NodeSshService ssh,
    ISettingsService settings,
    IPublicAddressService publicAddress,
    IArmingService arming,
    IDatacenterRepository datacenters,
    IAuditService audit,
    TimeProvider time,
    IHttpContextAccessor requests,
    ILogger<ReverseProxyWriteService> logger) : IReverseProxyWriteService
{
    private static readonly TimeSpan PreviewLife = TimeSpan.FromMinutes(10);

    private readonly ConcurrentDictionary<string, Pending> _Previews = new(StringComparer.Ordinal);

    /// <summary>
    ///     One write at a time per proxy: two previews of the same haproxy.cfg applied together both passed the "file
    ///     unchanged" check, the second overwrote the first one's new version (lost, and reported as refused although it was in place).
    /// </summary>
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _Writing = new(StringComparer.Ordinal);

    /// <summary>
    ///     A touched site: its key, its action, its names, the new target (audit, message, name to type); <paramref name="Claims" />: the
    ///     requested names (add, edit), checked again on apply.
    /// </summary>
    private sealed record SiteRef(string Site, ReverseProxySiteChange Change, IReadOnlyList<string> Hosts, string? Target, IReadOnlyList<string>? Claims = null);

    /// <summary>A file to write and its fingerprint at preview time; the sites it carries (HAProxy: all those of a bulk action).</summary>
    private sealed record Item(ReverseProxyWritePlan Plan, string BeforeHash, IReadOnlyList<SiteRef> Sites);

    /// <summary>A pending preview: who, which proxy, the files and their sites, the name to type; <paramref name="Orders" />: the whole of it, for a proxy that its
    /// module writes. Empty: the client of the core.</summary>
    private sealed record Pending(string UserId, string ProxyId, IReadOnlyList<Item> Items, string? ConfirmName, DateTimeOffset Until, IReadOnlyList<ModuleOrder> Orders);

    private TimeSpan Timeout => TimeSpan.FromSeconds(Math.Max(3, settings.GetInteger(ReverseProxySettings.TimeoutSeconds)));

    private TimeSpan ApplyWait => TimeSpan.FromSeconds(Math.Max(5, settings.GetInteger(ReverseProxySettings.ApplyWaitSeconds)));

    /// <summary>
    ///     SSH refused before the write (dialog, preview): account refusing the key, proxy unreachable, host key changed, command refused
    ///     (sudo); told as is, not "internal error" (Traefik is read through its API: the first SSH is that of the dialog).
    /// </summary>
    private async Task<T> OverSshAsync<T>(string proxyId, Func<Task<T>> run, Func<string, bool, T> refused, CancellationToken ct)
    {
        try
        {
            return await run();
        }
        catch (Exception ex) when (ex is ReverseProxyAccessDeniedException or NodeShellHostKeyException or ReverseProxyCommandException or NodeShellUnreachableException)
        {
            var proxy = (await TargetAsync(proxyId, ct)).Proxy;
            return refused(ex switch
            {
                ReverseProxyAccessDeniedException => F(Messages.Proxy_WriteAccessDenied, proxy.Name, settings.GetText(ReverseProxySettings.WriteUser).Trim()),
                NodeShellHostKeyException key => F(Messages.Proxy_HostKeyChanged, proxy.Name, proxy.HostKey, key.Seen),
                _ => F(Messages.Error_ProxySite_Write, proxy.Name, ex.Message)
            }, ex is ReverseProxyAccessDeniedException or ReverseProxyCommandException);
        }
    }

    public Task<ReverseProxyEditOptionsDto> OptionsAsync(string proxyId, string? site, AppUser user, CancellationToken ct) =>
        OverSshAsync(proxyId, () => ReadOptionsAsync(proxyId, site, user, ct), (why, account) => new ReverseProxyEditOptionsDto { WhyNot = why, OfferAccountInstall = account }, ct);

    public Task<ReverseProxySitePreviewDto> PreviewAsync(string proxyId, ReverseProxySiteRequest request, string? pageHost, AppUser user, CancellationToken ct) =>
        OverSshAsync(proxyId, () => PreviewOneAsync(proxyId, request, pageHost, user, ct), (why, _) => throw ApiException.InvalidState(why), ct);

    public Task<ReverseProxySitePreviewDto> PreviewBatchAsync(string proxyId, ReverseProxySiteBatchRequest request, string? pageHost, AppUser user, CancellationToken ct) =>
        OverSshAsync(proxyId, () => PreviewManyAsync(proxyId, request, pageHost, user, ct), (why, _) => throw ApiException.InvalidState(why), ct);

    public Task<string?> CheckKeyAsync(string proxyId, bool write, AppUser user, CancellationToken ct) =>
        OverSshAsync(proxyId, async () =>
        {
            var target = await TargetAsync(proxyId, ct);
            var writer = await WriterAsync(target, user, ct, write ? null : (target.Proxy.Username ?? ReverseProxySites.DefaultUser).Trim());
            return await writer.IsKeyLimitedAsync(write, ct) ? null : Messages.ProxyAgent_KeyNotLimited;
        }, (why, _) => why, ct);

    private async Task<ReverseProxyEditOptionsDto> ReadOptionsAsync(string proxyId, string? site, AppUser user, CancellationToken ct)
    {
        var (target, reading) = await ProxyAsync(proxyId, ct);
        var wilcoHost = await WilcoHostAsync(ct);
        var place = await modules.PlaceOfAsync(user, target.Proxy, RecordUse.Change, ct);
        if (WhyNot(target, reading, place) is { } why)
            return new ReverseProxyEditOptionsDto { WhyNot = why, WilcoHost = wilcoHost };
        if (place is not null)
            return await ModuleOptionsAsync(target.Proxy, place, site, wilcoHost, user, ct);
        var writer = await WriterAsync(target, user, ct);
        if (target.Proxy.Kind == ReverseProxyKind.HaProxy)
        {
            await writer.HaproxyReadyAsync(running: false, ct);
            var config = await writer.ReadAsync(ConfigPath(target.Proxy), ct) ?? "";
            var frontends = ReverseProxyEditRules.HaproxyFrontends(config);
            return new ReverseProxyEditOptionsDto
            {
                Writable = true, WilcoHost = wilcoHost, EntryPoints = [.. frontends.OrderBy(f => f.Tls ? 0 : 1).Select(f => f.Name)],
                Current = site is null ? null : ReverseProxyEditRules.ParseHaproxy(config, site)
            };
        }

        var (entryPoints, resolvers, middlewares) = ReverseProxyEditRules.TraefikOptions(
            await TraefikGetAsync(target, "/api/http/routers?per_page=1000", ct), await TraefikGetAsync(target, "/api/entrypoints", ct),
            await TraefikGetAsync(target, "/api/http/middlewares?per_page=1000", ct));
        var directory = await TraefikDirectoryAsync(target, writer, ct);
        return new ReverseProxyEditOptionsDto
        {
            Writable = true, WilcoHost = wilcoHost, EntryPoints = entryPoints, Resolvers = resolvers, Middlewares = middlewares,
            Current = site is null || !ReverseProxySiteValidator.IsSiteKey(site)
                ? null
                : ReverseProxyEditRules.ParseTraefik(site, await writer.ReadAsync(ReverseProxyEditRules.TraefikFile(directory, site), ct))
        };
    }

    private async Task<ReverseProxySitePreviewDto> PreviewOneAsync(string proxyId, ReverseProxySiteRequest request, string? pageHost, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var (target, reading) = await ProxyAsync(proxyId, ct);
        var place = await modules.PlaceOfAsync(user, target.Proxy, RecordUse.Change, ct);
        if (WhyNot(target, reading, place) is { } why)
            throw ApiException.InvalidState(why);
        if (ReverseProxySiteValidator.Validate(request, target.Proxy.Kind) is { } error)
            throw ApiException.Validation(error);
        var hosts = ReverseProxySiteValidator.Hosts(request.Hosts);
        var site = request.Change == ReverseProxySiteChange.Add ? ReverseProxyEditRules.SiteKey(hosts[0]) : request.Site!;
        var owned = Owned(reading);
        if (request.Change != ReverseProxySiteChange.Add && !owned.Contains(site))
            throw ApiException.Forbidden(Messages.Error_ProxySite_NotWilco);
        if (request.Change == ReverseProxySiteChange.Add && owned.Contains(site))
            throw ApiException.Conflict(F(Messages.Error_ProxySite_Exists, target.Proxy.Name));
        // A name already served by another site (hand-written or by wilco): two routers for one name, refused.
        foreach (var line in ReverseProxyView.Rows(reading).Where(l => request.Change != ReverseProxySiteChange.Remove && l.WilcoSite != site))
        {
            if (hosts.Contains(line.Host, StringComparer.OrdinalIgnoreCase))
                throw ApiException.Conflict(F(Messages.Error_ProxySite_HostTaken, line.Host, line.Application));
        }

        IReadOnlyList<string> siteHosts = request.Change switch
        {
            ReverseProxySiteChange.Add => hosts, ReverseProxySiteChange.Remove => [.. CurrentHosts(reading, site)], _ => [.. hosts, .. CurrentHosts(reading, site)]
        };
        var touched = new SiteRef(site, request.Change, siteHosts.Count > 0 ? siteHosts : [site], request.Change == ReverseProxySiteChange.Remove ? null : request.Target,
            request.Change == ReverseProxySiteChange.Remove ? null : hosts);
        if (place is not null)
            return await PreviewOneByModuleAsync(target, place, request, hosts, touched, pageHost, user, ct);
        var writer = await WriterAsync(target, user, ct);
        var plan = target.Proxy.Kind == ReverseProxyKind.HaProxy
            ? await HaproxyPlanAsync(target, writer, request, site, ct)
            : await TraefikPlanAsync(target, writer, request, site, ct);
        return await KeepAsync(target, user, [new Item(plan, Hash(plan.Before), [touched])], pageHost, ct);
    }

    private async Task<ReverseProxySitePreviewDto> PreviewManyAsync(string proxyId, ReverseProxySiteBatchRequest request, string? pageHost, AppUser user,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var (target, reading) = await ProxyAsync(proxyId, ct);
        var place = await modules.PlaceOfAsync(user, target.Proxy, RecordUse.Change, ct);
        if (WhyNot(target, reading, place) is { } why)
            throw ApiException.InvalidState(why);
        if (ReverseProxySiteValidator.ValidateBatch(request) is { } error)
            throw ApiException.Validation(error);
        var owned = Owned(reading);
        var sites = request.Sites.Distinct(StringComparer.Ordinal).ToList();
        if (sites.FirstOrDefault(s => !owned.Contains(s)) is not null)
            throw ApiException.Forbidden(Messages.Error_ProxySite_NotWilco);
        if (place is not null)
        {
            return await PreviewManyByModuleAsync(target, place, request,
            [
                .. sites.Select(s => new SiteRef(s, request.Change, [.. CurrentHosts(reading, s).DefaultIfEmpty(s)], request.Change == ReverseProxySiteChange.Remove ? null : request.Target))
            ], pageHost, user, ct);
        }

        var writer = await WriterAsync(target, user, ct);
        var items = new List<Item>();
        if (target.Proxy.Kind == ReverseProxyKind.HaProxy)
        {
            // A single file: all sites in a single new version, verified and reloaded once (all or nothing).
            var path = ConfigPath(target.Proxy);
            await writer.HaproxyReadyAsync(running: true, ct);
            var config = await writer.ReadAsync(path, ct) ?? throw ApiException.InvalidState(F(Messages.Proxy_FileDenied, target.Proxy.Name, path, target.Proxy.Username ?? ""));
            var after = config;
            var refs = new List<SiteRef>();
            foreach (var site in sites)
            {
                if (!ReverseProxyEditRules.HaproxyIntact(after, site))
                    throw ApiException.InvalidState(F(Messages.Error_ProxySite_Markers, path, site));
                var current = ReverseProxyEditRules.ParseHaproxy(after, site) ?? throw ApiException.Forbidden(Messages.Error_ProxySite_NotWilco);
                after = request.Change == ReverseProxySiteChange.Remove
                    ? ReverseProxyEditRules.HaproxyWithout(after, site)
                    : ReverseProxyEditRules.HaproxyWith(after, site, current with { Target = request.Target!.Trim(), TargetHttps = request.TargetHttps })
                      ?? throw ApiException.Validation(F(Messages.Error_ProxySite_NoFrontend, current.EntryPoint));
                refs.Add(new SiteRef(site, request.Change, current.Hosts, request.Change == ReverseProxySiteChange.Remove ? null : request.Target));
            }

            items.Add(new Item(new ReverseProxyWritePlan(ReverseProxyKind.HaProxy, sites[0], path, config, after, null), Hash(config), refs));
        }
        else
        {
            // One file per site: each with its own write, its awaited router, its rollback.
            var directory = await TraefikDirectoryAsync(target, writer, ct);
            foreach (var site in sites)
            {
                var file = ReverseProxyEditRules.TraefikFile(directory, site);
                var before = await writer.ReadAsync(file, ct);
                var current = ReverseProxyEditRules.ParseTraefik(site, before) ?? throw ApiException.Forbidden(Messages.Error_ProxySite_NotWilco);
                var after = request.Change == ReverseProxySiteChange.Remove
                    ? null
                    : ReverseProxyEditRules.TraefikContent(site, current with { Target = request.Target!.Trim(), TargetHttps = request.TargetHttps });
                items.Add(new Item(new ReverseProxyWritePlan(ReverseProxyKind.Traefik, site, file, before, after, directory), Hash(before),
                    [new SiteRef(site, request.Change, current.Hosts, request.Change == ReverseProxySiteChange.Remove ? null : request.Target)]));
            }
        }

        return await KeepAsync(target, user, items, pageHost, ct);
    }

    /// <summary>Keeps the preview (10 min) and returns it: one file per entry, the name to type if a site serves wilco;
    /// <paramref name="orders" />: those of its module, and the files that they touch.</summary>
    private async Task<ReverseProxySitePreviewDto> KeepAsync(ReverseProxyTarget target, AppUser user, IReadOnlyList<Item> items, string? pageHost, CancellationToken ct,
        IReadOnlyList<ModuleOrder>? orders = null, IReadOnlyList<ReverseProxySiteFileDto>? files = null)
    {
        // The address of the request (as seen by the API, trusted proxy headers included) counts too: without it, the guard depended on the
        // pageHost sent by the page alone (absent over MCP or through the API) when the public address is not set.
        var wilcoHosts = new[] { await WilcoHostAsync(ct), ReverseProxyEditRules.HostOf("https://" + pageHost), ReverseProxyEditRules.HostOf("https://" + requests.HttpContext?.Request.Host.Host) }
            .OfType<string>().Distinct(StringComparer.Ordinal).ToList();
        var confirm = wilcoHosts.FirstOrDefault(w => items.SelectMany(i => i.Sites).Any(s => ReverseProxyEditRules.ServesWilco(s.Hosts, w)));
        var id = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        Prune();
        _Previews[id] = new Pending(user.ArmingId, target.Proxy.Id, items, confirm, time.GetUtcNow() + PreviewLife, orders ?? []);
        return new ReverseProxySitePreviewDto
        {
            PreviewId = id, ConfirmName = confirm, Sites = [.. items.SelectMany(i => i.Sites).Select(s => s.Hosts[0])],
            Files = files ??
            [
                .. items.Select(i => new ReverseProxySiteFileDto
                {
                    File = i.Plan.File, NewFile = i.Plan.Before is null && target.Proxy.Kind == ReverseProxyKind.Traefik, RemovedFile = i.Plan.After is null,
                    Lines = ReverseProxyEditRules.Preview(i.Plan.Before ?? "", i.Plan.After ?? "")
                })
            ]
        };
    }

    public async Task<ReverseProxySiteResultDto> ApplyAsync(string proxyId, ReverseProxySiteApplyRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!_Previews.TryGetValue(request.PreviewId ?? "", out var pending) || pending.ProxyId != proxyId || pending.UserId != user.ArmingId
            || pending.Until < time.GetUtcNow())
            throw ApiException.InvalidState(Messages.Error_ProxySite_PreviewExpired);
        var target = await TargetAsync(proxyId, ct);
        // An order of a module: its arming, or its signature, is asked when it leaves.
        var isOrder = pending.Orders.Count > 0;
        if (!isOrder && !await arming.IsArmedOnProductionAsync(datacenters, user.ArmingId, ct))
        {
            await AuditAllAsync(user, target, pending.Items, false, Messages.Error_ProxySite_Unarmed);
            throw ApiException.Locked(Messages.Error_ProxySite_Unarmed, target.Proxy.Name);
        }

        if (pending.ConfirmName is { } name && !string.Equals(request.ConfirmName?.Trim(), name, StringComparison.OrdinalIgnoreCase))
            throw ApiException.Validation(F(Messages.Error_ProxySite_ConfirmName, name));
        if (!isOrder && !_Previews.TryRemove(new KeyValuePair<string, Pending>(request.PreviewId!, pending)))
            throw ApiException.InvalidState(Messages.Error_ProxySite_PreviewExpired);

        // The preview is taken: the rest goes to completion even if the page closes (otherwise a file stayed without check or audit).
        var writing = _Writing.GetOrAdd(proxyId, _ => new SemaphoreSlim(1, 1));
        await writing.WaitAsync(CancellationToken.None);
        var isHeld = false;
        try
        {
            if (isOrder && !_Previews.ContainsKey(request.PreviewId!))
                throw ApiException.InvalidState(Messages.Error_ProxySite_PreviewExpired);
            return await WriteAsync(target, pending, user);
        }
        catch (ApiException ex) when (isOrder && IsHeld(ex))
        {
            isHeld = true;
            throw;
        }
        finally
        {
            // Held, it is there for the same request, once signed or armed.
            if (isOrder && !isHeld)
                _Previews.TryRemove(request.PreviewId!, out _);
            writing.Release();
        }
    }

    public bool IsPreviewOf(string proxyId, string? previewId, AppUser user, ReverseProxySiteRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!_Previews.TryGetValue(previewId?.Trim() ?? "", out var pending) || pending.ProxyId != proxyId || pending.UserId != user.ArmingId)
            return false;
        var site = request.Change == ReverseProxySiteChange.Add
            ? ReverseProxySiteValidator.Hosts(request.Hosts) is [var first, ..] ? ReverseProxyEditRules.SiteKey(first) : null
            : request.Site;
        return pending.Items is [{ Sites: [var only] }] && only.Change == request.Change && only.Site == site;
    }

    public IReadOnlyList<string> PreviewNames(string proxyId, string? previewId, AppUser user) =>
        _Previews.TryGetValue(previewId?.Trim() ?? "", out var pending) && pending.ProxyId == proxyId && pending.UserId == user.ArmingId
                                                                       && pending.Items is [{ Sites: [var only] }]
            ? only.Hosts
            : [];

    /// <summary>"File unchanged" check then write of each file of the preview, audited; under the proxy's lock.</summary>
    private async Task<ReverseProxySiteResultDto> WriteAsync(ReverseProxyTarget target, Pending pending, AppUser user)
    {
        var ct = CancellationToken.None;
        var proxyId = target.Proxy.Id;
        var outcomes = new List<(Item Item, ReverseProxyWriteOutcome Outcome)>();
        // Taken back from its module since the preview: nothing of it can be applied by the client of the core.
        if (pending.Orders.Count > 0 && await modules.PlaceOfAsync(user, target.Proxy, RecordUse.Change, ct) is null)
            throw ApiException.InvalidState(Messages.Error_ProxySite_PreviewExpired);
        try
        {
            // A requested name served since the preview (Traefik: another file, from another tab, from MCP or by hand): two routers for
            // one name, which the preview refuses; read again under the proxy's lock.
            var reading = await proxies.ReadNowAsync(proxyId, ct);
            if (reading.State == ReverseProxyReadState.Read)
            {
                var rows = ReverseProxyView.Rows(reading);
                foreach (var site in pending.Items.SelectMany(i => i.Sites).Where(s => s.Claims is not null))
                {
                    if (rows.FirstOrDefault(l => l.WilcoSite != site.Site && site.Claims!.Contains(l.Host, StringComparer.OrdinalIgnoreCase)) is not { } taken)
                        continue;
                    var message = F(Messages.Error_ProxySite_HostTaken, taken.Host, taken.Application);
                    await AuditAllAsync(user, target, pending.Items, false, message);
                    throw ApiException.Conflict(message);
                }
            }

            if (pending.Orders.Count > 0)
                await OrderItemsAsync(target, pending, user, outcomes, ct);
            else
                await WriteItemsAsync(target, pending, user, outcomes, ct);
        }
        // Whatever breaks once a file is written: the files already done are audited and the page read again.
        catch (Exception ex) when (ex is not ApiException || outcomes.Count > 0)
        {
            var message = F(Messages.Error_ProxySite_Write, target.Proxy.Name, ex is NodeShellHostKeyException key ? key.Seen : ex.Message);
            await AuditAllAsync(user, target, pending.Items.Skip(outcomes.Count).ToList(), false, message);
            foreach (var (item, outcome) in outcomes)
                await AuditAllAsync(user, target, [item], outcome.Applied, outcome.Applied ? null : outcome.Reason);
            await RefreshAsync(proxyId, ct);
            throw ApiException.BadRequest(message);
        }

        await RefreshAsync(proxyId, ct);
        var lines = new List<string>();
        foreach (var (item, outcome) in outcomes)
        {
            var line = Line(target, item, outcome);
            lines.Add(line);
            await AuditAllAsync(user, target, [item], outcome.Applied, outcome.Applied ? null : line);
        }

        var applied = outcomes.All(o => o.Outcome.Applied);
        return new ReverseProxySiteResultDto
        {
            Applied = applied, RolledBack = outcomes.Any(o => o.Outcome.RolledBack), Message = lines.Count == 1 ? lines[0] : F(Words.Of(outcomes.Count(o => o.Outcome.Applied), Messages.ProxySite_Batch_One, Messages.ProxySite_Batch_Many), outcomes.Count(o => o.Outcome.Applied), outcomes.Count),
            Details = lines.Count == 1 ? [] : lines
        };
    }

    /// <summary>Writes the files, one after the other.</summary>
    private async Task WriteItemsAsync(ReverseProxyTarget target, Pending pending, AppUser user, List<(Item Item, ReverseProxyWriteOutcome Outcome)> outcomes, CancellationToken ct)
    {
        var writer = await WriterAsync(target, user, ct);
        if (target.Proxy.Kind == ReverseProxyKind.HaProxy)
            await writer.HaproxyReadyAsync(running: true, ct);
        // A file has moved since the preview (a hand, another tab): nothing is written, the preview must be redone.
        foreach (var item in pending.Items)
        {
            if (Hash(await writer.ReadAsync(item.Plan.File, ct)) == item.BeforeHash)
                continue;
            await AuditAllAsync(user, target, pending.Items, false, Messages.Error_ProxySite_Changed);
            throw ApiException.Conflict(Messages.Error_ProxySite_Changed);
        }

        // The wait for another write and the reads may have lasted: the arming may have ended, or been taken back, since the request.
        if (!await arming.IsArmedOnProductionAsync(datacenters, user.ArmingId, ct))
        {
            await AuditAllAsync(user, target, pending.Items, false, Messages.Error_ProxySite_Unarmed);
            throw ApiException.Locked(Messages.Error_ProxySite_Unarmed, target.Proxy.Name);
        }

        // Partial failure (Traefik, one file per site): the refused site is put back as it was, those already taken stay (each verified for real,
        // undoing them would cut their traffic twice for nothing); HAProxy: a single file, all or nothing.
        foreach (var item in pending.Items)
        {
            outcomes.Add((item, target.Proxy.Kind == ReverseProxyKind.HaProxy
                ? await writer.HaproxyAsync(item.Plan, ct)
                : await writer.TraefikAsync(item.Plan, c => RouterAsync(target, item.Plan, c), ApplyWait, time, ct)));
        }
    }

    /// <summary>One outcome line per file: written, removed, refused and undone, not touched, or failed to undo.</summary>
    private string Line(ReverseProxyTarget target, Item item, ReverseProxyWriteOutcome outcome)
    {
        var hosts = ObjectList.Values(item.Sites.Select(s => s.Hosts[0]));
        var reason = string.IsNullOrEmpty(outcome.Reason)
            ? F(item.Sites[0].Change == ReverseProxySiteChange.Remove ? Messages.ProxySite_NotGone : Messages.ProxySite_NotTaken, settings.GetInteger(ReverseProxySettings.ApplyWaitSeconds))
            : outcome.Reason;
        return outcome switch
        {
            { Applied: true } => F(item.Sites[0].Change == ReverseProxySiteChange.Remove ? Messages.ProxySite_Removed : Messages.ProxySite_Applied, target.Proxy.Name, hosts),
            { RolledBack: true } => F(Messages.ProxySite_RolledBack, $"{target.Proxy.Name} ({hosts})", reason),
            { RollbackFailed: false } => F(Messages.ProxySite_NotDone, $"{target.Proxy.Name} ({hosts})", reason),
            _ => F(Messages.ProxySite_RollbackFailed, $"{target.Proxy.Name} ({hosts})", reason, item.Plan.File)
        };
    }

    private static HashSet<string> Owned(ReverseProxyReadingDto reading) =>
        reading.Sites.Select(s => s.WilcoSite).Concat(reading.Sites.SelectMany(s => s.Members.Select(m => m.WilcoSite))).OfType<string>().ToHashSet(StringComparer.Ordinal);


    // ------------------------------------------------------------------ plans

    private async Task<ReverseProxyWritePlan> TraefikPlanAsync(ReverseProxyTarget target, ReverseProxyWriter writer, ReverseProxySiteRequest request, string site,
        CancellationToken ct)
    {
        var (entryPoints, resolvers, middlewares) = ReverseProxyEditRules.TraefikOptions(
            await TraefikGetAsync(target, "/api/http/routers?per_page=1000", ct), await TraefikGetAsync(target, "/api/entrypoints", ct),
            await TraefikGetAsync(target, "/api/http/middlewares?per_page=1000", ct));
        if (request.Change != ReverseProxySiteChange.Remove)
        {
            // Only values the proxy already has get through: a made-up name would break the router.
            var unknown = new[] { request.EntryPoint }.Where(e => !entryPoints.Contains(e!, StringComparer.Ordinal))
                .Concat(request.Tls == ReverseProxySiteTls.Resolver && !resolvers.Contains(request.CertResolver!, StringComparer.Ordinal) ? [request.CertResolver] : [])
                .Concat(request.Middlewares.Where(m => !middlewares.Contains(m, StringComparer.Ordinal))).FirstOrDefault();
            if (unknown is not null)
                throw ApiException.Validation(F(Messages.Error_ProxySite_UnknownValue, unknown));
        }

        var directory = await TraefikDirectoryAsync(target, writer, ct);
        var file = ReverseProxyEditRules.TraefikFile(directory, site);
        var before = await writer.ReadAsync(file, ct);
        if (request.Change == ReverseProxySiteChange.Add && before is not null)
            throw ApiException.Conflict(F(Messages.Error_ProxySite_Exists, target.Proxy.Name));
        if (request.Change != ReverseProxySiteChange.Add && ReverseProxyEditRules.ParseTraefik(site, before) is null)
            throw ApiException.Forbidden(Messages.Error_ProxySite_NotWilco);
        var after = request.Change == ReverseProxySiteChange.Remove ? null : ReverseProxyEditRules.TraefikContent(site, request);
        return new ReverseProxyWritePlan(ReverseProxyKind.Traefik, site, file, before, after, directory);
    }

    private static async Task<ReverseProxyWritePlan> HaproxyPlanAsync(ReverseProxyTarget target, ReverseProxyWriter writer, ReverseProxySiteRequest request, string site,
        CancellationToken ct)
    {
        var path = ConfigPath(target.Proxy);
        await writer.HaproxyReadyAsync(running: true, ct);
        var config = await writer.ReadAsync(path, ct) ?? throw ApiException.InvalidState(F(Messages.Proxy_FileDenied, target.Proxy.Name, path, target.Proxy.Username ?? ""));
        if (!ReverseProxyEditRules.HaproxyIntact(config, site))
            throw ApiException.InvalidState(F(Messages.Error_ProxySite_Markers, path, site));
        var present = ReverseProxyEditRules.HaproxySites(config).Contains(site, StringComparer.Ordinal);
        if (request.Change == ReverseProxySiteChange.Add && present)
            throw ApiException.Conflict(F(Messages.Error_ProxySite_Exists, target.Proxy.Name));
        if (request.Change != ReverseProxySiteChange.Add && !present)
            throw ApiException.Forbidden(Messages.Error_ProxySite_NotWilco);
        var after = request.Change == ReverseProxySiteChange.Remove
            ? ReverseProxyEditRules.HaproxyWithout(config, site)
            : ReverseProxyEditRules.HaproxyWith(config, site, request) ?? throw ApiException.Validation(F(Messages.Error_ProxySite_NoFrontend, request.EntryPoint));
        return new ReverseProxyWritePlan(ReverseProxyKind.HaProxy, site, path, config, after, null);
    }

    // ------------------------------------------------------------------ proxy, SSH, API

    private async Task<(ReverseProxyTarget Target, ReverseProxyReadingDto Reading)> ProxyAsync(string proxyId, CancellationToken ct)
    {
        var target = await TargetAsync(proxyId, ct);
        return (target, await proxies.ReadNowAsync(proxyId, ct));
    }

    private async Task<ReverseProxyTarget> TargetAsync(string proxyId, CancellationToken ct) =>
        (await store.GetTargetsAsync(ct)).FirstOrDefault(t => t.Proxy.Id == proxyId) ?? throw ApiException.NotFound(Messages.Error_Proxy_NotFound);

    /// <summary><paramref name="place" />: its module has its own write account, and says itself when it has none.</summary>
    private string? WhyNot(ReverseProxyTarget target, ReverseProxyReadingDto reading, string? place)
    {
        if (reading.State != ReverseProxyReadState.Read)
            return F(Messages.Error_ProxySite_NotRead, target.Proxy.Name);
        return place is not null || ReverseProxySiteValidator.IsSshUser(settings.GetText(ReverseProxySettings.WriteUser).Trim()) ? null : Messages.Error_ProxySite_NoWriteUser;
    }

    private async Task<ReverseProxyWriter> WriterAsync(ReverseProxyTarget target, AppUser user, CancellationToken ct, string? account = null)
    {
        // Whoever forgot to ask does not go round the module.
        if (await modules.PlaceOfAsync(user, target.Proxy, RecordUse.Change, ct) is not null)
            throw ApiException.InvalidState(F(Messages.Docker_NotByModule, target.Proxy.Name));
        var key = await ssh.PrivateKeyAsync(ct) ?? throw ApiException.InvalidState(F(Messages.Proxy_NoKey, target.Proxy.Name));
        var port = target.Proxy.Kind == ReverseProxyKind.HaProxy ? target.Proxy.Port ?? 22 : 22;
        var writer = new ReverseProxyWriter(shell,
            new ReverseProxyShellTarget(target.Proxy.Name, ReverseProxySites.Host(target.Proxy.Address), port, account ?? settings.GetText(ReverseProxySettings.WriteUser).Trim(), key,
                target.Proxy.HostKey), Timeout, ReverseProxyAgentRules.InstanceTag(target.Proxy.Id), target.Proxy.Kind == ReverseProxyKind.HaProxy);
        return writer;
    }

    private static string ConfigPath(ReverseProxyDto proxy) => proxy.ConfigPath ?? ReverseProxySites.DefaultConfigPath;

    private async Task<string> TraefikDirectoryAsync(ReverseProxyTarget target, ReverseProxyWriter writer, CancellationToken ct)
    {
        var path = settings.GetText(ReverseProxySettings.TraefikStaticConfig).Trim();
        if (!ReverseProxyValidator.IsTraefikStaticConfigPath(path))
            throw ApiException.InvalidState(F(Messages.Error_ProxySite_NoDirectory, target.Proxy.Name, path));
        var directory = ReverseProxyEditRules.TraefikDirectory(await writer.ReadAsync(path, ct));
        if (target.Proxy.HostKey is null && writer.HostKey.Length > 0)
            await store.PinHostKeyAsync(target.Proxy.Id, writer.HostKey, ct);
        return directory ?? throw ApiException.InvalidState(F(Messages.Error_ProxySite_NoDirectory, target.Proxy.Name, path));
    }

    private async Task<string?> TraefikGetAsync(ReverseProxyTarget target, string path, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, target.Proxy.Address.Trim().TrimEnd('/') + path);
        request.Headers.Accept.ParseAdd("application/json");
        if (target.Proxy.Username is { Length: > 0 } user && target.Secret is { Length: > 0 } secret)
            request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{user}:{secret}")));
        try
        {
            var reply = await http.SendAsync(request, target.Proxy.Name, target.Proxy.SkipTlsVerification, Timeout, ct, guardInDemo: true);
            return reply.IsSuccess ? reply.Body : null;
        }
        catch (ApplianceException ex)
        {
            logger.LogWarning("Reverse proxy {Name} : {Path} illisible ({Error})", target.Proxy.Name, path, ex.Message);
            return null;
        }
    }

    /// <summary>Router of the site; the previous one (other rule, other middlewares…) does not count: Traefik has not read the file again yet.</summary>
    private async Task<ReverseProxyRouterState> RouterAsync(ReverseProxyTarget target, ReverseProxyWritePlan plan, CancellationToken ct)
    {
        var routers = await TraefikGetAsync(target, "/api/http/routers?per_page=1000", ct);
        if (plan.After is null)
            return new ReverseProxyRouterState(!ReverseProxyEditRules.TraefikGone(routers, plan.Site), null);
        var written = ReverseProxyEditRules.ParseTraefik(plan.Site, plan.After);
        // Services unreadable: "" (nothing seen), polling continues; never null, which would skip the check of the target.
        var (found, error) = ReverseProxyEditRules.TraefikRouter(routers, plan.Site, written,
            written is null ? null : await TraefikGetAsync(target, "/api/http/services?per_page=1000", ct) ?? "");
        return new ReverseProxyRouterState(found, error is null ? null : F(Messages.ProxySite_RouterError, ReverseProxyEditRules.MaskSecrets(error)));
    }

    private async Task<string?> WilcoHostAsync(CancellationToken ct)
    {
        try
        {
            return ReverseProxyEditRules.HostOf((await publicAddress.GetAsync(ct)).Url);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Reverse proxy : adresse publique illisible");
            return null;
        }
    }

    private static IEnumerable<string> CurrentHosts(ReverseProxyReadingDto reading, string site) =>
        ReverseProxyView.Rows(reading).Where(l => l.WilcoSite == site).Select(l => l.Host);

    private async Task RefreshAsync(string proxyId, CancellationToken ct)
    {
        try
        {
            await proxies.ReadNowAsync(proxyId, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Reverse proxy : relecture après écriture en échec");
        }
    }

    private void Prune()
    {
        var now = time.GetUtcNow();
        foreach (var old in _Previews.Where(p => p.Value.Until < now).ToList())
            _Previews.TryRemove(old);
    }

    private static string Hash(string? content) => content is null ? "" : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content)));

    /// <summary>One audit entry per site, under the code of its action (4451 add, 4452 edit, 4453 remove).</summary>
    private async Task AuditAllAsync(AppUser user, ReverseProxyTarget target, IReadOnlyList<Item> items, bool success, string? failure)
    {
        foreach (var site in items.SelectMany(i => i.Sites))
        {
            var action = site.Change switch
            {
                ReverseProxySiteChange.Add => AuditActions.ReverseProxySiteAdd,
                ReverseProxySiteChange.Edit => AuditActions.ReverseProxySiteEdit,
                _ => AuditActions.ReverseProxySiteRemove
            };
            await audit.LogAsync(user, action, AuditEntityTypes.Network, $"proxy/{target.Proxy.Id}/{site.Site}", new AuditContext
            {
                EntityName = site.Hosts[0], Success = success,
                Detail = AuditDetail.Verbatim($"{target.Proxy.Name} · {ObjectList.Values(site.Hosts)}" + (site.Target is null ? "" : $" → {site.Target}")
                                              + (failure is null ? "" : $" · {failure}"))
            });
        }
    }
}
