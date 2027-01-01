using System.Globalization;
using System.Net;
using System.Text.Json;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Data;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>UniFi controllers of the Network report: latest readings, background re-read, reading of one controller on demand.</summary>
internal interface IUnifiReader
{
    IReadOnlyList<UnifiReadingDto> Latest { get; }
    Task RefreshAsync(CancellationToken ct);

    /// <summary>Reads a saved controller again immediately and keeps its reading; null if it does not exist.</summary>
    Task<UnifiReadingDto?> ReadNowAsync(string controllerId, CancellationToken ct);

    void Forget(string controllerId);
}

/// <summary>
///     Reading of a UniFi controller (UniFi OS or Network Application), read-only, with the "X-API-KEY" key: official
///     "Network Integration" v1 API (sites, devices, clients, site-to-site VPN), then the classic API when it answers to the same key (port
///     of wired clients: stat/sta; configured networks and VPNs: rest/networkconf). A part that was not read is reported, without failing
///     the rest. Run in the background after each reading of the Network report, never when the page opens.
/// </summary>
internal sealed class UnifiService(
    INetworkAccessStore store,
    NetworkApplianceHttp http,
    ISettingsService settings,
    TimeProvider time,
    ILogger<UnifiService> logger) : IUnifiReader, IDisposable
{
    private const int PageSize = 200;

    /// <summary>API prefixes on UniFi OS (console, "/proxy/network") then on a separately installed Network Application.</summary>
    private static readonly string[] _Prefixes = ["/proxy/network", ""];

    private readonly SemaphoreSlim _Running = new(1, 1);
    private readonly Lock _Lock = new();
    private Dictionary<string, UnifiReadingDto> _Latest = new(StringComparer.Ordinal);

    public IReadOnlyList<UnifiReadingDto> Latest
    {
        get
        {
            lock (_Lock)
                return [.. _Latest.Values];
        }
    }

    private TimeSpan Timeout => TimeSpan.FromSeconds(Math.Max(5, settings.GetInteger(ReseauSettings.UnifiTimeoutSeconds)));

    public void Dispose() => _Running.Dispose();

    public async Task RefreshAsync(CancellationToken ct)
    {
        await _Running.WaitAsync(ct);
        try
        {
            var targets = await store.GetUnifiTargetsAsync(ct);
            var readings = await BoundedReads.WhenAllAsync(targets, settings.GetInteger(ReseauSettings.ParallelReads), t => ReadAsync(t, ct), ct);
            // What happened during the reading counts: a deleted controller does not come back, a more recent on-demand reading stays.
            var still = (await store.GetUnifiTargetsAsync(ct)).Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
            lock (_Lock)
                _Latest = readings.Where(r => still.Contains(r.ControllerId))
                    .Select(r => _Latest.TryGetValue(r.ControllerId, out var current) && current.ReadAt > r.ReadAt ? current : r)
                    .ToDictionary(r => r.ControllerId, StringComparer.Ordinal);
        }
        finally
        {
            _Running.Release();
        }
    }

    public async Task<UnifiReadingDto?> ReadNowAsync(string controllerId, CancellationToken ct)
    {
        var target = (await store.GetUnifiTargetsAsync(ct)).FirstOrDefault(t => t.Id == controllerId);
        if (target is null)
            return null;
        var reading = await ReadAsync(target, ct);
        lock (_Lock)
            _Latest = new Dictionary<string, UnifiReadingDto>(_Latest, StringComparer.Ordinal) { [controllerId] = reading };
        return reading;
    }

    public void Forget(string controllerId)
    {
        lock (_Lock)
        {
            var copy = new Dictionary<string, UnifiReadingDto>(_Latest, StringComparer.Ordinal);
            copy.Remove(controllerId);
            _Latest = copy;
        }
    }

    private async Task<UnifiReadingDto> ReadAsync(UnifiTarget target, CancellationToken ct)
    {
        var reading = new UnifiReadingDto { ControllerId = target.Id, ReadAt = time.GetUtcNow() };
        try
        {
            return await ReadControllerAsync(target, reading, ct) with { ReadAt = time.GetUtcNow() };
        }
        catch (ApplianceException ex)
        {
            logger.LogInformation("Contrôleur UniFi {Controller} non lu : {Message}", target.Name, ex.Message);
            return reading with { ReadAt = time.GetUtcNow(), Error = ex.Message };
        }
    }

    private async Task<UnifiReadingDto> ReadControllerAsync(UnifiTarget target, UnifiReadingDto reading, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(target.ApiKey))
            throw new ApplianceException(Messages.Validation_Network_UnifiKey);
        var baseUrl = target.Url.TrimEnd('/');

        async Task<(HttpStatusCode Status, JsonElement Json)> GetAsync(string path)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, baseUrl + path);
            request.Headers.TryAddWithoutValidation("X-API-KEY", target.ApiKey);
            request.Headers.Accept.ParseAdd("application/json");
            var reply = await http.SendAsync(request, target.Name, target.SkipTlsVerification, Timeout, ct);
            if (!reply.IsSuccess)
                return (reply.Status, default);
            try
            {
                using var document = JsonDocument.Parse(reply.Body);
                return (reply.Status, document.RootElement.Clone());
            }
            catch (JsonException ex)
            {
                throw new ApplianceException(F(Messages.Network_Firewall_Invalid, target.Name, "JSON"), ex);
            }
        }

        // API prefix: UniFi OS first, then a separately installed Network Application.
        string? prefix = null;
        JsonElement sites = default;
        foreach (var candidate in _Prefixes)
        {
            var (status, json) = await GetAsync($"{candidate}/integration/v1/sites?limit={PageSize}");
            if (status == HttpStatusCode.OK)
            {
                (prefix, sites) = (candidate, json);
                break;
            }

            if (status != HttpStatusCode.NotFound)
                throw NetworkApplianceHttp.Failure(target.Name, new ApplianceReply(status, "", []));
        }

        if (prefix is null)
            throw NetworkApplianceHttp.Failure(target.Name, new ApplianceReply(HttpStatusCode.NotFound, "", []));
        if (UnifiParsers.Site(sites, target.Site) is not { } site)
            throw new ApplianceException(F(Messages.Network_Unifi_NoSite, target.Site, target.Name));

        var api = $"{prefix}/integration/v1/sites/{Uri.EscapeDataString(site.Id)}";
        var unread = new List<string>();

        async Task<List<JsonElement>> PagesAsync(string path, int max)
        {
            var pages = new List<JsonElement>();
            for (var offset = 0; offset < max; offset += PageSize)
            {
                // Last page trimmed: never more than "max" items read.
                var limit = Math.Min(PageSize, max - offset);
                var (status, json) = await GetAsync($"{api}/{path}?offset={offset.ToString(CultureInfo.InvariantCulture)}&limit={limit.ToString(CultureInfo.InvariantCulture)}");
                if (status != HttpStatusCode.OK)
                    throw NetworkApplianceHttp.Failure(target.Name, new ApplianceReply(status, "", []));
                pages.Add(json);
                var (count, total) = UnifiParsers.Page(json);
                if (count < limit || offset + count >= total)
                    break;
                // "Clients truncated" note for the client list only (never for the device list).
                if (offset + limit >= max && path == "clients")
                    unread.Add(F(Messages.Network_Unifi_ClientsCut, max));
            }

            return pages;
        }

        var devices = (await PagesAsync("devices", 5 * PageSize)).SelectMany(UnifiParsers.Devices).ToList();
        IReadOnlyList<UnifiClientReading> clients = (await PagesAsync("clients", (int)Math.Max(PageSize, settings.GetInteger(ReseauSettings.UnifiMaxClients))))
            .SelectMany(UnifiParsers.Clients).ToList();

        // Classic API (same key on recent versions): port of wired clients, configured networks and VPNs.
        var classic = $"{prefix}/api/s/{Uri.EscapeDataString(site.Reference)}";
        var (staStatus, sta) = await GetAsync($"{classic}/stat/sta");
        if (staStatus == HttpStatusCode.OK)
            clients = UnifiParsers.WithPorts(clients, sta);
        else
            unread.Add(F(Messages.Network_Unifi_Unread_Ports, (int)staStatus));

        IReadOnlyList<UnifiNetworkReading> networks = [];
        IReadOnlyList<TunnelReading> configured = [];
        var (confStatus, networkconf) = await GetAsync($"{classic}/rest/networkconf");
        if (confStatus == HttpStatusCode.OK)
            (networks, configured) = (UnifiParsers.Networks(networkconf), UnifiParsers.ConfiguredVpns(networkconf));
        else
            unread.Add(F(Messages.Network_Unifi_Unread_Networks, (int)confStatus));

        var (vpnStatus, vpns) = await GetAsync($"{api}/vpn/site-to-site-tunnels?limit={PageSize}");
        if (vpnStatus != HttpStatusCode.OK && configured.Count > 0)
            unread.Add(F(Messages.Network_Unifi_Unread_Vpns, (int)vpnStatus));

        return reading with
        {
            Devices = devices,
            Clients = clients,
            Networks = networks,
            Vpns = vpnStatus == HttpStatusCode.OK ? UnifiParsers.Vpns(vpns, configured) : configured,
            Unread = unread
        };
    }
}
