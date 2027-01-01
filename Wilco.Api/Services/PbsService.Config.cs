using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Validation;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.LinkedModules;
using Wilco.Api.Proxmox;
using Wilco.Connecteur.Proxmox;
using static Entities.Localization.Text;
using static Wilco.Api.Services.TolerantReads;

namespace Wilco.Api.Services;

/// <summary>
///     Configuration of a PBS from wilco: sync, prune and verification jobs, remotes, datastores (existing directory or formatted
///     free disk) and namespaces. Every write goes through the server's client (arming veto), reads the configuration again
///     and revalidates the request with <see cref="PbsConfigRules" /> before sending; refusals, successes and failures audited on the PBS server.
/// </summary>
internal sealed partial class PbsService
{
    private static readonly string[] _ConfigTypes = ["sync", "prune", "verify"];

    public async Task<PbsConfigDto> GetConfigAsync(string serverId, CancellationToken ct)
    {
        var server = await GetServerAsync(serverId, ct);
        return await ReadConfigAsync(server, ct);
    }

    private async Task<PbsConfigDto> ReadConfigAsync(DatacenterRecord server, CancellationToken ct)
    {
        var reader = clients.CreateReader(server);
        var jobsTask = TryAsync(async () =>
        {
            var all = await Task.WhenAll(_ConfigTypes.Select(async type => (type, await reader.GetAsync<List<PbsJobConfigItem>>($"config/{type}", ct: ct))));
            return all.SelectMany(t => t.Item2.Select(j => ToDto(PbsConfigRules.Kind(t.type)!.Value, j))).ToList();
        });
        var remotesTask = TryAsync(async () => (await reader.GetAsync<List<PbsRemoteItem>>("config/remote", ct: ct))
            .Select(r => new PbsRemoteDto { Name = r.Name, Host = r.Host ?? "", Port = r.Port, AuthId = r.AuthId, Fingerprint = r.Fingerprint, Comment = r.Comment })
            .ToList());
        var storesTask = TryAsync(async () => (await reader.GetAsync<List<PbsDatastoreConfigItem>>("config/datastore", ct: ct))
            .Select(d => new PbsDatastoreConfigDto { Name = d.Name, Path = d.Path ?? "", GcSchedule = d.GcSchedule, Comment = d.Comment }).ToList());
        var disksTask = TryAsync(() => reader.GetAsync<List<PbsDiskItem>>("nodes/localhost/disks/list",
            new Dictionary<string, string?> { ["include-partitions"] = "1" }, ct));
        var mountsTask = TryAsync(() => reader.GetAsync<List<PbsDiskDirectoryItem>>("nodes/localhost/disks/directory", ct: ct));

        var (jobs, jobsError) = await jobsTask;
        var (remotes, remotesError) = await remotesTask;
        var (stores, storesError) = await storesTask;
        var (disks, disksError) = await disksTask;
        var (mounts, _) = await mountsTask;
        var mountList = (mounts ?? []).Where(m => m.Device is not null && m.Path is not null).Select(m => (m.Device!, m.Path!)).ToList();
        return new PbsConfigDto
        {
            Jobs = jobs ?? [], JobsError = jobsError, Remotes = remotes ?? [], RemotesError = remotesError, Datastores = stores ?? [],
            DatastoresError = storesError,
            Disks = [.. (disks ?? []).Select(d => ToDto(d, mountList, stores ?? [])).OrderBy(d => d.Name, StringComparer.Ordinal)],
            DisksError = disksError
        };
    }

    private static PbsJobConfigDto ToDto(PbsJobKind kind, PbsJobConfigItem j) => new()
    {
        Kind = kind, Id = j.Id, Store = j.Store ?? "", Ns = PbsContentRules.Namespace(j.Ns), Schedule = j.Schedule, Comment = j.Comment,
        Disabled = j.Disable == true, MaxDepth = j.MaxDepth, Remote = j.Remote, RemoteStore = j.RemoteStore, RemoteNs = PbsContentRules.Namespace(j.RemoteNs),
        RemoveVanished = j.RemoveVanished == true, RateIn = Rate(j.RateIn), KeepLast = j.KeepLast, KeepHourly = j.KeepHourly, KeepDaily = j.KeepDaily,
        KeepWeekly = j.KeepWeekly, KeepMonthly = j.KeepMonthly, KeepYearly = j.KeepYearly, IgnoreVerified = j.IgnoreVerified == true,
        OutdatedAfter = j.OutdatedAfter
    };

    private static int? Rate(JsonElement? value) => value switch
    {
        { ValueKind: JsonValueKind.String } v => PbsConfigRules.RateMib(v.GetString()),
        { ValueKind: JsonValueKind.Number } v => PbsConfigRules.RateMib(v.GetRawText()),
        _ => null
    };

    private static PbsDiskDto ToDto(PbsDiskItem d, IReadOnlyList<(string Device, string Path)> mounts, IReadOnlyList<PbsDatastoreConfigDto> stores) => new()
    {
        Name = d.Name, DevPath = d.Devpath, Size = d.Size ?? 0, Model = d.Model, Vendor = d.Vendor, Serial = d.Serial, Used = d.Used ?? "",
        DiskType = d.DiskType, Smart = d.Status, Gpt = d.Gpt == true,
        Partitions = [.. (d.Partitions ?? []).Select(p => new PbsPartitionDto { Name = p.Name, Size = p.Size ?? 0, Used = p.Used, Filesystem = p.Filesystem, Mounted = p.Mounted == true })],
        Datastore = d.Datastore ?? (d.Devpath is { Length: > 0 } dev ? PbsConfigRules.DatastoreOn(dev, mounts, stores) : null)
    };

    // ------------------------------------------------------------------ jobs

    public async Task<OperationResult> SaveJobAsync(string serverId, PbsJobRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var server = await GetServerAsync(serverId, ct);
        var type = PbsConfigRules.Type(request.Kind);
        var config = await ReadConfigAsync(server, ct);
        if (config.JobsError is { } unreadable)
            throw await RefuseConfigAsync(user, AuditActions.PbsJob, server, request.Id, ApiException.InvalidState(Unreadable(unreadable)), ct);
        var stores = config.Datastores.Select(d => d.Name).ToList();
        if (config.DatastoresError is not null)
            stores = [.. (await VisibleStoresAsync(clients.CreateReader(server), ct))];
        if (PbsConfigRules.JobRefusal(request, stores, config.Remotes.Select(r => r.Name).ToList(), config.Jobs) is { } refusal)
            throw await RefuseConfigAsync(user, AuditActions.PbsJob, server, request.Id, ApiException.Validation(refusal), ct);

        var existing = request.Existing ? config.Jobs.First(j => j.Kind == request.Kind && j.Id == request.Id) : null;
        var form = PbsConfigRules.JobForm(request, existing);
        var details = $"{type}/{request.Id} ; {(existing is null ? "créé" : "modifié")} ; " +
                      string.Join(", ", form.Where(f => f.Key != "id").Select(f => $"{f.Key}={f.Value}"));
        var id = Uri.EscapeDataString(request.Id);
        return await ConfigWriteAsync(server, user, AuditActions.PbsJob, $"{type}/{request.Id}", details, SaveOrder(request),
            client => existing is null ? CreateJobAsync(client, type, form, request.Id, ct) : client.PutAsync($"config/{type}/{id}", form, ct), ct);
    }

    /// <summary>The function of the module that saves this job: it reads the job again itself, and asks PBS to delete what is emptied.</summary>
    private static PbsOrder.Asked SaveOrder(PbsJobRequest request)
    {
        static int? Positive(int? value) => value > 0 ? value : null;
        var order = new Dictionary<string, object?>
        {
            ["id"] = request.Id, ["existing"] = request.Existing, ["store"] = request.Store, ["namespace"] = request.Ns, ["schedule"] = request.Schedule.Trim(),
            ["comment"] = request.Comment?.Trim() ?? "", ["depth"] = request.MaxDepth
        };
        switch (request.Kind)
        {
            case PbsJobKind.Sync:
                (order["remote"], order["remote-store"], order["remote-namespace"]) = (request.Remote, request.RemoteStore, request.RemoteNs);
                (order["remove-vanished"], order["confirm"], order["rate"]) = (request.RemoveVanished, request.Confirm, Positive(request.RateIn));
                return new PbsOrder.Asked("job.save-sync", order);
            case PbsJobKind.Prune:
                (order["keep-last"], order["keep-hourly"], order["keep-daily"]) = (Positive(request.KeepLast), Positive(request.KeepHourly), Positive(request.KeepDaily));
                (order["keep-weekly"], order["keep-monthly"], order["keep-yearly"]) = (Positive(request.KeepWeekly), Positive(request.KeepMonthly), Positive(request.KeepYearly));
                return new PbsOrder.Asked("job.save-prune", order);
            case PbsJobKind.Verify:
                (order["ignore-verified"], order["outdated-after"]) = (request.IgnoreVerified, Positive(request.OutdatedAfter));
                return new PbsOrder.Asked("job.save-verify", order);
            default:
                throw new ArgumentOutOfRangeException(nameof(request), request.Kind, null);
        }
    }

    /// <summary>Creation of a job: the same identifier set at the same time by another submission is reported in French, not with PBS's sentence.</summary>
    private static async Task<string?> CreateJobAsync(ProxmoxClient client, string type, IReadOnlyList<KeyValuePair<string, string?>> form, string jobId, CancellationToken ct)
    {
        try
        {
            return await client.PostAsync($"config/{type}", form, ct);
        }
        catch (ApiException ex) when (PbsConfigRules.IsJobIdTaken(ex.Message))
        {
            throw ApiException.Conflict(F(Messages.PbsConfig_JobExists, jobId));
        }
    }

    public async Task<OperationResult> DeleteJobAsync(string serverId, PbsJobKind kind, string jobId, AppUser user, CancellationToken ct)
    {
        var server = await GetServerAsync(serverId, ct);
        var type = PbsConfigRules.Type(kind);
        if (PbsConfigRules.Name(jobId) is { } invalid)
            throw ApiException.Validation(invalid);
        var config = await ReadConfigAsync(server, ct);
        if (config.JobsError is { } unreadable)
            throw await RefuseConfigAsync(user, AuditActions.PbsJob, server, jobId, ApiException.InvalidState(Unreadable(unreadable)), ct);
        if (config.Jobs.All(j => j.Kind != kind || j.Id != jobId))
            throw await RefuseConfigAsync(user, AuditActions.PbsJob, server, jobId,
                ApiException.NotFound(F(Messages.PbsConfig_JobNotFound, jobId)), ct);
        return await ConfigWriteAsync(server, user, AuditActions.PbsJob, $"{type}/{jobId}", $"{type}/{jobId} ; supprimé",
            new PbsOrder.Asked("job.delete", new { kind = type, id = jobId }),
            client => client.DeleteAsync($"config/{type}/{Uri.EscapeDataString(jobId)}", ct: ct), ct);
    }

    public async Task<PbsPruneSimulationDto> PreviewPruneJobAsync(string serverId, PbsPrunePreviewRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        Validate(PbsValidator.Datastore(request.Store) ?? PbsValidator.Namespace(request.Ns));
        var server = await GetServerAsync(serverId, ct);
        var reader = clients.CreateReader(server);
        var retention = PbsConfigRules.Retention(request);
        var (namespaces, isPartial) = await NamespacesAsync(reader, request.Store, ct);
        // What it would remove is told whole, or not at all.
        if (isPartial)
            throw NotWhole();
        var nsList = (namespaces ?? []).Select(n => PbsContentRules.Namespace(n.Ns)).Prepend("").Distinct(StringComparer.Ordinal)
            .Where(ns => PbsPruneSimulator.Covers(retention, ns)).ToList();
        var perNamespace = await PerNamespaceAsync(nsList, async ns =>
            (await AllSnapshotsAsync(reader, request.Store, NsQuery(ns), ct))
            .Select(s => new PbsPruneSnapshot(ns, s.BackupType, s.BackupId, s.BackupTime, s.Size ?? 0, s.Protected == true, Finished: s.Size is not null, s.Comment)), ct);
        var snapshots = perNamespace.SelectMany(p => p).ToList();
        var dedup = (await OverviewAsync(server, user, false, ct)).Datastores.FirstOrDefault(d => d.Name == request.Store)?.DedupFactor;
        return PbsPruneSimulator.Simulate(snapshots, [retention], request.Store, dedup, time.LocalTimeZone) with
        {
            ProtectedKept = snapshots.Count(s => s.Protected)
        };
    }

    // ------------------------------------------------------------------ remotes

    public async Task<PbsRemoteFingerprintDto> ReadRemoteFingerprintAsync(string serverId, string host, int? port, CancellationToken ct)
    {
        if (StorageAddRules.Server(host) is { } error)
            throw ApiException.Validation(error);
        // The wilco server connects by itself: never to its loopback, a link-local address or a metadata service.
        if (OutboundAddressRules.IsForbiddenHost(host))
            throw ApiException.Validation(Messages.Validation_Webhook_Forbidden);
        if (port is < 1 or > 65535)
            throw ApiException.Validation(Messages.PbsConfig_Port);
        await GetServerAsync(serverId, ct);
        var name = host.Trim();
        var wanted = port ?? PbsContentRules.DefaultPort;
        // PBS declared in wilco: its pinned fingerprint (checked on every wilco call).
        var known = (await repository.GetAllAsync(ct)).FirstOrDefault(p => Uri.TryCreate(p.ApiUrl, UriKind.Absolute, out var url)
                                                                           && string.Equals(url.Host, name, StringComparison.OrdinalIgnoreCase) && url.Port == wanted);
        if (known?.TlsFingerprint is { Length: > 0 } pinned)
            return new PbsRemoteFingerprintDto { Fingerprint = pinned.ToLowerInvariant(), FromWilco = true };

        // Otherwise: the certificate presented, read during the handshake (test client, read-only, no usable token). The name is
        // resolved and checked at connection time: never the loopback, a link-local address or a metadata service.
        var capture = new CertificateCapture();
        var probe = clients.CreateForTest(new ProxmoxConnection
        {
            DatacenterId = "pbs-remote-probe", DatacenterName = name, ApiUrl = $"https://{name}:{wanted}", TokenId = "probe@pbs!probe", TokenSecret = "-",
            Kind = EndpointKind.Pbs
        }, capture, (endPoint, token) => Wilco.Api.Integrations.WebhookSender.ConnectGuardedAsync(endPoint,
            (dnsName, lookup) => System.Net.Dns.GetHostAddressesAsync(dnsName, lookup), token));
        string? failure = null;
        try
        {
            await probe.GetAsync<JsonElement>("version", ct: ct);
        }
        catch (ApiException ex)
        {
            failure = ex.Message;
        }

        return new PbsRemoteFingerprintDto { Fingerprint = capture.Fingerprint?.ToLowerInvariant(), Error = capture.Fingerprint is null ? failure : null };
    }

    public async Task<OperationResult> AddRemoteAsync(string serverId, PbsRemoteRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var server = await GetServerAsync(serverId, ct);
        var config = await ReadConfigAsync(server, ct);
        if (config.RemotesError is { } unreadable)
            throw await RefuseConfigAsync(user, AuditActions.PbsRemote, server, request.Name, ApiException.InvalidState(Unreadable(unreadable)), ct);
        if (PbsConfigRules.RemoteRefusal(request, config.Remotes) is { } refusal)
            throw await RefuseConfigAsync(user, AuditActions.PbsRemote, server, request.Name, ApiException.Validation(refusal), ct);
        // Same guard as for reading the fingerprint: never the loopback, a link-local address or the cloud metadata (the name is resolved).
        try
        {
            if (OutboundAddressRules.IsForbiddenHost(request.Host.Trim()))
                throw ApiException.Validation(Messages.Validation_Webhook_Forbidden);
            if (urls is not null)
                await urls.EnsureHostAllowedAsync(request.Host, ct);
        }
        catch (ApiException ex)
        {
            throw await RefuseConfigAsync(user, AuditActions.PbsRemote, server, request.Name, ex, ct);
        }

        // Never the secret in the audit: the server, the identity, the fingerprint.
        var details = $"{request.Name} ; ajouté ; {request.Host.Trim()}{(request.Port is { } p ? ":" + p.ToString(CultureInfo.InvariantCulture) : "")} ; " +
                      $"{request.AuthId.Trim()} ; empreinte {(string.IsNullOrWhiteSpace(request.Fingerprint) ? "—" : request.Fingerprint.Trim().ToLowerInvariant())}";
        return await ConfigWriteAsync(server, user, AuditActions.PbsRemote, request.Name, details,
            new PbsOrder.Asked("remote.add", new
            {
                name = request.Name, host = request.Host.Trim(), port = request.Port, account = request.AuthId.Trim(), secret = request.Password,
                fingerprint = TextRules.NullIfBlank(request.Fingerprint)?.ToLowerInvariant(), comment = TextRules.NullIfBlank(request.Comment)
            }),
            client => client.PostAsync("config/remote", PbsConfigRules.RemoteForm(request), ct), ct);
    }

    public async Task<OperationResult> DeleteRemoteAsync(string serverId, string name, AppUser user, CancellationToken ct)
    {
        if (PbsConfigRules.Name(name) is { } invalid)
            throw ApiException.Validation(invalid);
        var server = await GetServerAsync(serverId, ct);
        var config = await ReadConfigAsync(server, ct);
        if ((config.RemotesError ?? config.JobsError) is { } unreadable)
            throw await RefuseConfigAsync(user, AuditActions.PbsRemote, server, name, ApiException.InvalidState(Unreadable(unreadable)), ct);
        if (PbsConfigRules.RemoteDeleteRefusal(name, config.Remotes, config.Jobs) is { } refusal)
            throw await RefuseConfigAsync(user, AuditActions.PbsRemote, server, name, ApiException.InvalidState(refusal), ct);
        return await ConfigWriteAsync(server, user, AuditActions.PbsRemote, name, $"{name} ; retiré", new PbsOrder.Asked("remote.delete", new { name }),
            client => client.DeleteAsync($"config/remote/{Uri.EscapeDataString(name)}", ct: ct), ct);
    }

    // ------------------------------------------------------------------ datastores and namespaces

    public async Task<OperationResult> CreateDatastoreAsync(string serverId, PbsDatastoreRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var server = await GetServerAsync(serverId, ct);
        var config = await ReadConfigAsync(server, ct);
        // Disks or datastores unreadable: nothing is formatted blindly.
        var unreadable = config.DatastoresError ?? (request.Source == PbsDatastoreSource.Disk ? config.DisksError : null);
        if (unreadable is not null)
            throw await RefuseConfigAsync(user, AuditActions.PbsDatastoreCreate, server, request.Name, ApiException.InvalidState(Unreadable(unreadable)), ct);
        if (PbsConfigRules.DatastoreRefusal(request, config.Datastores, config.Disks) is { } refusal)
            throw await RefuseConfigAsync(user, AuditActions.PbsDatastoreCreate, server, request.Name, ApiException.Validation(refusal), ct);

        var name = request.Name;
        var gc = TextRules.NullIfBlank(request.GcSchedule);
        var steps = new List<JobStep>();
        var ready = await modules.ForJobAsync(user, server, DatastoreOrders(request, config, gc), ct);
        if (request.Source == PbsDatastoreSource.Disk)
        {
            var disk = config.Disks.First(d => d.Name == request.Disk);
            // What is erased, in detail: model, size, serial number.
            var details = $"{name} ; disque {disk.Name} formaté en {request.Filesystem} ; {disk.Model ?? "?"} ; " +
                          $"{(disk.Size / (1024d * 1024 * 1024 * 1024)).ToString("0.##", CultureInfo.InvariantCulture)} Tio ; série {disk.Serial ?? "?"}";
            var form = new List<KeyValuePair<string, string?>>
            {
                new("disk", disk.Name), new("name", name), new("filesystem", request.Filesystem), new("add-datastore", "true")
            };
            steps.Add(new JobStep(F(Messages.PbsConfig_StepFormat, disk.Name, request.Filesystem, name), async token =>
            {
                // Right before formatting: still the chosen disk under this name, and still free.
                if (await FormatRefusalAsync(server, request, disk, token) is { } refusal)
                    throw await RefuseConfigAsync(user, AuditActions.PbsDatastoreCreate, server, details, ApiException.InvalidState(refusal), token);
                return (await ConfigWriteAsync(server, user, AuditActions.PbsDatastoreCreate, name, details, ready?.Orders[0],
                    client => client.PostAsync("nodes/localhost/disks/directory", form, token), token)).Upid;
            }));
            // PBS takes no scheduled garbage collection when creating on a disk: set right afterwards, on the newborn datastore.
            if (gc is not null)
            {
                steps.Add(new JobStep(F(Messages.PbsConfig_StepGc, name, gc), async token =>
                {
                    await ConfigWriteAsync(server, user, AuditActions.PbsDatastoreCreate, name, $"{name} ; nettoyage planifié : {gc}", ready?.Orders[1],
                        client => client.PutAsync($"config/datastore/{Uri.EscapeDataString(name)}", [new("gc-schedule", gc)], token), token);
                    return null;
                }));
            }
        }
        else
        {
            var path = request.Path!.Trim().TrimEnd('/');
            var form = new List<KeyValuePair<string, string?>> { new("name", name), new("path", path) };
            if (gc is not null)
                form.Add(new("gc-schedule", gc));
            if (!string.IsNullOrWhiteSpace(request.Comment))
                form.Add(new("comment", request.Comment.Trim()));
            steps.Add(new JobStep(F(Messages.PbsConfig_StepDirectory, name, path),
                async token => (await ConfigWriteAsync(server, user, AuditActions.PbsDatastoreCreate, name, $"{name} ; dossier {path}{(gc is null ? "" : " ; nettoyage " + gc)}", ready?.Orders[0],
                    client => client.PostAsync("config/datastore", form, token), token)).Upid));
        }

        var job = await StartJobAsync(ToolIds.PbsDatastore, F(Messages.PbsConfig_DatastoreTitle, name), server, user,
            steps, $"/pbs/{Uri.EscapeDataString(server.Id)}?tab=datastores", ready?.IsSigned == true);
        return new OperationResult { Job = job };
    }

    /// <summary>The steps of a creation for the module, in the same order. The disk is said as it was read: the module refuses another one.</summary>
    private static List<PbsOrder.Asked> DatastoreOrders(PbsDatastoreRequest request, PbsConfigDto config, string? schedule)
    {
        var store = request.Name;
        if (request.Source != PbsDatastoreSource.Disk)
            return [new PbsOrder.Asked("datastore.create", new { store, path = request.Path!.Trim().TrimEnd('/'), schedule, comment = TextRules.NullIfBlank(request.Comment) })];
        var disk = config.Disks.First(d => d.Name == request.Disk);
        List<PbsOrder.Asked> orders =
        [
            new("disk.format", new Dictionary<string, object?>
            {
                ["store"] = store, ["disk"] = disk.Name, ["filesystem"] = request.Filesystem, ["shown-serial"] = disk.Serial, ["shown-size"] = disk.Size
            })
        ];
        if (schedule is not null)
            orders.Add(new PbsOrder.Asked("datastore.schedule-cleanup", new { store, schedule }));
        return orders;
    }

    public async Task<OperationResult> CreateNamespaceAsync(string serverId, string store, PbsNamespaceRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        Validate(PbsValidator.Datastore(store));
        var server = await GetServerAsync(serverId, ct);
        var full = PbsConfigRules.Full(request);
        var reader = clients.CreateReader(server);
        List<PbsNamespaceItem> existing;
        try
        {
            existing = await reader.GetAsync<List<PbsNamespaceItem>>(DatastorePath(store) + "/namespace", ct: ct);
        }
        catch (ApiException ex)
        {
            throw await RefuseConfigAsync(user, AuditActions.PbsNamespace, server, $"{store}/{full}", ex, ct);
        }

        if (PbsConfigRules.NamespaceRefusal(request, existing.Select(n => PbsContentRules.Namespace(n.Ns)).ToList()) is { } refusal)
            throw await RefuseConfigAsync(user, AuditActions.PbsNamespace, server, $"{store}/{full}", ApiException.Validation(refusal), ct);
        var form = new List<KeyValuePair<string, string?>> { new("name", request.Name) };
        if (request.Parent.Length > 0)
            form.Add(new("parent", request.Parent));
        try
        {
            return await ConfigWriteAsync(server, user, AuditActions.PbsNamespace, $"{store}/{full}", $"{store}/{full} ; créé",
                new PbsOrder.Asked("namespace.create", new { store, parent = request.Parent, name = request.Name }),
                client => client.PostAsync(DatastorePath(store) + "/namespace", form, ct), ct);
        }
        finally
        {
            ForgetContent(server, store);
        }
    }

    // ------------------------------------------------------------------

    private static string Unreadable(string reason) => F(Messages.PbsConfig_Unreadable, reason);

    /// <summary>Configuration and disks read again at the step: what prevents formatting <paramref name="chosen" />; null if nothing has changed.</summary>
    private async Task<string?> FormatRefusalAsync(DatacenterRecord server, PbsDatastoreRequest request, PbsDiskDto chosen, CancellationToken ct)
    {
        var now = await ReadConfigAsync(server, ct);
        if ((now.DatastoresError ?? now.DisksError) is { } unreadable)
            return Unreadable(unreadable);
        var disk = now.Disks.FirstOrDefault(d => d.Name == chosen.Name);
        return disk is null || DiskIdentity.Of(disk.Serial, null, disk.Model, disk.Size) != DiskIdentity.Of(chosen.Serial, null, chosen.Model, chosen.Size)
            ? F(Messages.PbsConfig_DiskChanged, chosen.Name)
            : PbsConfigRules.DatastoreRefusal(request, now.Datastores, now.Disks);
    }

    /// <summary>Refusal before any write: audited on the PBS server (action, object, reason), then the error.</summary>
    private async Task<ApiException> RefuseConfigAsync(AppUser user, string action, DatacenterRecord server, string entity, ApiException refusal, CancellationToken ct)
    {
        _ = ct;
        await audit.LogAsync(user, action, AuditEntityTypes.PbsServer, server.Id, new AuditContext
        {
            EntityName = $"{server.Name}/{entity}", Datacenter = server, Success = false, Detail = AuditDetail.Failure(entity, refusal.Message)
        });
        return refusal;
    }

    /// <summary>
    ///     Configuration write under the server's arming (<see cref="IProxmoxClientFactory.CreateWriter" />): audited on success as on
    ///     failure; a UPID (creation of a datastore) is followed as a task.
    /// </summary>
    // order: the same for the module of this PBS, see PbsModules.WriteAsync.
    private async Task<OperationResult> ConfigWriteAsync(DatacenterRecord server, AppUser user, string action, string entity, string details, PbsOrder? order,
        Func<ProxmoxClient, Task<string?>> operation, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var stopwatch = Stopwatch.StartNew();
        var context = new AuditContext { EntityName = $"{server.Name}/{entity}", Datacenter = server, Details = details };
        try
        {
            var upid = await modules.WriteAsync(user, server, order, () => operation(clients.CreateWriter(server, user)), ct);
            await audit.LogAsync(user, action, AuditEntityTypes.PbsServer, server.Id, context with { Duration = stopwatch.Elapsed, Upid = upid });
            if (upid is null || !upid.StartsWith("UPID:", StringComparison.Ordinal))
                return new OperationResult();
            return new OperationResult { Upid = upid, Task = await tracker.TrackAsync(server, upid, $"{entity} ({server.Name})", user) };
        }
        catch (ApiException ex) when (!ModuleOrders.IsToSign(ex))
        {
            await audit.LogAsync(user, action, AuditEntityTypes.PbsServer, server.Id, context.Failed(ex.Message, stopwatch.Elapsed));
            throw;
        }
    }
}
