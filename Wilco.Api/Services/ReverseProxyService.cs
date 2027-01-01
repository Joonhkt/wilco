using Wilco.Connecteur.Ssh;
using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Entities.Constants;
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
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>Reverse proxy page: declared proxies (Integrations) and their sites read by wilco, read-only.</summary>
public interface IReverseProxyService
{
    /// <summary>
    ///     Each proxy and its sites: the last read if it is younger than "Reverse proxy: read kept" and
    ///     <paramref name="refresh" /> is false, otherwise read again at once (in parallel); wilco's public key (HAProxy unreadable).
    /// </summary>
    Task<ReverseProxyPageDto> GetPageAsync(bool refresh, CancellationToken ct);

    /// <summary>
    ///     Read of each declared proxy for the "Links" view: the last one if recent enough, otherwise read again; without detection (nothing is
    ///     declared automatically) and empty for those who do not see the whole infrastructure, like the page.
    /// </summary>
    Task<IReadOnlyList<ReverseProxyReadingDto>> GetReadingsAsync(CancellationToken ct);

    /// <summary>Read of each declared proxy for Health (background work, without the user's permission): the last one if recent enough.</summary>
    Task<IReadOnlyList<ReverseProxyReadingDto>> GetSystemReadingsAsync(CancellationToken ct);

    /// <summary>Declared proxies, without reading them (Integrations).</summary>
    Task<IReadOnlyList<ReverseProxyDto>> GetAllAsync(CancellationToken ct);

    Task<ReverseProxyDto> SaveAsync(string? id, ReverseProxyRequest request, AppUser user, CancellationToken ct);

    Task DeleteAsync(string id, AppUser user, CancellationToken ct);

    /// <summary>Reads the proxy at once ("Try") and keeps the read for the page.</summary>
    Task<ReverseProxyReadingDto> ReadNowAsync(string id, CancellationToken ct);
}

/// <summary>
///     Reading of the reverse proxies, without writing anything on them: Traefik through its API (GET /api/http/routers and /api/http/services;
///     an API that answers without an account is reported), HAProxy over SSH with wilco's key on a read-only account (cat of haproxy.cfg; host
///     key retained on the first read, then required). An unreadable proxy says so, with the web ports that answer anyway. Input
///     validated in two layers (<see cref="ReverseProxyValidator" />), password encrypted and never returned, audit of each
///     save and deletion.
/// </summary>
internal sealed class ReverseProxyService(
    IReverseProxyStore store,
    NetworkApplianceHttp http,
    IReverseProxyShell shell,
    ProxyModules modules,
    IGuestServicesService services,
    NodeSshService ssh,
    ISettingsService settings,
    IAuditService audit,
    IAccessContext access,
    TimeProvider time,
    ILogger<ReverseProxyService> logger,
    EndpointUrlRules urls,
    ModuleServers servers) : IReverseProxyService, IDisposable
{
    private readonly ConcurrentDictionary<string, ReverseProxyReadingDto> _Latest = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Lazy<Task>> _Refreshing = new(StringComparer.Ordinal);

    /// <summary>One detection at a time: two pages opened together would declare the same proxy twice.</summary>
    private readonly SemaphoreSlim _Detecting = new(1, 1);

    public void Dispose() => _Detecting.Dispose();

    private TimeSpan Timeout => TimeSpan.FromSeconds(Math.Max(3, settings.GetInteger(ReverseProxySettings.TimeoutSeconds)));

    public async Task<ReverseProxyPageDto> GetPageAsync(bool refresh, CancellationToken ct)
    {
        // Proxies common to all datacenters (sites, targets, addresses, open ports): read only by those who see the infrastructure on
        // "all", like the PBS servers; a reading limited to a datacenter, a pool or a VM sees none (and launches nothing).
        var read = access.Scope(Capabilities.Infrastructure);
        if (!read.IsEverything)
            return read.IsEmpty ? new ReverseProxyPageDto() : await ScopedPageAsync(ct);

        // The VM services read once for the detection and for linking the destinations, not twice.
        var services = await ServicesAsync(ct);
        if (services is not null)
            await DetectAsync(services, ct);
        var readings = await ReadAllAsync(refresh, ct);
        IReadOnlyList<(string DatacenterId, GuestServicesDto Guest)> guests = [.. (services ?? []).SelectMany(d => d.Guests.Select(g => (d.DatacenterId, g)))];
        return new ReverseProxyPageDto
        {
            Proxies = [.. readings.Select(r => r with { Sites = ReverseProxySites.WithVms(r.Sites, guests) })], PublicKey = await ssh.PublicKeyAsync(ct),
            CollapseAbove = (int)Math.Clamp(settings.GetInteger(ReverseProxySettings.CollapseAbove), 1, 1000)
        };
    }

    /// <summary>
    ///     Account limited to pools or VMs: the sites that lead to their VMs, on the last kept read (no detection, no
    ///     forced reread); VMs linked over all VMs (an IP carried twice leads to none), kept if they are theirs.
    /// </summary>
    private async Task<ReverseProxyPageDto> ScopedPageAsync(CancellationToken ct)
    {
        var mine = (await ServicesAsync(ct) ?? []).SelectMany(d => d.Guests.Select(g => (d.DatacenterId, g.VmId))).ToHashSet();
        if (mine.Count == 0)
            return new ReverseProxyPageDto();
        IReadOnlyList<DatacenterServicesDto>? all;
        ReverseProxyReadingDto[] readings;
        using (access.Unrestricted())
        {
            all = await ServicesAsync(ct);
            readings = await ReadAllAsync(refresh: false, ct);
        }

        IReadOnlyList<(string DatacenterId, GuestServicesDto Guest)> guests = [.. (all ?? []).SelectMany(d => d.Guests.Select(g => (d.DatacenterId, g)))];
        return new ReverseProxyPageDto
        {
            Proxies = ReverseProxySites.ForScope(readings.Select(r => r with { Sites = ReverseProxySites.WithVms(r.Sites, guests) }), (dc, vm) => mine.Contains((dc, vm))),
            CollapseAbove = (int)Math.Clamp(settings.GetInteger(ReverseProxySettings.CollapseAbove), 1, 1000)
        };
    }

    public async Task<IReadOnlyList<ReverseProxyReadingDto>> GetReadingsAsync(CancellationToken ct) =>
        access.Scope(Capabilities.Infrastructure).IsEverything ? await ReadAllAsync(refresh: false, ct) : [];

    public async Task<IReadOnlyList<ReverseProxyReadingDto>> GetSystemReadingsAsync(CancellationToken ct) => await ReadAllAsync(refresh: false, ct);

    private async Task<ReverseProxyReadingDto[]> ReadAllAsync(bool refresh, CancellationToken ct)
    {
        var targets = await store.GetTargetsAsync(ct);
        var oldest = time.GetUtcNow() - TimeSpan.FromSeconds(settings.GetInteger(ReverseProxySettings.RefreshSeconds));
        return await BoundedReads.WhenAllAsync(targets, settings.GetInteger(ReseauSettings.ParallelReads), target =>
        {
            if (refresh || !_Latest.TryGetValue(target.Proxy.Id, out var kept))
                return ReadAndKeepAsync(target, ct);
            // Older than the interval, the kept read is served as is and read again in the background (only one at a time per proxy).
            if (kept.ReadAt < oldest)
                RefreshInBackground(target);
            return Task.FromResult(kept with { Proxy = target.Proxy });
        }, ct);
    }

    /// <summary>Background reread of a proxy, without the caller or their cancellation; a failure stays in the kept read (its error).</summary>
    private void RefreshInBackground(ReverseProxyTarget target)
    {
        using (ExecutionContext.SuppressFlow())
        {
            var candidate = new Lazy<Task>(() => Task.Run(() => ReadAndKeepAsync(target, CancellationToken.None)));
            if (!ReferenceEquals(_Refreshing.GetOrAdd(target.Proxy.Id, candidate), candidate))
                return;
            _ = candidate.Value.ContinueWith(t =>
            {
                if (t.Exception is { } ex)
                    logger.LogWarning(ex.GetBaseException(), "Reverse proxy {Name} : relecture de fond en échec", target.Proxy.Name);
                _Refreshing.TryRemove(new KeyValuePair<string, Lazy<Task>>(target.Proxy.Id, candidate));
            }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
    }

    /// <summary>VMs read by the services (address), for the detection and to link the IP of a destination server to its page; null if unreadable.</summary>
    private async Task<IReadOnlyList<DatacenterServicesDto>?> ServicesAsync(CancellationToken ct)
    {
        try
        {
            return await services.GetAllAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Reverse proxy : services des VM illisibles (détection et VM des serveurs de destination)");
            return null;
        }
    }

    /// <summary>
    ///     Proxies found on their own: the VMs whose service reading shows Traefik or HAProxy, not yet declared, are
    ///     declared automatically; the page reads them at once (Traefik through its API, HAProxy through the maintenance key, otherwise "Give access").
    /// </summary>
    internal Task DetectAsync(CancellationToken ct) => DetectAsync(null, ct);

    /// <summary>Detection on services already read (<paramref name="read" />); null: read again here.</summary>
    private async Task DetectAsync(IReadOnlyList<DatacenterServicesDto>? read, CancellationToken ct)
    {
        await _Detecting.WaitAsync(ct);
        try
        {
            var guests = (read ?? await services.GetAllAsync(ct)).SelectMany(d => d.Guests);
            var known = (await store.GetAllAsync(ct)).Select(p => p.Address);
            var ignored = ReverseProxyDetection.IgnoredHosts(settings.GetText(ReverseProxySettings.IgnoredHosts));
            foreach (var request in ReverseProxyDetection.Detect(guests, known, ignored))
            {
                await store.SaveAsync(null, request, "détection", ct);
                logger.LogInformation("Reverse proxy détecté et déclaré : {Name} ({Address})", request.Name, request.Address);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Service reading unavailable: the declared proxies are still read.
            logger.LogWarning(ex, "Détection des reverse proxy impossible");
        }
        finally
        {
            _Detecting.Release();
        }
    }

    public Task<IReadOnlyList<ReverseProxyDto>> GetAllAsync(CancellationToken ct) => store.GetAllAsync(ct);

    public async Task<ReverseProxyDto> SaveAsync(string? id, ReverseProxyRequest request, AppUser user, CancellationToken ct)
    {
        var saved = id is null ? null : (await store.GetAllAsync(ct)).FirstOrDefault(p => p.Id == id) ?? throw ApiException.NotFound(Messages.Error_Proxy_NotFound);
        if (ReverseProxyValidator.Validate(request, saved) is { } error)
            throw ApiException.Validation(error);
        // SSH host of an HAProxy: a name resolving to the loopback, a link-local address or the metadata is refused like the written host.
        if (request.Kind == ReverseProxyKind.HaProxy)
            await urls.EnsureHostAllowedAsync(request.Address, ct);
        var result = await SaveByModuleAsync(saved, request, user, ct)
                     ?? await store.SaveAsync(id, request with { HostKey = null }, user.Email, ct) ?? throw ApiException.NotFound(Messages.Error_Proxy_NotFound);
        _Latest.TryRemove(result.Id, out _);
        await audit.LogAsync(user, id is null ? AuditActions.Create : AuditActions.Update, AuditEntityTypes.Network, $"proxy/{result.Id}",
            new AuditContext
            {
                EntityName = result.Name,
                Detail = AuditDetail.Verbatim($"{result.Kind} · {result.Address}")
                         + (result.Username is { } account ? AuditDetail.Verbatim(" · ") + AuditDetail.Of(nameof(Messages.AuditText_ReverseProxy_Account), account) : null)
                         + (string.IsNullOrEmpty(request.Secret) ? null : AuditDetail.Verbatim(" · ") + AuditDetail.Of(nameof(Messages.AuditText_PasswordReplaced)))
            });
        return result;
    }

    /// <summary>
    ///     A new HAProxy goes to the module that keeps them, if there is one; a proxy that a module serves changes there first. Null: wilco reaches this one
    ///     itself, or nothing of its connection changes. SECURITY. What is typed for a proxy that its module does not change from here is refused, never kept.
    /// </summary>
    private async Task<ReverseProxyDto?> SaveByModuleAsync(ReverseProxyDto? saved, ReverseProxyRequest request, AppUser user, CancellationToken ct)
    {
        string? keeper = null;
        Served? served = null;
        if (saved is null)
        {
            if (request.Kind != ReverseProxyKind.HaProxy || (keeper = await servers.KeeperAsync(ModuleServers.HaProxy, request.Module, ct)) is null)
                return null;
        }
        else
        {
            if (IsSameConnection(saved, request))
                return null;
            served = await servers.ServedAsync(user, ProductOf(saved.Kind), saved.Id, ct);
            if (served is Served.Here)
                return null;
            // Only the forms of an HAProxy give what its module asks for.
            if (served is Served.There || saved.Kind != ReverseProxyKind.HaProxy || request.Kind != ReverseProxyKind.HaProxy)
                throw (served as Served.There)?.Why ?? ModuleServers.SetThere();
        }

        // SECURITY. The module only knows the machine by this key: a person compared it, or it is the one already kept.
        var kept = saved is not null && saved.Address == request.Address.Trim() && saved.Port == request.Port ? saved.HostKey : null;
        var hostKey = request.HostKey ?? kept;
        if (hostKey is null || (hostKey != kept && !(request.HostKeyConfirmed && user.IsPerson)))
            throw ApiException.Validation(Messages.Module_Reason_FirstContact);
        var settings = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["label"] = request.Name.Trim(), ["address"] = request.Address.Trim(), ["ssh-user"] = request.Username?.Trim(), ["ssh-host-key"] = hostKey,
            ["ssh-port"] = request.Port, ["config"] = TextRules.NullIfBlank(request.ConfigPath)
        };
        request = request with { HostKey = hostKey };
        if (keeper is not null)
            return await servers.AddAsync(user, ModuleServers.HaProxy, keeper, settings, async () =>
            {
                var added = (await store.SaveAsync(null, request, user.Email, CancellationToken.None))!;
                return (added.Id, added);
            }, id => store.DeleteAsync(id, CancellationToken.None));
        await servers.ChangeAsync(user, (Served.Added)served!, settings);
        return await store.SaveAsync(saved!.Id, request, user.Email, CancellationToken.None);
    }

    /// <summary>Nothing changes but its name and its note.</summary>
    private static bool IsSameConnection(ReverseProxyDto saved, ReverseProxyRequest request) =>
        ReverseProxyValidator.KeepsDestination(saved, request) && string.IsNullOrEmpty(request.Secret)
        && (request.Kind != ReverseProxyKind.HaProxy
            || (saved.Port == request.Port && saved.ConfigPath == (TextRules.NullIfBlank(request.ConfigPath) ?? ReverseProxySites.DefaultConfigPath)
                                           && (request.HostKey ?? saved.HostKey) == saved.HostKey));

    /// <summary>What the module of a proxy declares, and the kind of its place.</summary>
    private static string ProductOf(ReverseProxyKind kind) => kind == ReverseProxyKind.HaProxy ? ModuleServers.HaProxy : ModuleServers.Traefik;

    public async Task DeleteAsync(string id, AppUser user, CancellationToken ct)
    {
        var product = ProductOf((await store.GetAllAsync(ct)).FirstOrDefault(p => p.Id == id)?.Kind ?? throw ApiException.NotFound(Messages.Error_Proxy_NotFound));
        // Refused by its module: nothing is deleted.
        var removal = await servers.RemoveAsync(user, product, id, ct);
        if (removal.IsDone)
            ct = CancellationToken.None;
        var deleted = await store.DeleteAsync(id, ct) ?? throw ApiException.NotFound(Messages.Error_Proxy_NotFound);
        await servers.ForgetAsync(product, id);
        _Latest.TryRemove(id, out _);
        await audit.LogAsync(user, AuditActions.Delete, AuditEntityTypes.Network, $"proxy/{id}",
            new AuditContext { EntityName = deleted.Name, Detail = removal.Told($"{deleted.Kind} · {deleted.Address}") });
        // Deleted: the detection no longer redeclares it; its address joins the parameter of discarded addresses (audited, reversible).
        // Parameter full: the oldest addresses give way; a write failure does not make the deletion, already done, pass for failed.
        var max = (int)Math.Min(int.MaxValue, ReverseProxySettings.IgnoredHosts.Max ?? int.MaxValue);
        if (ReverseProxyDetection.WithIgnored(settings.GetText(ReverseProxySettings.IgnoredHosts), deleted.Address, max) is not { } ignored)
            return;
        try
        {
            await settings.SetAsync(ReverseProxySettings.IgnoredHosts.Key, ignored, user, ct);
        }
        catch (ApiException ex)
        {
            logger.LogWarning("Proxy {Name} supprimé, mais son adresse n'a pas été écartée de la détection : {Error}", deleted.Name, ex.Message);
        }
    }

    public async Task<ReverseProxyReadingDto> ReadNowAsync(string id, CancellationToken ct)
    {
        var target = (await store.GetTargetsAsync(ct)).FirstOrDefault(t => t.Proxy.Id == id) ?? throw ApiException.NotFound(Messages.Error_Proxy_NotFound);
        return await ReadAndKeepAsync(target, ct);
    }

    private async Task<ReverseProxyReadingDto> ReadAndKeepAsync(ReverseProxyTarget target, CancellationToken ct)
    {
        var reading = await ReadByModuleAsync(target.Proxy, ct)
                      ?? (target.Proxy.Kind == ReverseProxyKind.HaProxy ? await ReadHaProxyAsync(target.Proxy, ct) : await ReadTraefikAsync(target, ct));
        if (reading.Error is { } error)
            logger.LogWarning("Reverse proxy {Name} ({Address}) illisible : {Error}", target.Proxy.Name, target.Proxy.Address, error);
        _Latest[target.Proxy.Id] = reading;
        return reading;
    }

    // ============================================================================ Its module

    /// <summary>
    ///     What the module of this proxy reads; null: never given to one. Off or gone, the proxy is unread: never read directly. The reading is kept for
    ///     everybody, so wilco itself asks for it.
    /// </summary>
    private async Task<ReverseProxyReadingDto?> ReadByModuleAsync(ReverseProxyDto proxy, CancellationToken ct)
    {
        try
        {
            if (await modules.PlaceOfAsync(AppUser.System, proxy, RecordUse.Read, ct) is not { } place)
                return null;
            var state = await modules.StateAsync(AppUser.System, place, ct);
            if (state.Read != ReverseProxyReadState.Read)
                return Unread(proxy, state.Read, state.Error ?? "") with { OpenPorts = state.OpenPorts ?? [] };
            return Read(proxy, await modules.RoutesAsync(AppUser.System, place, ct)) with
            {
                LetsEncrypt = state.LetsEncrypt, ApiOpen = state.ApiOpen,
                Error = state.Restore == "failed" ? F(Messages.ProxySite_RestoreFailed, proxy.Name) : null
            };
        }
        catch (ApiException ex)
        {
            return Unread(proxy, ReverseProxyReadState.Failed, ModuleErrors.Told(ex));
        }
    }

    // ============================================================================ Traefik: its API

    private async Task<ReverseProxyReadingDto> ReadTraefikAsync(ReverseProxyTarget target, CancellationToken ct)
    {
        var proxy = target.Proxy;
        var baseUrl = proxy.Address.Trim().TrimEnd('/');
        var credentials = proxy.Username is { Length: > 0 } user && target.Secret is { Length: > 0 } secret
            ? Convert.ToBase64String(Encoding.UTF8.GetBytes($"{user}:{secret}"))
            : null;
        try
        {
            // First without an account: a response means the API is open to the whole network (to be closed).
            var routers = await GetAsync(proxy, $"{baseUrl}/api/http/routers?per_page=1000", null, ct);
            var open = routers.IsSuccess;
            if ((int)routers.Status is 401 or 403)
            {
                if (credentials is null)
                    return Unread(proxy, ReverseProxyReadState.NoAccess, F(Messages.Proxy_ApiProtected, proxy.Name));
                routers = await GetAsync(proxy, $"{baseUrl}/api/http/routers?per_page=1000", credentials, ct);
                if ((int)routers.Status is 401 or 403)
                    return Unread(proxy, ReverseProxyReadState.NoAccess, F(Messages.Proxy_ApiRefused, proxy.Name, (int)routers.Status));
            }

            if (!routers.IsSuccess)
                throw NetworkApplianceHttp.Failure(proxy.Name, routers);
            var services = await GetAsync(proxy, $"{baseUrl}/api/http/services?per_page=1000", open ? null : credentials, ct);
            if (!services.IsSuccess)
                throw NetworkApplianceHttp.Failure(proxy.Name, services);
            var reading = TraefikConfig.Parse(routers.Body, services.Body);
            return Read(proxy, reading.Routes) with { LetsEncrypt = reading.LetsEncrypt, ApiOpen = open };
        }
        catch (ApplianceException ex)
        {
            return Unread(proxy, ReverseProxyReadState.Failed, ex.Message);
        }
        catch (JsonException ex)
        {
            return Unread(proxy, ReverseProxyReadState.Failed, F(Messages.Proxy_Invalid, proxy.Name, ex.Message));
        }
    }

    private async Task<ApplianceReply> GetAsync(ReverseProxyDto proxy, string url, string? credentials, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Accept.ParseAdd("application/json");
        if (credentials is not null)
            request.Headers.Authorization = new AuthenticationHeaderValue("Basic", credentials);
        // Typed address: checked again at connection time (a name resolving to the loopback is refused).
        return await http.SendAsync(request, proxy.Name, proxy.SkipTlsVerification, Timeout, ct, guardInDemo: true);
    }

    // ============================================================================ HAProxy: haproxy.cfg over SSH

    private async Task<ReverseProxyReadingDto> ReadHaProxyAsync(ReverseProxyDto proxy, CancellationToken ct)
    {
        var user = proxy.Username ?? ReverseProxySites.DefaultUser;
        var path = proxy.ConfigPath ?? ReverseProxySites.DefaultConfigPath;
        if (await ssh.PrivateKeyAsync(ct) is not { } key)
            return await WithPortsAsync(Unread(proxy, ReverseProxyReadState.NoAccess, F(Messages.Proxy_NoKey, proxy.Name)), ct);
        try
        {
            var (exit, output, hostKey) = await shell.ReadFileAsync(
                new ReverseProxyShellTarget(proxy.Name, proxy.Address, proxy.Port ?? 22, user, key, proxy.HostKey), path, Timeout, ct);
            if (proxy.HostKey is null && hostKey.Length > 0)
                await store.PinHostKeyAsync(proxy.Id, hostKey, ct);
            return exit == 0
                ? Read(proxy, HaproxyConfig.Parse(output))
                : Unread(proxy, ReverseProxyReadState.NoAccess, F(Messages.Proxy_FileDenied, proxy.Name, path, user));
        }
        catch (ReverseProxyAccessDeniedException)
        {
            return await WithPortsAsync(Unread(proxy, ReverseProxyReadState.NoAccess, F(Messages.Proxy_AccessDenied, proxy.Name, user)), ct);
        }
        catch (NodeShellHostKeyException ex)
        {
            return Unread(proxy, ReverseProxyReadState.Failed, F(Messages.Proxy_HostKeyChanged, proxy.Name, proxy.HostKey, ex.Seen));
        }
        catch (NodeShellUnreachableException ex)
        {
            return await WithPortsAsync(Unread(proxy, ReverseProxyReadState.Failed, F(Messages.Proxy_Unreachable, proxy.Name, proxy.Address, ReverseProxyReasonRules.Friendly(ex.Message))), ct);
        }
    }

    /// <summary>Unreadable proxy: the web ports that answer anyway.</summary>
    private async Task<ReverseProxyReadingDto> WithPortsAsync(ReverseProxyReadingDto reading, CancellationToken ct)
    {
        var timeout = TimeSpan.FromSeconds(Math.Max(1, settings.GetInteger(ReverseProxySettings.PortProbeSeconds)));
        return reading with { OpenPorts = await shell.OpenPortsAsync(ReverseProxySites.Host(reading.Proxy.Address), ReverseProxySites.WebPorts, timeout, ct) };
    }

    private ReverseProxyReadingDto Read(ReverseProxyDto proxy, IReadOnlyList<ProxyRoute> routes) => new()
    {
        Proxy = proxy, State = ReverseProxyReadState.Read, Sites = ReverseProxySites.Group(routes), Domains = ReverseProxySites.Domains(routes),
        ReadAt = time.GetUtcNow()
    };

    private ReverseProxyReadingDto Unread(ReverseProxyDto proxy, ReverseProxyReadState state, string error) =>
        new() { Proxy = proxy, State = state, Error = error, ReadAt = time.GetUtcNow() };
}
