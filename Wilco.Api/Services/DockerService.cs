using System.Collections.Concurrent;
using Wilco.Connecteur.Ssh;
using System.Globalization;
using System.Text.Json;
using Entities.Constants;
using Entities.Interfaces;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Entities.Validation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Wilco.Api.Auth;
using Wilco.Api.Configuration;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.LinkedModules;
using Wilco.Api.Proxmox;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Security;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>Docker page and page of a host: connections, read of containers and stacks, actions, files, logs and terminal.</summary>
public interface IDockerService
{
    /// <summary>
    ///     Public key (empty as long as no connection has created it: a read creates nothing), connected hosts and VMs where Docker was seen, in
    ///     the caller's scope.
    /// </summary>
    Task<DockerOverviewDto> GetOverviewAsync(AppUser user, CancellationToken ct);

    /// <summary>wilco Docker key, created (and audited) at the first connection of a host, by whoever has the right to connect.</summary>
    Task<DockerOverviewDto> EnsureKeyAsync(AppUser user, CancellationToken ct);

    /// <summary>"Try" a connection without saving it: Docker version, stacks, host fingerprint (nothing is retained).</summary>
    Task<DockerTryDto> TryHostAsync(string datacenterId, int vmId, DockerHostRequest request, AppUser user, CancellationToken ct);

    /// <summary>
    ///     Can the key be installed through the guest agent on this VM (and is <paramref name="address" /> one of its IPs)? Otherwise the reason, on one
    ///     line (read-only, default path of the connection).
    /// </summary>
    Task<DockerAgentProbeDto> ProbeAgentAsync(string datacenterId, int vmId, string? address, CancellationToken ct);

    /// <summary>
    ///     The command of the manual procedure run as root in the VM by the QEMU agent (free command path: arming, audit);
    ///     Docker, account and sudo checked first; audited under the number of the Docker host, success and failure.
    /// </summary>
    Task<DockerTryDto> InstallKeyByAgentAsync(string datacenterId, int vmId, DockerAgentKeyRequest request, AppUser user, CancellationToken ct);

    /// <summary>
    ///     Containers of the connected hosts in scope (last read, without docker stats): global search. <paramref name="perHost" />:
    ///     a host not read in time is left out (empty list), the others are kept (Logs); null: no bound.
    /// </summary>
    Task<IReadOnlyList<DockerSearchItemDto>> SearchAsync(AppUser user, TimeSpan? perHost, CancellationToken ct);

    /// <summary>Connection of a host (created or modified, fingerprint seen by "Try" retained), then tried; audited.</summary>
    Task<DockerHostDto> SaveHostAsync(string datacenterId, int vmId, DockerHostRequest request, AppUser user, CancellationToken ct);

    /// <summary>Tries the connection ("docker version"); retains the host fingerprint the first time.</summary>
    Task<DockerHostDto> TestHostAsync(string datacenterId, int vmId, AppUser? user, CancellationToken ct);

    /// <summary>Forgets the connection and the retained fingerprint; audited. The key stays in the VM's authorized_keys. Returns the
    /// forgotten connection.</summary>
    Task<DockerHostDto> ForgetHostAsync(string datacenterId, int vmId, AppUser user, CancellationToken ct);

    /// <summary>Who keeps this host, or who may.</summary>
    Task<PlaceOfferDto> PlaceOfferAsync(string datacenterId, int vmId, AppUser user, CancellationToken ct);

    /// <summary>The host key that the machine shows to the module, to compare it: an address of this VM only, as for "Try".</summary>
    Task<PlacePrintDto> ProbePlaceAsync(string datacenterId, int vmId, PlaceProbeRequest request, AppUser user, CancellationToken ct);

    /// <summary>The key with which its module opens this host.</summary>
    Task<PlaceKeyDto> PlaceKeyAsync(string datacenterId, int vmId, PlaceKeyStep step, AppUser user, CancellationToken ct);

    Task<DockerHostDto> GetHostAsync(string datacenterId, int vmId, CancellationToken ct);

    /// <summary>"Check rights" of the host: read-only probe through the saved connection; traced like "Test".</summary>
    Task<HostRightsDto> RightsAsync(string datacenterId, int vmId, AppUser user, CancellationToken ct);

    /// <summary>
    ///     Containers and stacks of the host: the last read (background, <see cref="DockerScheduler" />) if <paramref name="refresh" /> is false
    ///     and there is one, otherwise read right away over SSH (a failure is returned in <see cref="DockerHostReadDto.Error" />).
    /// </summary>
    Task<DockerHostReadDto> ReadAsync(string datacenterId, int vmId, bool refresh, CancellationToken ct, AppUser? asker = null);

    /// <summary>Checks for updates of the host's images (read-only: local and registry digests, nothing is pulled or restarted).</summary>
    Task<DockerHostReadDto> CheckUpdatesAsync(string datacenterId, int vmId, CancellationToken ct);

    /// <summary>Single command in a running container (MCP run_docker_command): armed, limits and audit of the free command of a VM.</summary>
    Task<GuestCommandResultDto> ExecAsync(string datacenterId, int vmId, string container, string command, AppUser user, CancellationToken ct);

    /// <summary>Last lines of a container's logs (MCP docker_logs), without following; traced like a console.</summary>
    Task<string> LogsAsync(string datacenterId, int vmId, string container, int? lines, AppUser user, CancellationToken ct, long? sinceSeconds = null);

    /// <summary>Re-reads each connected host, a few at a time ("Docker: hosts read at a time"): background read.</summary>
    Task RefreshAllAsync(CancellationToken ct);

    /// <summary>
    ///     Action on a stack or a container: one-step job (banner, Operations), arming of the VM's datacenter, audit of success and
    ///     failure; <paramref name="power" />: "lifecycle" route (start, stop, reboot), otherwise "configuration";
    ///     <paramref name="bulk" />: grouped actions route ("bulk" limit), the only one to accept several containers.
    /// </summary>
    Task<JobDto> RunAsync(string datacenterId, int vmId, DockerActionRequest request, bool power, bool bulk, AppUser user, CancellationToken ct);

    /// <summary>
    ///     compose.yaml and .env in place. On a host given to its module, the values that may be secrets are hidden from an API key and from a host connected
    ///     for reading; <paramref name="whole" />: refused rather than hidden, for files that are written again.
    /// </summary>
    Task<DockerStackFilesDto> GetFilesAsync(string datacenterId, int vmId, string stack, AppUser user, CancellationToken ct, bool whole = false);

    /// <summary>"Save and apply": checked and saved, then a job (images pulled, services restarted); applied compose kept.</summary>
    Task<JobDto> ApplyAsync(string datacenterId, int vmId, string stack, DockerStackFilesRequest request, AppUser user, CancellationToken ct);

    /// <summary>Applied compose.yaml of a stack, kept by the API: the difference with the file in place.</summary>
    Task<DockerAppliedDto> GetAppliedAsync(string datacenterId, int vmId, string stack, AppUser user, CancellationToken ct);

    /// <summary>"Copy to another host": the stack recreated on that host (job), the source is not touched.</summary>
    Task<DockerDiskDto> DiskAsync(string datacenterId, int vmId, CancellationToken ct);

    Task<JobDto> CleanAsync(string datacenterId, int vmId, AppUser user, CancellationToken ct);

    /// <summary>Images of a stack before its last update, kept to roll back to them; empty if nothing is kept.</summary>
    Task<DockerPreviousDto> GetPreviousAsync(string datacenterId, int vmId, string stack, CancellationToken ct);

    /// <summary>"Roll back to the previous version": those images pinned, the services restarted (job); arming, audit.</summary>
    Task<JobDto> RevertAsync(string datacenterId, int vmId, string stack, AppUser user, CancellationToken ct);

    Task<JobDto> CopyStackAsync(string datacenterId, int vmId, DockerStackCopyRequest request, AppUser user, CancellationToken ct);

    /// <summary>compose.yaml and .env validated by docker compose config then saved; arming, audit.</summary>
    Task<DockerStackFilesDto> SaveFilesAsync(string datacenterId, int vmId, string stack, DockerStackFilesRequest request, AppUser user, CancellationToken ct);

    /// <summary>
    ///     Writes a file on an already connected Docker host (Gatus wilco.yaml); without arming: the target is visible and the caller audits.
    ///     The host must be connected, the folder must exist.
    /// </summary>
    Task WriteHostFileAsync(string datacenterId, int vmId, string path, string content, AppUser user, CancellationToken ct);

    /// <summary>
    ///     New stack: folder created in the stacks folder, compose.yaml and .env validated, then started ("up -d") in a job
    ///     whose output can be followed; arming, audit on success and on failure.
    /// </summary>
    Task<JobDto> CreateStackAsync(string datacenterId, int vmId, NewStackRequest request, AppUser user, CancellationToken ct);

    /// <summary>compose.yaml read at an http(s) address (git repository, "raw" link), size bounded like a stack file.</summary>
    Task<ComposeUrlDto> FetchComposeAsync(string datacenterId, int vmId, string url, CancellationToken ct);

    /// <summary>Single-use session of the live logs (stack or container) or of the terminal of a container (audited).</summary>
    Task<DockerSessionDto> OpenSessionAsync(string datacenterId, int vmId, DockerTargetKind kind, string name, bool terminal, AppUser user, CancellationToken ct);

    /// <summary>Session opened but never connected (window closed during opening): removed; another person's or unknown: nothing.</summary>
    bool AbandonSession(string datacenterId, int vmId, string sessionId, AppUser user);
}

/// <summary>
///     Docker over SSH: one ed25519 key for all of wilco (private key encrypted in the database, never returned), put by the administrator
///     in the authorized_keys of an account of the docker group of each VM; the host fingerprint is retained at the first connection then
///     required. Any action that modifies a host goes through the arming of the datacenter of its VM and is audited (success and failure); each action on
///     a stack or a container is a job followed like the others.
/// </summary>
internal sealed partial class DockerService(
    IDbContextFactory<WilcoDbContext> contexts,
    IEncryptionService encryption,
    SecretsIntegrations secrets,
    IDatacenterRepository datacenters,
    IInventoryService inventory,
    IGuestServicesService services,
    INetworkService network,
    IProxmoxClientFactory clients,
    IJobRunner jobs,
    IDockerShell shell,
    DockerModules modules,
    IAuditService audit,
    IAccessContext access,
    ISettingsService settings,
    DockerSessionStore sessions,
    DockerWebProbe webs,
    IReadProgress reads,
    IOptions<WilcoOptions> options,
    IHttpClientFactory http,
    IComposeNetwork composeNetwork,
    IGuestCommandService guestCommands,
    IGuestCommandShell commandShell,
    OwnContainer own,
    ModuleServers servers,
    IHttpContextAccessor requests,
    TimeProvider time,
    ILogger<DockerService> logger) : IDockerService
{
    /// <summary>Containers of the last successful read of each host (datacenter, VM): global search without re-reading over SSH.</summary>
    private readonly ConcurrentDictionary<(string DatacenterId, int VmId), IReadOnlyList<DockerContainerDto>> _Known = new();

    /// <summary>Last complete read of each host (with docker stats): served to the pages without waiting for SSH.</summary>
    private readonly ConcurrentDictionary<(string DatacenterId, int VmId), DockerHostReadDto> _Reads = new();

    /// <summary>
    ///     Generation of each host's connection, changed by "Save" and "Forget": a read started before is neither
    ///     retained nor written into the state of the new connection.
    /// </summary>
    private readonly ConcurrentDictionary<(string DatacenterId, int VmId), long> _Generations = new();

    private long Generation((string DatacenterId, int VmId) key) => _Generations.GetValueOrDefault(key);

    /// <summary>Connection changed or forgotten: retained reads forgotten, those in progress will not be retained.</summary>
    private void Invalidate((string DatacenterId, int VmId) key)
    {
        _Generations.AddOrUpdate(key, 1, (_, generation) => generation + 1);
        _Known.TryRemove(key, out _);
        _Reads.TryRemove(key, out _);
        _Updates.TryRemove(key, out _);
    }

    /// <summary>
    ///     End of an action on the host (Roll back, Reboot, Update…): the kept read, or the one taken in the middle of "up -d", is no longer
    ///     served; the page re-reads the host (no more passing "1 / 2 running"). The search keeps its containers.
    /// </summary>
    private void ForgetRead((string DatacenterId, int VmId) key)
    {
        _Generations.AddOrUpdate(key, 1, (_, generation) => generation + 1);
        _Reads.TryRemove(key, out _);
    }

    /// <summary>Retains a read if the connection has not changed since it started (nor during it: it is then removed).</summary>
    private bool Keep<T>(ConcurrentDictionary<(string DatacenterId, int VmId), T> cache, (string DatacenterId, int VmId) key, long generation, T value)
        where T : class
    {
        if (Generation(key) != generation)
            return false;
        cache[key] = value;
        if (Generation(key) == generation)
            return true;
        cache.TryRemove(new KeyValuePair<(string DatacenterId, int VmId), T>(key, value));
        return false;
    }

    public async Task<DockerOverviewDto> GetOverviewAsync(AppUser user, CancellationToken ct)
    {
        DockerKeyRow? key;
        await using (var keys = await contexts.CreateDbContextAsync(ct))
            key = await keys.DockerKeys.AsNoTracking().OrderBy(k => k.Id).FirstOrDefaultAsync(ct);
        var scope = access.Scope(Capabilities.Infrastructure);
        List<DockerHostRow> rows;
        Dictionary<string, string> waiting;
        await using (var db = await contexts.CreateDbContextAsync(ct))
        {
            rows = await db.DockerHosts.AsNoTracking().ToListAsync(ct);
            waiting = await db.AllWaitingAsync(HostKeys.Dockers, ct);
        }

        var hosts = new List<DockerHostDto>();
        var all = await datacenters.GetAllAsync(ct);
        foreach (var datacenter in all.Where(d => scope.TouchesDatacenter(d.Id)))
        {
            var mine = rows.Where(r => r.DatacenterId == datacenter.Id).ToList();
            if (mine.Count == 0)
                continue;
            var guests = await GuestsAsync(datacenter, ct);
            foreach (var row in mine)
            {
                var guest = guests?.FirstOrDefault(g => g.VmId == row.VmId);
                // Unreadable VM (datacenter unreachable): shown if the person sees the whole datacenter.
                if (guest is null ? scope.CoversDatacenter(datacenter.Id) : scope.CoversGuest(datacenter.Id, row.VmId, guest.Pool))
                    hosts.Add(ToDto(row, datacenter, guest?.Name) with
                    {
                        HostKeyUnconfirmed = row.HostKey is { } kept && waiting.GetValueOrDefault(HostKeys.Docker(row.DatacenterId, row.VmId)) == kept,
                        GuestType = guest?.Type ?? GuestType.Qemu, Pool = guest?.Pool, Node = guest?.Node ?? "", CpuUsage = guest is { IsRunning: true } ? guest.CpuUsage : null, CpuPeak = guest?.CpuPeak, MemPeak = guest?.MemPeak, MemUsed = guest?.MemUsed ?? 0, MemTotal = guest?.MemTotal ?? 0, CpuCores = guest?.CpuCores
                    });
            }
        }

        var connected = rows.Select(r => (r.DatacenterId, r.VmId)).ToHashSet();
        var candidates = (await services.GetAllAsync(ct))
            .SelectMany(dc => dc.Guests.Where(g => (g.Containers > 0 || g.DockerProject is not null) && !connected.Contains((dc.DatacenterId, g.VmId)))
                .Select(g => new DockerCandidateDto
                {
                    DatacenterId = dc.DatacenterId, DatacenterName = dc.DatacenterName, VmId = g.VmId, VmName = g.Name, GuestType = g.Type, Address = g.Address,
                    Protection = all.FirstOrDefault(d => d.Id == dc.DatacenterId)?.Protection ?? DatacenterProtection.Test,
                    Containers = g.Containers, Project = g.DockerProject, Projects = g.DockerProjects
                }))
            .OrderBy(c => c.DatacenterName, StringComparer.CurrentCulture).ThenBy(c => c.VmName, StringComparer.CurrentCulture).ToList();

        return new DockerOverviewDto
        {
            PublicKey = key?.PublicKey ?? "", KeyFingerprint = key?.Fingerprint ?? "", StacksDir = settings.GetText(DockerSettings.StacksDir),
            Simulated = options.Value.SimulatedDocker,
            Hosts = [.. hosts.OrderBy(h => h.DatacenterName, StringComparer.CurrentCulture).ThenBy(h => h.VmName, StringComparer.CurrentCulture)],
            Candidates = candidates,
            Datacenters = [.. all.Where(d => scope.TouchesDatacenter(d.Id)).Select(d => d.ToRef())]
        };
    }

    public async Task<DockerOverviewDto> EnsureKeyAsync(AppUser user, CancellationToken ct)
    {
        var key = await KeyAsync(user, ct);
        return new DockerOverviewDto
        {
            PublicKey = key.PublicKey, KeyFingerprint = key.Fingerprint, StacksDir = settings.GetText(DockerSettings.StacksDir),
            Simulated = options.Value.SimulatedDocker
        };
    }

    public async Task<DockerTryDto> TryHostAsync(string datacenterId, int vmId, DockerHostRequest request, AppUser user, CancellationToken ct)
    {
        if (DockerValidator.Host(request) is { } error)
            throw ApiException.Validation(error);
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        var address = request.Address.Trim();
        var tried = F(Messages.Docker_Audit_Tried, request.User.Trim(), address, request.Port);
        await EnsureVmAddressAsync(context, address, tried, user, ct);
        var saved = await SavedHostAsync(context.Datacenter.Id, vmId, ct);
        if (await TryByModuleAsync(context, saved, request, user, ct) is { } shown)
        {
            await LogTryAsync(shown.HostKey, shown.Error);
            return shown;
        }

        await KeyAsync(user, ct);
        // Same machine as the saved connection: its fingerprint is required; otherwise, first connection.
        var sameHost = saved is not null && string.Equals(saved.Address, address, StringComparison.OrdinalIgnoreCase) && saved.Port == request.Port;
        var row = new DockerHostRow
        {
            DatacenterId = context.Datacenter.Id, VmId = vmId, Address = address, Port = request.Port, User = request.User.Trim(),
            StacksDir = request.StacksDir.Trim().TrimEnd('/'), HostKey = sameHost ? saved!.HostKey : null,
            Access = request.Access ?? saved?.Access ?? DockerAccessLevel.ReadWrite
        };
        DockerRun? run = null;
        try
        {
            run = await ExecuteAsync(row, context.Guest.Name, DockerCommands.Check(), null, null, ct, pin: false);
        }
        finally
        {
            // "Try" opens an SSH session: audited, success as well as failure (cut included).
            await LogTryAsync(run?.HostKey, run is null ? F(Messages.Docker_Interrupted, tried) : run.Error);
        }

        var (version, stacks) = DockerOutput.Check(run.Output);
        return new DockerTryDto { Version = run.Error is null ? version : null, Stacks = stacks, HostKey = run.HostKey, Error = run.Error };

        Task LogTryAsync(string? seen, string? failure) => audit.LogAsync(user, AuditActions.DockerHost, AuditEntityTypes.VirtualMachine,
            vmId.ToString(CultureInfo.InvariantCulture), new AuditContext
            {
                EntityName = context.Guest.Name, Datacenter = context.Datacenter, Success = failure is null,
                Detail = AuditDetail.Verbatim(tried + (seen is null ? "" : $" ({seen})")) + (failure is null ? null : AuditDetail.Of(nameof(Messages.Words_Semicolon)) + failure)
            });
    }

    /// <summary>
    ///     The SSH address must be an IP of this VM, and of it alone (<see cref="DockerRules.IsKnownAddress" />): Network report, service
    ///     read, then QEMU agent (or container interfaces) and cloud-init re-read. A refusal is audited then returned (400).
    /// </summary>
    private async Task EnsureVmAddressAsync(GuestContext context, string address, string what, AppUser user, CancellationToken ct)
    {
        if (await AddressRefusalAsync(context, address, ct) is not { } refusal)
            return;
        await audit.LogAsync(user, AuditActions.DockerHost, AuditEntityTypes.VirtualMachine, context.Guest.VmId.ToString(CultureInfo.InvariantCulture),
            new AuditContext { EntityName = context.Guest.Name, Datacenter = context.Datacenter, Success = false, Detail = AuditDetail.Failure(what, refusal) });
        throw ApiException.Validation(refusal);
    }

    /// <summary>Reason for refusing <paramref name="address" /> (not an IP of this VM, or that of another), null if it really belongs to it.</summary>
    private async Task<string?> AddressRefusalAsync(GuestContext context, string address, CancellationToken ct)
    {
        var vmId = context.Guest.VmId;
        var datacenterId = context.Datacenter.Id;
        var report = network.LatestGuestIps(datacenterId);
        var mine = report.Where(g => g.VmId == vmId).SelectMany(g => g.Ips).ToList();
        // Other VMs of all datacenters (cached reads, no call to Proxmox) and other saved Docker hosts.
        var others = new List<string>();
        foreach (var datacenter in await datacenters.GetAllAsync(ct))
            others.AddRange(network.LatestGuestIps(datacenter.Id).Where(g => datacenter.Id != datacenterId || g.VmId != vmId).SelectMany(g => g.Ips));
        await using (var db = await contexts.CreateDbContextAsync(ct))
            others.AddRange(await db.DockerHosts.AsNoTracking().Where(h => h.DatacenterId != datacenterId || h.VmId != vmId).Select(h => h.Address).ToListAsync(ct));
        if (services.GetGuest(context.Datacenter.Id, vmId)?.Address is { Length: > 0 } seen)
            mine.Add(seen);
        if (!DockerRules.IsKnownAddress(address, mine, others))
            mine.AddRange(await LiveAddressesAsync(context, ct));
        if (DockerRules.IsKnownAddress(address, mine, others))
            return null;

        var known = DockerRules.KnownAddresses(mine, others);
        return F(Messages.Docker_AddressUnknown, address, context.Guest.Name, known.Count > 0 ? string.Join(", ", known) : Messages.Docker_AddressNone);
    }

    /// <summary>IPs read on Proxmox: cloud-init (ipconfigN), then QEMU agent or container interfaces (docker0, br-… bridges excluded).</summary>
    private async Task<IReadOnlyList<string>> LiveAddressesAsync(GuestContext context, CancellationToken ct)
    {
        var reader = clients.CreateReader(context.Datacenter);
        var timeout = settings.AgentTimeout();
        var list = new List<string>();
        try
        {
            list.AddRange(NetworkParsers.CloudInitIps(PveJson.TextMap(await reader.GetAsync<JsonElement>($"{context.Path}/config", ct: ct))));
            if (context.Guest.IsRunning)
            {
                var live = context.Guest.Type == GuestType.Lxc
                    ? GuestIpParser.AddressesFromLxc(await reader.GetAsync<JsonElement>($"{context.Path}/interfaces", null, timeout, ct))
                    : GuestIpParser.AddressesFromAgent(await reader.GetAsync<JsonElement>($"{context.Path}/agent/network-get-interfaces", null, timeout, ct));
                list.AddRange(live.Where(a => !DockerRules.IsBridgeInterface(a.Interface)).Select(a => a.Address));
            }
        }
        catch (Exception ex) when (ex is ProxmoxApiException or HttpRequestException or ApiException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            // Agent stopped, right missing: only the IPs already read count.
            logger.LogDebug("Docker : IP de {Guest} illisibles ({Message})", context.DisplayName, ex.Message);
        }

        return list;
    }

    public async Task<IReadOnlyList<DockerSearchItemDto>> SearchAsync(AppUser user, TimeSpan? perHost, CancellationToken ct)
    {
        var overview = await GetOverviewAsync(user, ct);
        using var gate = new SemaphoreSlim((int)Math.Max(1, settings.GetInteger(DockerSettings.Parallel)));
        var lists = await Task.WhenAll(overview.Hosts.Where(h => h.State == DockerHostState.Connected).Select(async host =>
        {
            if (!_Known.TryGetValue((host.DatacenterId, host.VmId), out var containers))
            {
                // The bound runs from the wait for the turn: an unreachable host does not hold up the others.
                using var bound = CancellationTokenSource.CreateLinkedTokenSource(ct);
                if (perHost is { } limit)
                    bound.CancelAfter(limit);
                var waited = false;
                try
                {
                    await gate.WaitAsync(bound.Token);
                    waited = true;
                    var (_, row, name) = await HostAsync(host.DatacenterId, host.VmId, bound.Token);
                    containers = (await ReadHostAsync(row, name, false, null, bound.Token)).Containers;
                }
                catch (ApiException ex)
                {
                    logger.LogInformation("Docker : conteneurs de {Host} illisibles pour la recherche : {Message}", host.VmName, ex.Message);
                    containers = [];
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    logger.LogInformation("Docker : conteneurs de {Host} non lus dans le délai, laissés de la recherche", host.VmName);
                    containers = [];
                }
                finally
                {
                    if (waited)
                        gate.Release();
                }
            }

            return containers.Select(c => new DockerSearchItemDto
            {
                DatacenterId = host.DatacenterId, DatacenterName = host.DatacenterName, VmId = host.VmId, VmName = host.VmName, Name = c.Name, Stack = c.Stack,
                Image = c.Image, IsRunning = c.IsRunning
            });
        }));
        return [.. lists.SelectMany(l => l)];
    }

    private static string StacksFolder(string typed) => typed.Trim().TrimEnd('/');

    /// <summary>
    ///     The files of this folder say what runs in the VM: another one than the saved one, or than the one of the settings for a new host, asks for the right
    ///     of a free command (<see cref="GuestCommandRight" />).
    /// </summary>
    private void EnsureMayChooseFolder(GuestContext context, DockerHostRow? saved, string asked)
    {
        if (StacksFolder(asked) != StacksFolder(saved?.StacksDir ?? settings.GetText(DockerSettings.StacksDir))
            && access.GuestCommandRefusal(requests.HttpContext, context) is { } refusal)
            throw refusal;
    }

    public async Task<DockerHostDto> SaveHostAsync(string datacenterId, int vmId, DockerHostRequest request, AppUser user, CancellationToken ct)
    {
        if (DockerValidator.Host(request) is { } error)
            throw ApiException.Validation(error);
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        var (address, login, dir) = (request.Address.Trim(), request.User.Trim(), StacksFolder(request.StacksDir));
        var saved = await SavedHostAsync(context.Datacenter.Id, vmId, ct);
        EnsureMayChooseFolder(context, saved, dir);
        await EnsureVmAddressAsync(context, address, F(Messages.Docker_Audit_Connected, login, address, request.Port, dir), user, ct);
        await KeyAsync(user, ct);
        var byModule = await ByModuleAsync(context, saved, request, user, ct);
        // Its module has just taken what was typed: the row follows, whoever left.
        if (byModule is not null)
            ct = CancellationToken.None;
        var (code, prove, confirmed) = byModule is { Keeper: { } keeper }
            ? await servers.AddAsync(user, ModuleServers.Docker, keeper, byModule.Settings,
                async () => (PlaceRecord(context.Datacenter.Id, vmId), await WriteAsync()), _ => EraseHostAsync(context.Datacenter.Id, vmId))
            : await WriteAsync();

        async Task<(OperationCode Code, bool Prove, bool Confirmed)> WriteAsync()
        {
            await using var db = await contexts.CreateDbContextAsync(ct);
            var row = await db.DockerHosts.FirstOrDefaultAsync(h => h.DatacenterId == context.Datacenter.Id && h.VmId == vmId, ct);
            var gesture = OperationCodes.DockerHostGestures.Save(row is not null);
            // Level: never raised by saving without proof (MCP, screen), only by a successful installation or the write trial. The key of a module has the
            // level that this module was asked for.
            var (level, raised) = byModule is null ? DockerAgentRules.SavedLevel(request.Access, row?.Access) : (request.Access ?? DockerAccessLevel.ReadWrite, false);
            if (row is null)
            {
                row = new DockerHostRow
                {
                    DatacenterId = context.Datacenter.Id, VmId = vmId, Address = address, User = login, StacksDir = dir, CreatedAt = time.GetUtcNow(),
                    CreatedBy = user.Email
                };
                db.DockerHosts.Add(row);
            }
            else
            {
                // Different address: different machine, the retained fingerprint is no longer valid.
                if (!string.Equals(row.Address, address, StringComparison.OrdinalIgnoreCase) || row.Port != request.Port)
                    row.HostKey = null;
                (row.Address, row.User, row.StacksDir) = (address, login, dir);
            }

            // Fingerprint seen by "Try": retained (first connection, or different machine), then required.
            var known = row.HostKey;
            row.HostKey = byModule?.HostKey ?? row.HostKey ?? request.HostKey;
            // Compared by a person, never by an API key nor by the application: the actions wait for it.
            var compared = request.HostKeyConfirmed && user.IsPerson && row.HostKey is not null && request.HostKey == row.HostKey;
            row.Port = request.Port;
            // Level set (agent or by hand): "Read" then refuses any write action, here as on the host (read script).
            row.Access = level;
            row.State = DockerHostState.Pending;
            row.Error = null;
            var machine = HostKeys.Docker(context.Datacenter.Id, vmId);
            if (row.HostKey is { } key && known is null && !compared)
                await db.UpsertAsync(machine, key, time, "", ct);
            else
                await db.SaveChangesAsync(ct);
            // Traced once: when it waited, or when it is new.
            return (gesture, raised, compared && (await db.ConfirmAsync(machine, row.HostKey!, ct) || known != row.HostKey));
        }

        // Different machine, account or folder: the containers read on the old one are no longer served (search, page).
        Invalidate((context.Datacenter.Id, vmId));
        // Raise requested: "Read and written" only if the write trial passes (the read script refuses it, so does an account outside the docker group).
        if (prove)
        {
            var (_, probe, probeName) = await HostAsync(datacenterId, vmId, ct);
            probe.Access = DockerAccessLevel.ReadWrite;
            if ((await ExecuteAsync(probe, probeName, DockerCommands.Check(), null, null, ct)).Error is null)
                await SetAccessAsync(context.Datacenter.Id, vmId, DockerAccessLevel.ReadWrite, ct);
        }

        await audit.LogAsync(user, AuditActions.DockerHost, AuditEntityTypes.VirtualMachine, vmId.ToString(CultureInfo.InvariantCulture),
            new AuditContext
            {
                EntityName = context.Guest.Name, Datacenter = context.Datacenter, Code = code, Detail = AuditDetail.Of(nameof(Messages.Docker_Audit_Connected), login, address, request.Port, dir)
                         + (confirmed ? AuditDetail.Verbatim(" · ") + AuditDetail.Of(nameof(Messages.Docker_Audit_HostKeyConfirmed), request.HostKey) : null)
            });
        return await TestHostAsync(datacenterId, vmId, null, ct);
    }

    public async Task<DockerHostDto> TestHostAsync(string datacenterId, int vmId, AppUser? user, CancellationToken ct)
    {
        var (datacenter, row, name) = await HostAsync(datacenterId, vmId, ct);
        var error = await CheckAsync(row, name, ct);
        await RememberAsync(row, error, ct);
        // "Test" (SSH session, fingerprint retained): traced, failure included; the test that follows a connection is already traced with it.
        if (user is not null)
        {
            var tested = AuditDetail.Of(nameof(Messages.Docker_Audit_Tested), row.User, row.Address, row.Port);
            await audit.LogAsync(user, AuditActions.DockerHost, AuditEntityTypes.VirtualMachine, vmId.ToString(CultureInfo.InvariantCulture),
                new AuditContext
                {
                    EntityName = name, Datacenter = datacenter, Code = OperationCodes.DockerHostGestures.Test, Success = error is null,
                    Detail = error is null ? tested : AuditDetail.Failure(tested, error)
                });
        }

        return ToDto(row, datacenter, name) with { HostKeyUnconfirmed = await UnconfirmedAsync(row, ct) };
    }

    /// <summary>Why Docker does not answer there; null: it does.</summary>
    private async Task<string?> CheckAsync(DockerHostRow row, string name, CancellationToken ct)
    {
        if (await FromModuleAsync(row, null, async module =>
            {
                await module.CheckAsync(ct);
                return true;
            }, ct) is { } told)
            return told.Error;
        var run = await ExecuteAsync(row, name, DockerCommands.Check(), null, null, ct);
        // Read-only: the host script reads a different stacks folder from the saved one until the installation is run again.
        return run.Error is null && row.Access == DockerAccessLevel.Read && DockerReadRules.StaleDir(row.StacksDir, run.Output)
            ? F(Messages.Docker_ReadDirChanged, name)
            : run.Error;
    }

    public async Task<DockerHostDto> ForgetHostAsync(string datacenterId, int vmId, AppUser user, CancellationToken ct)
    {
        var (datacenter, row, name) = await HostAsync(datacenterId, vmId, ct);
        var record = PlaceRecord(row.DatacenterId, vmId);
        // Refused by its module: nothing is forgotten.
        var removal = await servers.RemoveAsync(user, ModuleServers.Docker, record, ct);
        await EraseHostAsync(row.DatacenterId, vmId);
        // In the settings of its module, it keeps it: connected again, this VM would otherwise go back to the client of the core from a page.
        if (removal.IsDone)
            await servers.ForgetAsync(ModuleServers.Docker, record);
        Invalidate((row.DatacenterId, vmId));

        await audit.LogAsync(user, AuditActions.DockerHost, AuditEntityTypes.VirtualMachine, vmId.ToString(CultureInfo.InvariantCulture),
            new AuditContext
            {
                EntityName = name, Datacenter = datacenter, Code = OperationCodes.DockerHostGestures.Forget,
                Detail = removal.Told(AuditDetail.Of(nameof(Messages.Docker_Audit_Forgotten), row.User, row.Address, row.HostKey ?? "-"))
            });
        return ToDto(row, datacenter, name);
    }

    private async Task EraseHostAsync(string datacenterId, int vmId)
    {
        await using var db = await contexts.CreateDbContextAsync();
        await db.DockerHosts.Where(h => h.DatacenterId == datacenterId && h.VmId == vmId).ExecuteDeleteAsync();
        await db.ForgetAsync(HostKeys.Docker(datacenterId, vmId), CancellationToken.None);
    }

    public async Task<DockerHostDto> GetHostAsync(string datacenterId, int vmId, CancellationToken ct)
    {
        var (datacenter, row, name) = await HostAsync(datacenterId, vmId, ct);
        return ToDto(row, datacenter, name) with
        {
            Pool = (await GuestsAsync(datacenter, ct))?.FirstOrDefault(g => g.VmId == vmId)?.Pool, HostKeyUnconfirmed = await UnconfirmedAsync(row, ct)
        };
    }

    public async Task<DockerHostReadDto> ReadAsync(string datacenterId, int vmId, bool refresh, CancellationToken ct, AppUser? asker = null)
    {
        // Generation noted before reading the connection: "Forget" or "Save" during the read makes it obsolete.
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var generation = Generation((datacenter.Id, vmId));
        var (_, row, name) = await HostAsync(datacenter, vmId, ct);
        if (!refresh && _Reads.TryGetValue((row.DatacenterId, vmId), out var last))
            return last;
        // Host VM stopped (Proxmox knows it): neither SSH nor a "failed" every minute, a read that says "stopped VM"; the containers of the
        // last read stay shown, greyed out.
        if ((await GuestsAsync(datacenter, ct))?.FirstOrDefault(g => g.VmId == vmId) is { } host && DockerDatacenterRules.IsStopped(host))
        {
            var stopped = DockerDatacenterRules.WithLast(new DockerHostReadDto
            {
                DatacenterId = row.DatacenterId, VmId = vmId, ReadAt = time.GetUtcNow(), Stopped = true,
                Error = host.Type == GuestType.Lxc ? Messages.Docker_HostStoppedCt : Messages.Docker_HostStopped
            }, _Reads.GetValueOrDefault((row.DatacenterId, vmId)));
            Keep(_Reads, (row.DatacenterId, vmId), generation, stopped);
            return stopped;
        }

        var (containers, stacks, error) = await ReadHostAsync(row, name, true, asker, ct, generation);
        // Host that became unreadable: its containers from the last successful read stay shown, greyed out.
        var read = DockerDatacenterRules.WithLast(new DockerHostReadDto
        {
            DatacenterId = row.DatacenterId, VmId = vmId, ReadAt = time.GetUtcNow(), Error = error, Containers = containers, Stacks = stacks
        }, _Reads.GetValueOrDefault((row.DatacenterId, vmId)));
        read = WithUpdates(read);
        if (Keep(_Reads, (row.DatacenterId, vmId), generation, read))
            await RememberAsync(row, error, ct);
        return read;
    }

    /// <summary>Result of the last update check per host: kept in memory, recalled at each read.</summary>
    private readonly ConcurrentDictionary<(string DatacenterId, int VmId), (IReadOnlyList<DockerImageCheck> Checks, DateTimeOffset At)> _Updates = new();

    private void ForgetUpdates((string DatacenterId, int VmId) key, IEnumerable<string> images)
    {
        if (_Updates.TryGetValue(key, out var found))
            _Updates[key] = (DockerUpdateRules.Without(found.Checks, images), found.At);
    }

    private DockerHostReadDto WithUpdates(DockerHostReadDto read) =>
        _Updates.TryGetValue((read.DatacenterId, read.VmId), out var found)
            ? read with { UpdatableStacks = DockerUpdateRules.Stacks(read.Containers, found.Checks), UpdatesCheckedAt = found.At }
            : read;

    public async Task<DockerHostReadDto> CheckUpdatesAsync(string datacenterId, int vmId, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        // Generation noted before the script: "Forget" or "Save" during the check makes its read obsolete.
        var generation = Generation((datacenter.Id, vmId));
        var (_, row, name) = await HostAsync(datacenter, vmId, ct);
        var read = await ReadAsync(datacenter.Id, vmId, false, ct);
        if (read.Error is not null)
            return read;
        var (images, seconds) = (DockerUpdateRules.Images(read.Containers), settings.GetInteger(DockerSettings.UpdateCheckSeconds));
        if (await FromModuleAsync(row, null, module => module.UpdatesAsync(images, seconds, ct), ct) is not var (checks, error))
        {
            var run = await ExecuteAsync(row, name, DockerCommands.CheckUpdates(images, (int)seconds), null, null, ct);
            (checks, error) = (DockerUpdateRules.Parse(run.Output), run.Error);
        }

        if (error is not null)
            return read with { Error = error };
        if (Generation((row.DatacenterId, vmId)) != generation)
            return read;
        _Updates[(row.DatacenterId, vmId)] = (checks!, time.GetUtcNow());
        // The most recent read (re-read by RefreshAllAsync during the script) receives the updates, not the one from before the script.
        var latest = _Reads.GetValueOrDefault((row.DatacenterId, vmId)) ?? read;
        read = WithUpdates(latest);
        Keep(_Reads, (row.DatacenterId, vmId), generation, read);
        return read;
    }

    public async Task RefreshAllAsync(CancellationToken ct)
    {
        List<DockerHostRow> rows;
        await using (var db = await contexts.CreateDbContextAsync(ct))
            rows = await db.DockerHosts.AsNoTracking().ToListAsync(ct);
        foreach (var gone in _Reads.Keys.Except(rows.Select(r => (r.DatacenterId, r.VmId))))
            _Reads.TryRemove(gone, out _);
        // Updates seen for a forgotten host: never reapplied to another machine with the same number.
        foreach (var gone in _Updates.Keys.Except(rows.Select(r => (r.DatacenterId, r.VmId))))
            _Updates.TryRemove(gone, out _);
        using var gate = new SemaphoreSlim((int)Math.Max(1, settings.GetInteger(DockerSettings.Parallel)));
        reads.Begin(Messages.Reads_Docker, Messages.Reads_DockerUnit, rows.Count);
        await Task.WhenAll(rows.Select(async row =>
        {
            await gate.WaitAsync(ct);
            try
            {
                // Bound of "Docker: action duration": a frozen host (dockerd, dead NFS mount, paused VM) no longer blocks the round of
                // all the others, nor the following rounds; it is re-read at the next round.
                using var bound = CancellationTokenSource.CreateLinkedTokenSource(ct);
                bound.CancelAfter(TimeSpan.FromMinutes(Math.Max(1, settings.GetInteger(DockerSettings.ActionMinutes))));
                await ReadAsync(row.DatacenterId, row.VmId, true, bound.Token);
            }
            // Host or datacenter gone, database unavailable: the other hosts are read anyway, new attempt at the next round.
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                logger.LogWarning(ex, "Docker : lecture en fond de {DatacenterId}/{VmId} en échec", row.DatacenterId, row.VmId);
            }
            finally
            {
                gate.Release();
                reads.Step(Messages.Reads_Docker);
            }
        }));
    }

    /// <summary>
    ///     Read of a host: containers and stacks, or the reason of a failure; without <paramref name="stats" /> (before an action, a session),
    ///     without the 2 s of docker stats. Retained for the global search. <paramref name="asker" />: see <see cref="DockerModules.OfAsync" />, never null in a job.
    /// </summary>
    private async Task<(IReadOnlyList<DockerContainerDto> Containers, IReadOnlyList<DockerStackDto> Stacks, string? Error)> ReadHostAsync(DockerHostRow row,
        string name, bool stats, AppUser? asker, CancellationToken ct, long? generation = null, DockerRepair? repair = null)
    {
        var started = generation ?? Generation((row.DatacenterId, row.VmId));
        if (await FromModuleAsync(row, asker, module => module.ReadAsync(stats, ct), ct) is var (read, unread))
        {
            if (unread is not null)
                return ([], [], unread);
            var shown = await webs.MarkAsync(row.Address, read.Containers, stats, ct);
            Keep(_Known, (row.DatacenterId, row.VmId), started, shown);
            return (shown, read.Stacks, null);
        }

        var run = await ExecuteAsync(row, name, DockerCommands.Read(row.StacksDir, stats), null, null, ct, repair: repair);
        if (run.Error is not null)
            return ([], [], run.Error);
        foreach (var end in _ToEnd.Where(e => e.Value == (row.DatacenterId, row.VmId)).Select(e => e.Key).ToList())
            if (_ToEnd.TryRemove(end, out _))
                _ = EndTerminalAsync(row, name, end);
        var raw = DockerOutput.Split(run.Output);
        var containers = DockerOutput.WithDisplayImages(DockerOutput.WithImages(DockerOutput.WithStats(DockerOutput.Containers(raw.Containers), DockerOutput.Stats(raw.Stats)), DockerOutput.Images(raw.Images)), DockerOutput.ImageTags(raw.Images));
        // Web interface of the published ports: tried on a full read (page, background), taken over as is before an action.
        containers = await webs.MarkAsync(row.Address, containers, stats, ct);
        Keep(_Known, (row.DatacenterId, row.VmId), started, containers);
        var stacks = DockerOutput.Stacks(raw.Stacks, containers, raw.ComposeFiles, DockerOutput.WorkingDirs(raw.Containers), DockerOutput.ConfigFiles(raw.Containers));
        // Full read (page, background): "compose changed" based on the kept applied compose.
        return (containers, stats ? await MarkChangedAsync(row, stacks, raw.Sums, ct) : stacks, null);
    }

    /// <summary>What the module of this host answers, or why it does not: told as it is, never asked directly. Null: this host has no module.</summary>
    private async Task<(T? Read, string? Error)?> FromModuleAsync<T>(DockerHostRow row, AppUser? asker, Func<DockerModule, Task<T>> read, CancellationToken ct)
    {
        try
        {
            return await modules.OfAsync(row, asker, ct) is { } module ? (await read(module), null) : null;
        }
        catch (ApiException error)
        {
            return (default, ModuleErrors.Told(error));
        }
    }

    /// <summary>
    ///     A host given to its module, saved here or not: its module acts on it, or nobody. Never a way back to the client of the core, but for a change that
    ///     <paramref name="asker" />, a key or a job, cannot sign (<see cref="DockerModules.ToChangeAsync" />). What is worth root there has no
    ///     <paramref name="asker" />. Null: this client goes on.
    /// </summary>
    private async Task<string?> GivenRefusalAsync(string datacenterId, int vmId, string name, CancellationToken ct, AppUser? asker = null)
    {
        try
        {
            return await modules.IsGivenAsync(datacenterId, vmId, asker, ct) ? F(Messages.Docker_NotByModule, name) : null;
        }
        catch (ApiException gone)
        {
            return ModuleErrors.Told(gone);
        }
    }

    /// <summary>
    ///     One command on the host: key decrypted, fingerprint retained at the first connection (unless <paramref name="pin" /> is false: "Try"),
    ///     exit code checked. A connection error, a host key error or a non-zero code is returned in <see cref="DockerRun.Error" />.
    ///     <paramref name="keep" /> false (live logs): the output is not kept, only handed to <paramref name="onLines" />. <paramref name="asker" />: who
    ///     asks for a change, see <see cref="GivenRefusalAsync" />.
    /// </summary>
    private async Task<DockerRun> ExecuteAsync(DockerHostRow row, string name, DockerCommand command, string? input,
        Func<IReadOnlyList<string>, Task>? onLines, CancellationToken ct, bool keep = true, bool pin = true, DockerRepair? repair = null, AppUser? asker = null)
    {
        var output = new List<string>();
        var megabytes = settings.GetInteger(DockerSettings.OutputMegabytes);
        var (cap, kept, full) = (DockerOutputLimit.Characters(megabytes), 0L, false);
        async Task KeepAsync(IReadOnlyList<string> lines)
        {
            if (keep && !full)
            {
                lock (output)
                {
                    kept += lines.Sum(l => (long)l.Length + 1);
                    // Read too large: cut; output of an action: the rest is no longer kept (the job still shows it).
                    if (kept > cap && command.Verb is not (DockerVerb.Action or DockerVerb.CreateStack))
                        throw new InvalidDataException($"sortie de plus de {megabytes} Mo");
                    full = kept > cap;
                    if (!full)
                        output.AddRange(lines);
                }
            }

            if (onLines is not null)
                await onLines(lines);
        }

        if (await GivenRefusalAsync(row.DatacenterId, row.VmId, name, ct, asker) is { } given)
        {
            logger.LogWarning("Docker, {Vm} : {Verb} refusé, hôte confié à son module", name, command.Verb);
            return new DockerRun(-1, given, "");
        }

        // Read-only: the read script's request instead of the script; a write action is never sent.
        if (row.Access == DockerAccessLevel.Read)
        {
            if (command.ReadOnly is not { } request)
            {
                logger.LogWarning("Docker, {Vm} : {Verb} refusé, hôte en lecture seule", name, command.Verb);
                return new DockerRun(-1, F(Messages.Docker_ReadOnly, name), "");
            }

            command = command with { Script = request };
        }

        // Nobody has compared the fingerprint of this host yet: it is only read.
        if (command.Modifies && await HostKeyRefusalAsync(row, name, ct) is { } unconfirmed)
        {
            logger.LogWarning("Docker, {Vm} : {Verb} refusé, empreinte SSH à confirmer", name, command.Verb);
            return new DockerRun(-1, unconfirmed, "");
        }

        string? error;
        var exit = -1;
        var seen = "";
        var keyRefused = false;
        try
        {
            var result = await shell.ExecuteAsync(await TargetAsync(row, ct), command, input, KeepAsync, ct);
            (exit, seen) = (result.ExitCode, result.HostKey);
            if (pin)
                await PinAsync(row, result.HostKey, ct);
            error = exit == 0 ? null
                : command.Verb != DockerVerb.Terminal && DockerOutput.IsStopped(output) ? F(Messages.Docker_Stopped, name)
                : command.Verb == DockerVerb.Check ? F(Messages.Docker_NoDocker, name, exit, Tail(output, 3))
                : command.Verb is DockerVerb.CreateStack or DockerVerb.CopyStack && exit == DockerCommands.NoFolderExit ? F(Messages.Docker_NoStacksFolder, name, row.User, row.StacksDir)
                : command.Verb is DockerVerb.SaveFiles or DockerVerb.WriteFile && exit == DockerCommands.OwnerExit ? F(Messages.Docker_OwnerKept, name, row.User)
                : F(Messages.Docker_Failed, name, exit);
        }
        catch (NodeShellHostKeyException ex)
        {
            error = F(Messages.Docker_HostKeyChanged, name, ex.Seen, row.HostKey);
        }
        catch (NodeShellUnreachableException ex)
        {
            error = F(Messages.Docker_Unreachable, name, row.Address, DockerRules.SshReason(ex.Message, row.User));
            // Key refused: the fingerprint seen is still given (the test shows it), never retained.
            seen = ex.HostKey ?? seen;
            keyRefused = DockerRules.IsKeyRefusal(ex.Message);
        }
        catch (InvalidDataException)
        {
            error = F(Messages.Docker_OutputTooLarge, name, megabytes);
        }

        // Armed action refused at connection (account missing, key refused): automatic connection through the agent, then a single new attempt
        // (nothing has run on the host). A read without an armed action has no repair: it never writes.
        if (keyRefused && repair is { Tried: false })
        {
            if (await RepairByAgentAsync(repair, row, name, ct) is not { } cannot)
                return await ExecuteAsync(row, name, command, input, onLines, ct, keep, pin, repair, asker);
            error = F(Messages.DockerAgent_RepairFailed, error!, cannot);
        }

        if (error is not null)
            logger.LogWarning("Docker, {Vm} ({Target}) : {Verb} en échec : {Error}", name, $"{row.User}@{row.Address}:{row.Port}", command.Verb, error);
        lock (output)
            return new DockerRun(exit, error, string.Join('\n', output), seen.Length > 0 ? seen : null);
    }

    /// <summary>The fingerprint kept for this host waits for a person.</summary>
    private async Task<bool> UnconfirmedAsync(DockerHostRow row, CancellationToken ct)
    {
        if (row.HostKey is not { } key)
            return false;
        await using var db = await contexts.CreateDbContextAsync(ct);
        return await db.IsWaitingAsync(HostKeys.Docker(row.DatacenterId, row.VmId), key, ct);
    }

    /// <summary>Why nothing may be written on this host yet, never seen or never compared; null: its fingerprint was confirmed.</summary>
    private async Task<string?> HostKeyRefusalAsync(DockerHostRow row, string name, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        // Kept by another connection since this one was read: same machine only.
        var key = row.HostKey ?? await db.DockerHosts.Where(h => h.DatacenterId == row.DatacenterId && h.VmId == row.VmId && h.Address == row.Address && h.Port == row.Port)
            .Select(h => h.HostKey).FirstOrDefaultAsync(ct);
        return key is not null && !await db.IsWaitingAsync(HostKeys.Docker(row.DatacenterId, row.VmId), key, ct) ? null : F(Messages.Docker_HostKeyToConfirm, name, key ?? "?");
    }

    /// <summary>Result of a command: code, readable error (null: successful), full output, host fingerprint seen.</summary>
    private sealed record DockerRun(int Exit, string? Error, string Output, string? HostKey = null);

    private static string Tail(IReadOnlyList<string> lines, int count) => string.Join(" ", lines.TakeLast(count).Select(l => l.Trim())).Trim();

    private async Task<DockerShellTarget> TargetAsync(DockerHostRow row, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var key = await db.DockerKeys.AsNoTracking().OrderBy(k => k.Id).FirstOrDefaultAsync(ct);
        if (key is null || secrets.Lire(SecretsIntegrations.Docker, key.Id.ToString(CultureInfo.InvariantCulture), key.PrivateKey) is not { Length: > 0 } pem)
            throw ApiException.InvalidState(F(Messages.Docker_HostUnknown, row.VmId));
        return new DockerShellTarget(row.Address, row.Port, row.User, pem, row.HostKey, $"{row.DatacenterId}/{row.VmId.ToString(CultureInfo.InvariantCulture)}");
    }

    /// <summary>Host fingerprint retained at the first successful connection, to be compared by a person.</summary>
    private async Task PinAsync(DockerHostRow row, string hostKey, CancellationToken ct)
    {
        if (row.HostKey is not null || hostKey.Length == 0)
            return;
        row.HostKey = hostKey;
        await using var db = await contexts.CreateDbContextAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (await db.DockerHosts.Where(h => h.DatacenterId == row.DatacenterId && h.VmId == row.VmId && h.HostKey == null && h.Address == row.Address
                                            && h.Port == row.Port)
                .ExecuteUpdateAsync(s => s.SetProperty(h => h.HostKey, hostKey), ct) > 0)
            await db.UpsertAsync(HostKeys.Docker(row.DatacenterId, row.VmId), hostKey, time, "", ct);
        await transaction.CommitAsync(ct);
    }

    /// <summary>State of the connection after a trial or a read.</summary>
    private async Task RememberAsync(DockerHostRow row, string? error, CancellationToken ct)
    {
        // The answer of a host has no limit; the column has one.
        error = TextRules.CutOrNull(error, 1000);
        (row.State, row.Error, row.CheckedAt) = (error is null ? DockerHostState.Connected : DockerHostState.Failed, error, time.GetUtcNow());
        await using var db = await contexts.CreateDbContextAsync(ct);
        await db.DockerHosts.Where(h => h.DatacenterId == row.DatacenterId && h.VmId == row.VmId)
            .ExecuteUpdateAsync(s => s.SetProperty(h => h.State, row.State).SetProperty(h => h.Error, row.Error).SetProperty(h => h.CheckedAt, row.CheckedAt), ct);
    }

    /// <summary>wilco Docker key: created at first need (ed25519), audited.</summary>
    private async Task<DockerKeyRow> KeyAsync(AppUser user, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        if (await db.DockerKeys.AsNoTracking().OrderBy(k => k.Id).FirstOrDefaultAsync(ct) is { } existing)
            return existing;
        var random = new SecureRandom();
        var secret = new Ed25519PrivateKeyParameters(random);
        var publicKey = secret.GeneratePublicKey().GetEncoded();
        var pem = DockerKeyFormat.PrivateKeyPem(secret.GetEncoded(), publicKey, (uint)random.NextInt());
        // Written first encrypted in the database (two first calls: only one wins), then moved to the connector's vault;
        // a stop between the two is caught up by the transfer at startup.
        var row = new DockerKeyRow
        {
            PrivateKey = encryption.Encrypt(pem)!,
            PublicKey = DockerKeyFormat.PublicKeyLine(publicKey), Fingerprint = DockerKeyFormat.Fingerprint(publicKey), CreatedAt = time.GetUtcNow(),
            CreatedBy = user.Email
        };
        db.DockerKeys.Add(row);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Two first calls at the same time: the other's key is kept.
            await using var again = await contexts.CreateDbContextAsync(ct);
            return await again.DockerKeys.AsNoTracking().OrderBy(k => k.Id).FirstAsync(ct);
        }

        row.PrivateKey = secrets.Ranger(SecretsIntegrations.Docker, row.Id.ToString(CultureInfo.InvariantCulture), pem);
        await db.SaveChangesAsync(ct);

        await audit.LogAsync(user, AuditActions.DockerHost, AuditEntityTypes.Setting, "docker-key",
            new AuditContext { EntityName = Messages.Docker_KeyName, Detail = AuditDetail.Of(nameof(Messages.Docker_Audit_Key), row.Fingerprint) });
        return row;
    }

    /// <summary>Datacenter, connection and VM name (its number if it is not read); 404 if the VM is not connected.</summary>
    private async Task<(DatacenterRecord Datacenter, DockerHostRow Row, string Name)> HostAsync(string datacenterId, int vmId, CancellationToken ct) =>
        await HostAsync(await inventory.GetDatacenterAsync(datacenterId, ct), vmId, ct);

    private async Task<(DatacenterRecord Datacenter, DockerHostRow Row, string Name)> HostAsync(DatacenterRecord datacenter, int vmId, CancellationToken ct)
    {
        DockerHostRow? row;
        await using (var db = await contexts.CreateDbContextAsync(ct))
            row = await db.DockerHosts.AsNoTracking().FirstOrDefaultAsync(h => h.DatacenterId == datacenter.Id && h.VmId == vmId, ct);
        if (row is null)
            throw ApiException.NotFound(F(Messages.Docker_HostUnknown, vmId));
        var name = (await GuestsAsync(datacenter, ct))?.FirstOrDefault(g => g.VmId == vmId)?.Name ?? vmId.ToString(CultureInfo.InvariantCulture);
        return (datacenter, row, name);
    }

    /// <summary>VMs of a datacenter (cached inventory); null if it is unreachable.</summary>
    private async Task<IReadOnlyList<GuestSummary>?> GuestsAsync(DatacenterRecord datacenter, CancellationToken ct)
    {
        try
        {
            return await inventory.GetGuestsAsync(datacenter, ct);
        }
        catch (Exception ex) when (ex is ApiException or HttpRequestException)
        {
            logger.LogDebug("Docker : VM de {Datacenter} illisibles ({Message})", datacenter.Name, ex.Message);
            return null;
        }
    }

    private static DockerHostDto ToDto(DockerHostRow row, DatacenterRecord datacenter, string? vmName) => new()
    {
        DatacenterId = datacenter.Id, DatacenterName = datacenter.Name, Protection = datacenter.Protection, VmId = row.VmId,
        VmName = vmName ?? row.VmId.ToString(CultureInfo.InvariantCulture), Address = row.Address, Port = row.Port, User = row.User, StacksDir = row.StacksDir,
        HostKey = row.HostKey, State = row.State, Access = row.Access, Error = row.Error, CheckedAt = row.CheckedAt, CreatedBy = row.CreatedBy
    };
}
