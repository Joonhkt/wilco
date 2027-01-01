using System.Text.Json;
using Entities.Models;
using Entities.Services;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;

namespace Wilco.Api.LinkedModules;

/// <summary>A reverse proxy given to its module, HAProxy or Traefik: its answers take the shapes that the core already reads, its writes are orders that the page shows and that a
/// passkey signs. Which names are wilco's and who may touch a site stay in the core.</summary>
internal sealed class ProxyModules(RecordKeepers keepers, ModuleService modules, ModuleOrders orders, TimeProvider time)
{
    private const string _Version = "version: ";
    private const string _FileOf = " the file of ";
    private static readonly TimeSpan _Pause = TimeSpan.FromSeconds(1);

    /// <summary>What its module declares, and the kind of its place.</summary>
    public static string ProductOf(ReverseProxyKind kind) => kind == ReverseProxyKind.HaProxy ? ModuleServers.HaProxy : ModuleServers.Traefik;

    /// <summary>The place that keeps this proxy; null: the client of the core goes on. See <see cref="RecordKeepers.OfAsync" />.</summary>
    public Task<string?> PlaceOfAsync(AppUser user, ReverseProxyDto proxy, RecordUse use, CancellationToken ct) =>
        keepers.OfAsync(user, ProductOf(proxy.Kind), proxy.Id, use, ct);

    /// <summary>See <see cref="RecordKeepers.EnsureSignableAsync" />.</summary>
    public Task EnsureSignableAsync(AppUser user, ReverseProxyDto proxy, int orders, CancellationToken ct) =>
        keepers.EnsureSignableAsync(user, ProductOf(proxy.Kind), proxy.Id, orders, ct);

    /// <summary>Name that the module gives to a site written by wilco.</summary>
    public static string ServiceOf(ReverseProxyKind kind, string site) =>
        kind == ReverseProxyKind.HaProxy ? ReverseProxyEditRules.BackendPrefix + site : $"{ReverseProxyEditRules.ServicePrefix}{site}@file";

    // --- What it reads ---

    public Task<ProxyState> StateAsync(AppUser user, string place, CancellationToken ct) => modules.ReadAsync<ProxyState>(user, place, "proxy.state", null, ct);

    public async Task<IReadOnlyList<ProxyRoute>> RoutesAsync(AppUser user, string place, CancellationToken ct) =>
    [
        .. (await modules.ReadAsync<IReadOnlyList<SiteRow>>(user, place, "site.list", null, ct))
            .SelectMany(row => row.Addresses.Select(address => new ProxyRoute(address.Host, row.Name, row.Targets ?? [], address.Tls)))
    ];

    /// <summary>The site as wilco wrote it; null if it did not.</summary>
    public async Task<ReverseProxySiteRequest?> SiteAsync(AppUser user, ReverseProxyDto proxy, string place, string site, CancellationToken ct)
    {
        var row = await modules.ReadAsync<SiteRow>(user, place, "site.read", ModuleOrders.Given(new { site = ServiceOf(proxy.Kind, site) }), ct);
        return row.Target is null
            ? null
            : new ReverseProxySiteRequest
            {
                Change = ReverseProxySiteChange.Edit, Site = site, Hosts = [.. row.Addresses.Select(a => a.Host)], Target = row.Target, TargetHttps = row.TargetHttps,
                EntryPoint = row.EntryPoint, CertResolver = row.CertResolver, Middlewares = row.Middlewares ?? [],
                Tls = row.TlsMode switch
                {
                    "resolver" => ReverseProxySiteTls.Resolver, "proxy" => ReverseProxySiteTls.ProxyCertificate, null when row.Tls => ReverseProxySiteTls.ProxyCertificate,
                    _ => ReverseProxySiteTls.None
                }
            };
    }

    // --- What it writes ---

    /// <summary>The order for one site, whole. <paramref name="seconds" />: given to confirm it, see <see cref="SettleAsync" />; 0: nothing to confirm.</summary>
    public static ModuleCallRequest Write(ReverseProxyKind kind, string place, ReverseProxySiteRequest request, IReadOnlyList<string> hosts, int seconds)
    {
        var site = request.Change == ReverseProxySiteChange.Add ? null : ServiceOf(kind, request.Site!);
        if (request.Change == ReverseProxySiteChange.Remove)
            return Remove(place, site!, seconds);
        var isTraefik = kind == ReverseProxyKind.Traefik;
        return ModuleOrders.Of(place, site is null ? "site.create" : "site.change", new Dictionary<string, object?>
        {
            ["site"] = site, ["hosts"] = string.Join(' ', hosts), ["target"] = request.Target.Trim(), ["target-https"] = request.TargetHttps, ["entry-point"] = request.EntryPoint,
            ["tls-mode"] = !isTraefik ? null : request.Tls switch { ReverseProxySiteTls.Resolver => "resolver", ReverseProxySiteTls.ProxyCertificate => "proxy", _ => "none" },
            ["cert-resolver"] = isTraefik && request.Tls == ReverseProxySiteTls.Resolver ? request.CertResolver : null,
            ["middlewares"] = isTraefik ? string.Join(' ', request.Middlewares) : null, ["confirm-seconds"] = seconds
        });
    }

    /// <summary>The order for several sites: a new target for all of them, or their removal.</summary>
    public static ModuleCallRequest WriteAll(ReverseProxyKind kind, string place, ReverseProxySiteBatchRequest request, IEnumerable<string> sites, int seconds)
    {
        var all = string.Join(' ', sites.Select(s => ServiceOf(kind, s)));
        return request.Change == ReverseProxySiteChange.Remove
            ? Remove(place, all, seconds)
            : ModuleOrders.Of(place, "site.change", new Dictionary<string, object?>
            {
                ["site"] = all, ["target"] = request.Target!.Trim(), ["target-https"] = request.TargetHttps, ["confirm-seconds"] = seconds
            });
    }

    private static ModuleCallRequest Remove(string place, string sites, int seconds) =>
        ModuleOrders.Of(place, "site.remove", new Dictionary<string, object?> { ["site"] = sites, ["confirm-seconds"] = seconds });

    /// <summary>
    ///     What the order would write, without writing it. It leaves with the version of the files that it was worked out on: the module refuses it once they
    ///     have moved.
    /// </summary>
    /// <param name="user">Who asks.</param>
    /// <param name="order">The order.</param>
    /// <param name="config">File of HAProxy, which its module does not name.</param>
    /// <param name="ct">Cancellation.</param>
    public async Task<(ModuleCallRequest Order, IReadOnlyList<ReverseProxySiteFileDto> Files)> RehearseAsync(AppUser user, ModuleCallRequest order, string config, CancellationToken ct)
    {
        var steps = await orders.PreviewAsync(user, order, ct);
        // Without it, what is applied could be something else than what was shown.
        var version = steps.FirstOrDefault(s => s.StartsWith(_Version, StringComparison.Ordinal)) ?? throw ModuleErrors.BadAnswer();
        var arguments = new Dictionary<string, JsonElement>(order.Arguments, StringComparer.Ordinal) { ["version"] = JsonSerializer.SerializeToElement(version[_Version.Length..]) };
        return (order with { Arguments = arguments }, Files(steps, config));
    }

    /// <summary>The changed lines among the steps, by file. HAProxy has one, <paramref name="config" />; Traefik one for each site.</summary>
    private static List<ReverseProxySiteFileDto> Files(IReadOnlyList<string> steps, string config)
    {
        var files = new List<ReverseProxySiteFileDto>();
        var lines = new List<DiffLine>();
        foreach (var step in steps)
        {
            if (step.Split(_FileOf, 2) is ["create" or "change" or "remove", var name])
            {
                lines = [];
                files.Add(new ReverseProxySiteFileDto { File = name, NewFile = step[0] == 'c' && step[1] == 'r', RemovedFile = step[0] == 'r', Lines = lines });
                continue;
            }

            DiffKind? kind = step is "…" ? DiffKind.Same : step.Length < 2 ? null : step[..2] switch { "+ " => DiffKind.Added, "- " => DiffKind.Removed, "  " => DiffKind.Same, _ => null };
            if (kind is null)
                continue;
            if (files.Count == 0)
                files.Add(new ReverseProxySiteFileDto { File = config, Lines = lines });
            lines.Add(new DiffLine(kind.Value, step is "…" ? step : step[2..]));
        }

        return files;
    }

    public async Task<ProxyWritten> WriteAsync(AppUser user, ModuleCallRequest order, CancellationToken ct) => ModuleService.Done<ProxyWritten>(await orders.SendAsync(user, order, ct));

    /// <summary>
    ///     Confirms a change once wilco answers by its name again: null. Silent for too long, nothing is confirmed and the module puts the old file back: whether
    ///     it did.
    /// </summary>
    /// <param name="user">Who asked for it.</param>
    /// <param name="place">Place of the module.</param>
    /// <param name="change">The change, as the module calls it.</param>
    /// <param name="wait">Given to wilco to answer.</param>
    /// <param name="given">Given to confirm.</param>
    /// <param name="answers">Does wilco answer by its name?</param>
    /// <param name="ct">Cancellation.</param>
    public async Task<bool?> SettleAsync(AppUser user, string place, string change, TimeSpan wait, TimeSpan given, Func<CancellationToken, Task<bool>> answers, CancellationToken ct)
    {
        for (var end = time.GetUtcNow() + wait;; await Task.Delay(_Pause, time, ct))
        {
            if (await answers(ct))
            {
                try
                {
                    await modules.ReadAsync<JsonElement>(user, place, "site.confirm", ModuleOrders.Given(new { change }), ct);
                    return null;
                }
                catch (ApiException)
                {
                    // Too late, or not reached: the module puts the old file back, as if wilco were silent.
                    break;
                }
            }

            if (time.GetUtcNow() >= end)
                break;
        }

        for (var end = time.GetUtcNow() + given + wait; time.GetUtcNow() < end;)
        {
            await Task.Delay(_Pause, time, ct);
            try
            {
                if ((await StateAsync(user, place, ct)).Restore is var restore and not "waiting")
                    return restore is null;
            }
            catch (ApiException)
            {
                // Not reached for a moment: asked again.
            }
        }

        return false;
    }

    private sealed record SiteRow
    {
        public required string Name { get; init; }
        public required IReadOnlyList<AddressRow> Addresses { get; init; }
        public IReadOnlyList<string>? Targets { get; init; }

        /// <summary>This one and the next: those of a site that wilco wrote.</summary>
        public string? Target { get; init; }

        public bool TargetHttps { get; init; }
        public string? EntryPoint { get; init; }
        public IReadOnlyList<string>? Middlewares { get; init; }
        public bool Tls { get; init; }

        /// <summary>Traefik: "none", "resolver" or "proxy".</summary>
        public string? TlsMode { get; init; }

        public string? CertResolver { get; init; }
    }

    private sealed record AddressRow
    {
        public required string Host { get; init; }
        public required bool Tls { get; init; }
    }
}

/// <summary>What a proxy is, as its module says it.</summary>
internal sealed record ProxyState
{
    /// <summary>"read", "no-access" or "failed".</summary>
    public string? State { get; init; }

    public string? Error { get; init; }
    public IReadOnlyList<int>? OpenPorts { get; init; }
    public bool ApiOpen { get; init; }
    public bool LetsEncrypt { get; init; }

    /// <summary>It has a write account.</summary>
    public bool Writable { get; init; }

    public IReadOnlyList<string>? EntryPoints { get; init; }
    public IReadOnlyList<string>? CertResolvers { get; init; }
    public IReadOnlyList<string>? Middlewares { get; init; }

    /// <summary>Of an earlier change that nobody confirmed: "waiting" or "failed".</summary>
    public string? Restore { get; init; }

    public ReverseProxyReadState Read => State switch
    {
        "read" => ReverseProxyReadState.Read, "no-access" => ReverseProxyReadState.NoAccess, _ => ReverseProxyReadState.Failed
    };
}

/// <summary>What a write did.</summary>
internal sealed record ProxyWritten
{
    /// <summary>To confirm, otherwise the module puts the old file back.</summary>
    public string? Change { get; init; }

    public IReadOnlyList<ProxyNotApplied>? NotApplied { get; init; }
}

/// <summary>A site that was not written; <paramref name="Site" />: see <see cref="ProxyModules.ServiceOf" />.</summary>
internal sealed record ProxyNotApplied(string Site, string Code, string? Reason);
