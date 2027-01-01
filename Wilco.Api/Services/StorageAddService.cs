using Wilco.Connecteur.Proxmox;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Integrations;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

public interface IStorageAddService
{
    /// <summary>Shares of an NFS server, seen from the first online node (GET /nodes/{node}/scan/nfs; nothing is modified).</summary>
    Task<IReadOnlyList<NfsExportDto>> NfsExportsAsync(string datacenterId, string server, CancellationToken ct);

    /// <summary>Certificate fingerprint of a PBS: the one pinned for this server in wilco, otherwise the one it presents (read-only).</summary>
    Task<StorageFingerprintDto> PbsFingerprintAsync(string datacenterId, string server, CancellationToken ct);

    /// <summary>
    ///     "Add a storage": request revalidated against the storages read again, then a job: POST /storage (whole cluster) through the armed
    ///     client, audited (success and failure, without the password), then the access checked on each online node.
    /// </summary>
    Task<JobDto> AddAsync(string datacenterId, StorageAddRequest request, AppUser user, CancellationToken ct);

    /// <summary>
    ///     PBS encrypted with a key that Proxmox generates: POST /storage ("autogen") done right away, then the job of checks;
    ///     the key returned by Proxmox is never logged nor audited; it is kept for a short time (<see cref="StorageKeptKeys" />), so that the same
    ///     request sent again gives it back when its answer was lost.
    /// </summary>
    Task<StorageAddResultDto> AddWithKeyAsync(string datacenterId, StorageAddRequest request, AppUser user, CancellationToken ct);
}

/// <summary>
///     Adding an NFS or a PBS to the whole cluster (datacenter page). Rules: <see cref="StorageAddRules" />. The PBS password only
///     passes through: sent in the body of POST /storage (never in a URL), absent from the logs, the audit and the job.
/// </summary>
internal sealed class StorageAddService(
    IInventoryService inventory,
    IProxmoxClientFactory clients,
    IPbsServerRepository pbsServers,
    IJobRunner jobs,
    IAuditService audit,
    ISettingsService settings,
    NodeSshService ssh,
    StorageKeptKeys keptKeys,
    TimeProvider time,
    ILogger<StorageAddService> logger,
    Func<string, CancellationToken, Task<IPAddress[]>>? resolve = null) : IStorageAddService
{
    public async Task<IReadOnlyList<NfsExportDto>> NfsExportsAsync(string datacenterId, string server, CancellationToken ct)
    {
        if (StorageAddRules.Server(server) is { } error)
            throw ApiException.Validation(error);
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var node = (await inventory.GetNodesAsync(datacenter, ct)).Where(n => n.Online).Select(n => n.Name).Order(StringComparer.Ordinal).FirstOrDefault()
                   ?? throw ApiException.InvalidState(Messages.StorageAdd_NoNode);
        var exports = await clients.CreateReader(datacenter).GetAsync<JsonElement>($"nodes/{node}/scan/nfs",
            new Dictionary<string, string?> { ["server"] = server.Trim() }, ct);
        return exports.ValueKind != JsonValueKind.Array
            ? []
            : exports.EnumerateArray()
                .Where(e => e.TryGetProperty("path", out var path) && path.ValueKind == JsonValueKind.String)
                .Select(e => new NfsExportDto
                {
                    Path = e.GetProperty("path").GetString()!,
                    Clients = e.TryGetProperty("options", out var options) && options.ValueKind == JsonValueKind.String ? options.GetString() : null
                })
                .OrderBy(e => e.Path, StringComparer.Ordinal)
                .ToList();
    }

    public async Task<StorageFingerprintDto> PbsFingerprintAsync(string datacenterId, string server, CancellationToken ct)
    {
        if (StorageAddRules.Server(server) is { } error)
            throw ApiException.Validation(error);
        // The wilco server connects by itself: never to its loopback, a link-local address or a metadata service.
        if (OutboundAddressRules.IsForbiddenHost(server))
            throw ApiException.Validation(Messages.Validation_Webhook_Forbidden);
        await inventory.GetDatacenterAsync(datacenterId, ct);
        var host = server.Trim();
        var lookup = resolve ?? ((name, token) => Dns.GetHostAddressesAsync(name, token));
        // A name resolving to a forbidden address is refused like the address written as is.
        try
        {
            await WebhookSender.ResolveAllowedAsync(host, lookup, ct);
        }
        catch (HttpRequestException)
        {
            throw ApiException.Validation(Messages.Validation_Webhook_Forbidden);
        }
        catch (SocketException)
        {
            // Name not found: the read below says so with the reason of the connection.
        }

        // PBS declared in wilco: its pinned fingerprint, reliable (checked on every wilco call).
        var known = (await pbsServers.GetAllAsync(ct)).FirstOrDefault(p =>
            Uri.TryCreate(p.ApiUrl, UriKind.Absolute, out var url) && string.Equals(url.Host, host, StringComparison.OrdinalIgnoreCase));
        if (known?.TlsFingerprint is { Length: > 0 } pinned)
            return StorageAddRules.PbsFingerprint(pinned, false, null, false, null);

        // Otherwise: the certificate presented by the server, read during the handshake (test client, read-only, no usable token).
        // The name is resolved and checked again at connection time: a second DNS answer pointing to a forbidden address is refused.
        var capture = new CertificateCapture();
        var probe = clients.CreateForTest(new ProxmoxConnection
        {
            DatacenterId = "storage-probe", DatacenterName = host, ApiUrl = $"https://{host}:{StorageAddRules.PbsPort}", TokenId = "probe@pbs!probe",
            TokenSecret = "-", Kind = EndpointKind.Pbs
        }, capture, (endPoint, token) => WebhookSender.ConnectGuardedAsync(endPoint, lookup, token));
        string? failure = null;
        try
        {
            await probe.GetAsync<JsonElement>("version", ct: ct);
        }
        catch (ApiException ex)
        {
            failure = ex.Message;
        }

        // PBS declared in "Check" (neither fingerprint nor CA): its certificate is recognized, the storage needs no fingerprint.
        var declaredVerify = known is { VerifyTls: true, TlsFingerprint: null or "", TlsCaCertificate: null or "" };
        return StorageAddRules.PbsFingerprint(null, declaredVerify, capture.Fingerprint, capture.PubliclyTrusted, failure);
    }

    public async Task<JobDto> AddAsync(string datacenterId, StorageAddRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        // A key generated without the route that returns it would be lost: only through AddWithKeyAsync.
        if (request is { Type: StorageAddType.Pbs, Encryption: PbsEncryptionMode.Generate })
            throw ApiException.Validation(Messages.PbsEncryption_GenerateRoute);
        return (await AddCoreAsync(datacenterId, request, user, ct)).Job!;
    }

    public async Task<StorageAddResultDto> AddWithKeyAsync(string datacenterId, StorageAddRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request is not { Type: StorageAddType.Pbs, Encryption: PbsEncryptionMode.Generate })
            throw ApiException.Validation(Messages.PbsEncryption_GenerateRoute);
        return await AddCoreAsync(datacenterId, request, user, ct);
    }

    private async Task<StorageAddResultDto> AddCoreAsync(string datacenterId, StorageAddRequest request, AppUser user, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var label = StorageAddRules.Describe(request);
        // Arming checked first (veto read again, as for a write): refusal audited, without reading or checking anything.
        try
        {
            await clients.EnsureArmedAsync(datacenter, user, OperationCodes.ForAudit(AuditActions.StorageAdd, null), ct);
        }
        catch (ApiException ex)
        {
            await audit.LogAsync(user, AuditActions.StorageAdd, AuditEntityTypes.Datacenter, datacenter.Id, new AuditContext
            {
                EntityName = request.Id, Datacenter = datacenter, Success = false, Detail = AuditDetail.Failure(label, ex.Message)
            });
            throw;
        }

        var reader = clients.CreateReader(datacenter);
        var existing = (await reader.GetAsync<List<JsonElement>>("storage", ct: ct))
            .Select(s => s.TryGetProperty("storage", out var id) ? id.GetString() : null).OfType<string>().ToList();
        // Added by a former try whose answer, with the key, was lost: this one gives the key back, and adds nothing.
        var id = request.Id.Trim();
        var generate = request is { Type: StorageAddType.Pbs, Encryption: PbsEncryptionMode.Generate };
        var key = generate && existing.Contains(id, StringComparer.Ordinal) ? await keptKeys.FindAsync(reader, datacenter.Id, request, user, ct) : null;
        var created = key is not null;
        if (created)
            existing.Remove(id);
        // PBS without a fingerprint: admitted only if its certificate is recognized (read again here, never taken from the request).
        var trusted = request is { Type: StorageAddType.Pbs } && string.IsNullOrWhiteSpace(request.Fingerprint) && StorageAddRules.Server(request.Server) is null
                      && (await PbsFingerprintAsync(datacenter.Id, request.Server, ct)).Trusted;
        var nodes = (await inventory.GetNodesAsync(datacenter, ct)).OrderBy(n => n.Name, StringComparer.Ordinal).ToList();
        if (StorageAddRules.Validate(request, existing, trusted, [.. nodes.Select(n => n.Name)]) is { } error)
        {
            await audit.LogAsync(user, AuditActions.StorageAdd, AuditEntityTypes.Datacenter, datacenter.Id, new AuditContext
            {
                EntityName = request.Id, Datacenter = datacenter, Success = false, Detail = AuditDetail.Failure(label, error)
            });
            throw ApiException.Validation(error);
        }

        // Limited to nodes (local types, or choice of the advanced settings): creation and access only look at those.
        if (request.Nodes.Count > 0)
            nodes = [.. nodes.Where(n => request.Nodes.Contains(n.Name, StringComparer.Ordinal))];
        if (nodes.All(n => !n.Online))
            throw ApiException.InvalidState(Messages.StorageAdd_NoNode);
        var form = StorageAddRules.Form(request);
        var phases = new List<JobPhase>();

        // Directory to create: the folder first, on each chosen node (signed SSH key, "dir-create", armed and audited); a node in
        // failure or offline stops everything before the declaration in Proxmox.
        if (StorageAddRules.CreatesFolder(request))
        {
            var path = request.Path!.Trim();
            var folders = nodes.Select(n => new JobStep(F(Messages.StorageAdd_Step_Folder, n.Name), (context, token) => CreateFolderAsync(datacenter, user, n, path, label, context, token))
            {
                Guard = true
            }).ToList();
            phases.Add(JobPhase.Of(Messages.StorageAdd_FolderPhase, folders, nodes.Count, blocking: true, Messages.StorageAdd_FolderPhaseDescription));
        }

        // Once Proxmox has made the key, nothing that fails afterwards may keep it from its owner.
        StorageAddResultDto KeyAlone(Exception ex)
        {
            logger.LogError(ex, "Stockage {Storage} de {Datacenter} ajouté, suite non lancée", id, datacenter.Name);
            return Added(null, F(Messages.StorageAdd_KeyButNoJob, id, ex.Message));
        }

        StorageAddResultDto Added(JobDto? job, string? warning) => new()
        {
            Job = job, Warning = warning, EncryptionKey = key, Fingerprint = key is null ? null : PbsEncryptionRules.ReadKey(key).Fingerprint
        };

        if (created)
            await audit.LogAsync(user, AuditActions.StorageAdd, AuditEntityTypes.Datacenter, datacenter.Id, new AuditContext
            {
                EntityName = id, Datacenter = datacenter, Detail = AuditDetail.Of(nameof(Messages.AuditText_StorageAdd_KeyGiven), label)
            });
        // Key generated by Proxmox: creation right away, to return the key in the response (the job now only checks).
        else if (generate)
        {
            try
            {
                await CreateCoreAsync(datacenter, user, id, label, async writer =>
                {
                    // To its end even if the request is cut: the key exists only in this answer.
                    var answer = await writer.PostDataAsync<JsonElement>("storage", form, CancellationToken.None);
                    created = true;
                    key = PbsEncryptionRules.GeneratedKey(answer);
                    if (key is not null)
                        keptKeys.Keep(datacenter.Id, request, user, key);
                    return key;
                });
            }
            catch (Exception ex) when (created)
            {
                return KeyAlone(ex);
            }
        }

        // Creation first (Guard: on failure, no check is launched), then access from each node, all at the same time.
        var steps = new List<JobStep>
        {
            new(F(Messages.StorageAdd_Step_Create, id), token => generate ? Task.FromResult<string?>(null) : CreateAsync(datacenter, user, id, label, form, token))
            {
                Guard = true
            }
        };
        // Added disabled: Proxmox mounts it nowhere, its access cannot be "active" (it is checked on activation).
        if (request.Enabled)
            steps.AddRange(nodes.Select(n => new JobStep(F(Messages.StorageAdd_Step_Check, n.Name), (context, token) => CheckAsync(datacenter, n.Name, n.Online, id, context, token))));
        phases.Add(JobPhase.Of(Messages.StorageAdd_Phase, steps, nodes.Count, blocking: false, Messages.StorageAdd_PhaseDescription));
        try
        {
            return Added(await jobs.StartPhasesAsync(ToolIds.StorageAdd, F(Messages.StorageAdd_Title, id), datacenter, user, phases,
                $"/datacenters/{Uri.EscapeDataString(datacenter.Id)}"), null);
        }
        catch (Exception ex) when (created)
        {
            return KeyAlone(ex);
        }
    }

    /// <summary>
    ///     "dir-create" on a node (arming veto and audit by <see cref="NodeSshService" />): "already there" or "created"; a refusal
    ///     or an offline node makes the step fail (nothing is declared in Proxmox).
    /// </summary>
    private async Task<string?> CreateFolderAsync(DatacenterRecord datacenter, AppUser user, NodeSummary node, string path, string label, JobStepContext context,
        CancellationToken ct)
    {
        if (!node.Online)
            throw ApiException.InvalidState(F(Messages.StorageAdd_Offline, node.Name));
        var run = await ssh.RunAsync(datacenter, node.Name, NodeSshCommand.DirCreate, user, static _ => Task.CompletedTask, ct, path, auditDetails: label,
            auditAction: AuditActions.StorageDirCreate);
        if (!run.Success)
            throw ApiException.InvalidState(run.Error ?? run.Tail ?? F(Messages.StorageAdd_Unreachable, path, node.Name));
        await context.ReportAsync(run.Output.Contains("exists=", StringComparison.Ordinal)
            ? F(Messages.StorageAdd_FolderExists, path, node.Name)
            : F(Messages.StorageAdd_FolderCreated, path, node.Name));
        return null;
    }

    /// <summary>POST /storage through the armed client (arming veto), audited on success and failure; the form is never logged.</summary>
    private async Task<string?> CreateAsync(DatacenterRecord datacenter, AppUser user, string id, string label,
        IReadOnlyList<KeyValuePair<string, string?>> form, CancellationToken ct)
    {
        await CreateCoreAsync(datacenter, user, id, label, writer => writer.PostAsync("storage", form, ct));
        return null;
    }

    /// <summary>The sending of POST /storage (<paramref name="post" />) audited; what it returns (the generated key) is never logged.</summary>
    private async Task<string?> CreateCoreAsync(DatacenterRecord datacenter, AppUser user, string id, string label, Func<ProxmoxClient, Task<string?>> post)
    {
        var stopwatch = Stopwatch.StartNew();
        var context = new AuditContext { EntityName = id, Datacenter = datacenter, Details = label };
        try
        {
            var result = await post(clients.CreateWriter(datacenter, user));
            await audit.LogAsync(user, AuditActions.StorageAdd, AuditEntityTypes.Datacenter, datacenter.Id, context with { Duration = stopwatch.Elapsed });
            inventory.Invalidate(datacenter.Id);
            logger.LogInformation("Stockage {Storage} ajouté à {Datacenter} par {User} : {Label}", id, datacenter.Name, user.Email, label);
            return result;
        }
        catch (ApiException ex)
        {
            await audit.LogAsync(user, AuditActions.StorageAdd, AuditEntityTypes.Datacenter, datacenter.Id, context with
            {
                Success = false, Duration = stopwatch.Elapsed, Detail = AuditDetail.Failure(label, ex.Message)
            });
            throw;
        }
    }

    /// <summary>
    ///     Access from a node: GET /nodes/{node}/storage/{id}/status read again until "active", at most the "stockage.ajout.attente" delay;
    ///     an offline node is not queried (warning).
    /// </summary>
    private async Task<string?> CheckAsync(DatacenterRecord datacenter, string node, bool online, string id, JobStepContext context, CancellationToken ct)
    {
        if (!online)
        {
            context.Warn(F(Messages.StorageAdd_Offline, node));
            return null;
        }

        var deadline = time.GetUtcNow() + TimeSpan.FromSeconds(Math.Max(1, settings.GetInteger(StorageSettings.ReachSeconds)));
        var poll = TimeSpan.FromSeconds(Math.Max(1, settings.GetInteger(MaintenanceSettings.PollSeconds)));
        string? last = null;
        while (true)
        {
            try
            {
                if (StorageAddRules.IsActive(await clients.CreateReader(datacenter).GetAsync<JsonElement>($"nodes/{node}/storage/{Uri.EscapeDataString(id)}/status", ct: ct)))
                    return null;
            }
            catch (ApiException ex)
            {
                last = ex.Message;
            }

            if (time.GetUtcNow() >= deadline)
                throw ApiException.InvalidState(last is null ? F(Messages.StorageAdd_Unreachable, id, node) : $"{F(Messages.StorageAdd_Unreachable, id, node)} {last}");
            await Task.Delay(poll, time, ct);
        }
    }
}
