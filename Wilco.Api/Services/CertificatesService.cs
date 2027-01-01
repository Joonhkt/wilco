using Wilco.Connecteur.Proxmox;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Entities.Validation;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Connectors;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Services;

/// <summary>
///     Certificates page (Administration, infra admin): certificates presented by the nodes and pinned fingerprints of the datacenters;
///     import of a certificate onto a node and "Enable ACME" by the armed client (arming veto), audited on success as on failure;
///     audit trail of the import of wilco's certificate (reloaded by the interface, no write to Proxmox).
/// </summary>
public interface ICertificatesService
{
    Task<CertificatesOverviewDto> GetAsync(CancellationToken ct);

    Task<OperationResult> ImportNodeAsync(string datacenterId, string node, NodeCertificateImportRequest request, AppUser user, CancellationToken ct);

    Task<OperationResult> ActivateAcmeAsync(string datacenterId, string node, AcmeActivationRequest request, AppUser user, CancellationToken ct);

    Task AuditWilcoAsync(WilcoCertificateAuditRequest request, AppUser user, CancellationToken ct);

    /// <summary>"Accept the new fingerprint" of a datacenter: arming, fingerprint read again at the time of the action, audited on success as on
    /// failure.</summary>
    Task AcceptFingerprintAsync(string datacenterId, FingerprintAcceptRequest request, AppUser user, CancellationToken ct);
}

internal sealed class CertificatesService(
    IDatacenterRepository datacenters,
    IPbsServerRepository pbsServers,
    IGatusClient gatus,
    IDbContextFactory<WilcoDbContext> contexts,
    IInventoryService inventory,
    IProxmoxClientFactory clients,
    ITaskTracker tracker,
    IAuditService audit,
    ISettingsService settings,
    TimeProvider time,
    ILogger<CertificatesService> logger) : ICertificatesService
{
    private static string E(string value) => Uri.EscapeDataString(value);

    private (int Warning, int Critical) Thresholds()
    {
        var warning = (int)settings.GetInteger(HealthSettings.CertificateWarningDays);
        return (warning, (int)Math.Min(warning, settings.GetInteger(HealthSettings.CertificateCriticalDays)));
    }

    public async Task<CertificatesOverviewDto> GetAsync(CancellationToken ct)
    {
        var (warning, critical) = Thresholds();
        var now = time.GetUtcNow();
        var entries = new List<CertificateEntryDto>();
        var pinned = new List<CertificateEntryDto>();
        var skipped = new List<string>();
        foreach (var dc in await datacenters.GetAllAsync(ct))
        {
            if (!string.IsNullOrWhiteSpace(dc.TlsFingerprint))
            {
                pinned.Add(new CertificateEntryDto
                {
                    Group = CertificateGroup.Pinned, Name = dc.Name, Context = Messages.Certificates_Pinned_Datacenter, Origin = CertificateOrigin.Fingerprint,
                    State = CertificateState.Pinned, Fingerprint = dc.TlsFingerprint, DatacenterId = dc.Id, DatacenterName = dc.Name, Protection = dc.Protection
                });
            }

            try
            {
                var reader = clients.CreateReader(dc);
                var nodes = await reader.GetAsync<List<JsonElement>>("nodes", ct: ct);
                foreach (var node in nodes.Where(n => NodeParsers.Text(n, "status") == "online").Select(n => NodeParsers.Text(n, "node")).OfType<string>().Order())
                {
                    // A node gone down between the list and its reading does not prevent reading the following ones.
                    try
                    {
                        entries.Add(await NodeAsync(reader, dc, node, now, warning, critical, ct));
                    }
                    catch (ApiException ex)
                    {
                        skipped.Add(string.Format(CultureInfo.CurrentCulture, Messages.Certificates_Skipped, $"{dc.Name} / {node}", ex.Message));
                    }
                }
            }
            catch (ApiException ex)
            {
                skipped.Add(string.Format(CultureInfo.CurrentCulture, Messages.Certificates_Skipped, dc.Name, ex.Message));
                await MarkChangedAsync(dc, pinned, ct);
            }
        }

        foreach (var server in await pbsServers.GetAllAsync(ct))
        {
            try
            {
                entries.Add(await PbsAsync(clients.CreateReader(server), server, now, warning, critical, ct));
            }
            catch (ApiException ex)
            {
                // The technical reason stays in the log; the line says which of the causes (permission, token, PBS error, TLS, unreachable).
                logger.LogWarning(ex, "Certificat du PBS {Pbs} non lu : {Details}", server.Name, ex.TechnicalDetails ?? ex.Message);
                var proxmox = ex as ProxmoxApiException;
                entries.Add(UnreadPbs(server, CertificateRules.PbsFailure(proxmox?.ProxmoxStatus, proxmox?.Tls == true) switch
                {
                    // wilco's text (certificate refused, what to do), never the raw reason.
                    PbsReadFailure.Tls => ex.Message,
                    PbsReadFailure.Forbidden => Messages.Certificates_Pbs_Forbidden,
                    PbsReadFailure.TokenRefused => Messages.Certificates_Pbs_TokenRefused,
                    PbsReadFailure.ServerError => Messages.Certificates_Pbs_ServerError,
                    _ => Messages.Certificates_Pbs_Unreachable
                }));
            }
        }

        var names = (await datacenters.GetAllAsync(ct)).ToDictionary(d => d.Id, d => d);
        await using (var db = await contexts.CreateDbContextAsync(ct))
        {
            foreach (var card in await db.NodeManagementCards.AsNoTracking().Where(c => c.CertificateFingerprint != null).OrderBy(c => c.Node).ToListAsync(ct))
            {
                var dc = names.GetValueOrDefault(card.DatacenterId);
                pinned.Add(new CertificateEntryDto
                {
                    Group = CertificateGroup.Pinned, Name = card.Node, Context = string.Format(CultureInfo.CurrentCulture, Messages.Certificates_Pinned_Ipmi, card.Address),
                    Origin = CertificateOrigin.Fingerprint,
                    State = card.PresentedFingerprint is { Length: > 0 } presented && presented != card.CertificateFingerprint ? CertificateState.Changed : CertificateState.Pinned,
                    Fingerprint = card.CertificateFingerprint, DatacenterId = card.DatacenterId, DatacenterName = dc?.Name, Node = card.Node, Ipmi = true,
                    Protection = dc?.Protection ?? DatacenterProtection.Production
                });
            }
        }

        var watched = new List<CertificateEntryDto>();
        try
        {
            if (await gatus.IsConfiguredAsync(ct))
            {
                watched.AddRange((await gatus.GetEndpointsAsync(ct)).Where(e => e.CertificateDays is not null).OrderBy(e => e.CertificateDays).Select(e =>
                    new CertificateEntryDto
                    {
                        Group = CertificateGroup.Gatus, Name = e.Name, Context = e.Group, Origin = CertificateOrigin.Watched, DaysLeft = e.CertificateDays,
                        State = CertificateRules.State(e.CertificateDays, warning, critical)
                    }));
            }
        }
        catch (ApiException ex)
        {
            skipped.Add(string.Format(CultureInfo.CurrentCulture, Messages.Certificates_Skipped, "Gatus", ex.Message));
        }

        return new CertificatesOverviewDto { Entries = [.. entries, .. pinned, .. watched], WarningDays = warning, CriticalDays = critical, Skipped = skipped };
    }

    /// <summary>PBS whose certificate could not be read: its line "not read" with a short sentence (the technical reason stays in the PBS
    /// log).</summary>
    private static CertificateEntryDto UnreadPbs(DatacenterRecord server, string reason) => new()
    {
        Group = CertificateGroup.Nodes, Name = server.Name, Context = reason, Pbs = true, Origin = CertificateOrigin.Imported, State = CertificateState.Unread,
        DatacenterId = server.Id, DatacenterName = server.Name, Protection = server.Protection
    };

    /// <summary>Certificate served by a PBS (proxy.pem, port 8007), read through its API: read only.</summary>
    private static async Task<CertificateEntryDto> PbsAsync(ProxmoxClient reader, DatacenterRecord server, DateTimeOffset now, int warning, int critical,
        CancellationToken ct)
    {
        var certificates = NodeParsers.Certificates(await reader.GetAsync<JsonElement>("nodes/localhost/certificates/info", ct: ct), now, warning, critical);
        var served = certificates.FirstOrDefault(c => c.Filename == "proxy.pem") ?? (certificates.Count > 0 ? certificates[0] : null);
        return new CertificateEntryDto
        {
            Group = CertificateGroup.Nodes, Name = server.Name, Context = Messages.Certificates_Pbs_Context, Pbs = true,
            Origin = served is not null && served.Subject == served.Issuer ? CertificateOrigin.SelfSigned : CertificateOrigin.Imported,
            State = CertificateRules.State(served?.DaysLeft, warning, critical), NotBefore = served?.NotBefore, NotAfter = served?.NotAfter,
            DaysLeft = served?.DaysLeft, Subject = served?.Subject, Issuer = served?.Issuer, Fingerprint = served?.Fingerprint,
            SubjectAltNames = served?.SubjectAltNames ?? [], DatacenterId = server.Id, DatacenterName = server.Name, Protection = server.Protection
        };
    }

    private static async Task<CertificateEntryDto> NodeAsync(ProxmoxClient reader, DatacenterRecord dc, string node, DateTimeOffset now, int warning, int critical,
        CancellationToken ct)
    {
        var certificates = NodeParsers.Certificates(await reader.GetAsync<JsonElement>($"nodes/{E(node)}/certificates/info", ct: ct), now, warning, critical);
        var config = await reader.GetAsync<JsonElement>($"nodes/{E(node)}/config", ct: ct);
        var served = certificates.FirstOrDefault(c => c.Served);
        var acme = ClusterNodeOpsService.AcmeConfigured(config);
        return new CertificateEntryDto
        {
            Group = CertificateGroup.Nodes, Name = node, Context = string.Format(CultureInfo.CurrentCulture, Messages.Certificates_Node_Context, dc.Name),
            Origin = CertificateRules.NodeOrigin(served?.Filename, acme), State = CertificateRules.State(served?.DaysLeft, warning, critical),
            NotBefore = served?.NotBefore, NotAfter = served?.NotAfter, DaysLeft = served?.DaysLeft, Subject = served?.Subject, Issuer = served?.Issuer,
            Fingerprint = served?.Fingerprint, SubjectAltNames = served?.SubjectAltNames ?? [], DatacenterId = dc.Id, DatacenterName = dc.Name,
            ServesPinnedFingerprint = dc.TlsCaCertificate is null && CertificateRules.ServesPin(dc.TlsFingerprint, served?.Fingerprint),
            Protection = dc.Protection, Node = node, AcmeConfigured = acme, AcmeDomain = AcmeValue(config, "acmedomain0", "domain"),
            AcmeAccount = AcmeValue(config, "acme", "account")
        };
    }

    /// <summary>Value "key=…" of a property of /nodes/{nœud}/config ("domain=x,plugin=y"); null if absent.</summary>
    internal static string? AcmeValue(JsonElement config, string property, string key) =>
        config.ValueKind == JsonValueKind.Object && config.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()!.Split(',').Select(p => p.Split('=', 2)).FirstOrDefault(p => p.Length == 2 && p[0].Trim() == key)?[1].Trim()
            : null;

    public async Task<OperationResult> ImportNodeAsync(string datacenterId, string node, NodeCertificateImportRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var check = CertificateRules.CheckPem(request.Certificates, request.Key, time.GetUtcNow());
        if (!check.Valid)
            throw ApiException.Validation(CheckText(check.Error));
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var details = string.Format(CultureInfo.InvariantCulture, "certificat importé : {0}, expire le {1:yyyy-MM-dd}, empreinte {2}", check.Subject, check.NotAfter,
            check.Fingerprint);
        var servedBefore = await ServedPinnedAsync(datacenter, node, ct);
        // Certificate set again identically (same fingerprint as the pinned one): nothing to pin again, no wait nor false failure.
        if (!CertificateRules.NeedsRepin(servedBefore, check.Fingerprint))
            servedBefore = null;
        var result = await AuditedAsync(datacenter, user, AuditActions.NodeCertificate, node, details, async writer =>
        {
            // restart=1: pveproxy reloads the certificate; force=1: replaces the custom certificate already in place.
            await writer.PostAsync($"nodes/{E(node)}/certificates/custom",
                [new("certificates", request.Certificates.Trim()), new("key", request.Key.Trim()), new("force", "1"), new("restart", "1")], ct);
            return null;
        });
        // Missed re-pinning (the node does not present the set certificate in time): a warning, not a success.
        if (servedBefore is not null && !await RepinAsync(datacenter, node, servedBefore, check.Fingerprint, user, ct))
            return result with { Warning = string.Format(CultureInfo.CurrentCulture, Messages.Certificates_Repin_Warning, node) };
        return result;
    }

    /// <summary>
    ///     Fingerprint served by the node when it is the one pinned by its datacenter (no pinned CA), read BEFORE the import through the pinned
    ///     connection; null otherwise (nothing to pin again). Failed reading (node off, reading refused): null, so that the import itself is
    ///     attempted and audited.
    /// </summary>
    private async Task<string?> ServedPinnedAsync(DatacenterRecord datacenter, string node, CancellationToken ct)
    {
        if (datacenter.TlsCaCertificate is not null || string.IsNullOrWhiteSpace(datacenter.TlsFingerprint))
            return null;
        var (warning, critical) = Thresholds();
        JsonElement info;
        try
        {
            info = await clients.CreateReader(datacenter).GetAsync<JsonElement>($"nodes/{E(node)}/certificates/info", ct: ct);
        }
        catch (Exception ex) when (ex is ApiException or ProxmoxApiException or HttpRequestException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            return null;
        }

        var served = NodeParsers.Certificates(info, time.GetUtcNow(), warning, critical).FirstOrDefault(c => c.Served)?.Fingerprint;
        return CertificateRules.ServesPin(datacenter.TlsFingerprint, served) ? served : null;
    }

    /// <summary>
    ///     After the import on the node that served the pinned fingerprint, the main URL (without fallback) is probed with, as the only
    ///     accepted fingerprint, that of the certificate wilco has just set; the datacenter's fingerprint is only replaced if the node presents
    ///     exactly that certificate. Never an unknown fingerprint adopted; audited on success as on failure (same "edit" action).
    /// </summary>
    /// <returns>false if the node did not present the set certificate before the timeout (fingerprint kept); true otherwise.</returns>
    private async Task<bool> RepinAsync(DatacenterRecord datacenter, string node, string servedBefore, string? posted, AppUser user, CancellationToken ct)
    {
        var expected = ProxmoxValidator.NormalizeFingerprint(posted);
        var pbs = datacenter.Kind == EndpointKind.Pbs;
        var entityType = pbs ? AuditEntityTypes.PbsServer : AuditEntityTypes.Datacenter;
        var context = new AuditContext { EntityName = datacenter.Name, Datacenter = datacenter };
        var connection = ProxmoxConnection.From(datacenter) with { TlsFingerprint = expected, FallbackUrls = [] };
        var deadline = time.GetUtcNow().AddSeconds(settings.GetInteger(ProxmoxSettings.CertificateRestartSeconds));
        string? observed = null;
        while (expected is not null)
        {
            var capture = new CertificateCapture();
            try
            {
                await clients.CreateForTest(connection, capture).GetAsync<JsonElement>("version", ct: ct);
            }
            catch (Exception ex) when (ex is ProxmoxApiException or HttpRequestException)
            {
                // Old certificate still served (pveproxy not restarted yet) or node unreachable: new attempt until the timeout.
            }

            observed = capture.Fingerprint;
            if (CertificateRules.ShouldRepin(datacenter.TlsFingerprint, servedBefore, expected, observed))
                break;
            if (time.GetUtcNow() >= deadline)
            {
                var reason = string.Format(CultureInfo.CurrentCulture, Messages.Certificates_Repin_NotServed, observed ?? "-");
                await audit.LogAsync(user, AuditActions.Update, entityType, datacenter.Id, (context with { Detail = AuditDetail.Of(nameof(Messages.AuditText_Certificates_RepinFailed), node) })
                    .Failed(reason, TimeSpan.Zero));
                return false;
            }

            await Task.Delay(TimeSpan.FromSeconds(1), time, ct);
        }

        if (expected is null)
            return true;
        IEndpointRepository repository = pbs ? pbsServers : datacenters;
        // Read again just before writing: the fingerprint is only replaced if it has not changed in the meantime.
        if (await repository.GetAsync(datacenter.Id, ct) is not { } current || !CertificateRules.ServesPin(current.TlsFingerprint, servedBefore))
            return true;
        await repository.UpdateAsync(current with { TlsFingerprint = expected, UpdatedAt = time.GetUtcNow() }, ct);
        clients.Evict(current.Id);
        inventory.Invalidate(current.Id);
        await audit.LogAsync(user, AuditActions.Update, entityType, current.Id, context with
        {
            Datacenter = current,
            Detail = AuditDetail.Of(nameof(Messages.AuditText_Certificates_Repinned), node, current.TlsFingerprint ?? "-", expected)
        });
        return true;
    }

    public async Task<OperationResult> ActivateAcmeAsync(string datacenterId, string node, AcmeActivationRequest request, AppUser user, CancellationToken ct)
    {
        if (CertificateRules.CheckAcme(request) is { } invalid)
            throw ApiException.Validation(string.Format(CultureInfo.CurrentCulture, Messages.Certificates_Acme_Invalid, invalid));
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var reader = clients.CreateReader(datacenter);
        var details = string.Format(CultureInfo.InvariantCulture, "ACME activé : compte {0}, domaine {1}, défi {2}", request.Account, request.Domain,
            request.Dns ? "DNS " + request.DnsApi : "HTTP");
        return await AuditedAsync(datacenter, user, AuditActions.NodeAcme, node, details, async writer =>
        {
            // 1. Account: created if missing (task tracked), directory terms of service accepted.
            var directory = CertificateRules.AcmeDirectory(request.Staging);
            var accounts = await reader.GetAsync<List<JsonElement>>("cluster/acme/account", ct: ct);
            if (accounts.Any(a => NodeParsers.Text(a, "name") == request.Account))
            {
                // Existing account: its directory is fixed at creation, the "Test directory" box does not change it.
                var existing = await reader.GetAsync<JsonElement>($"cluster/acme/account/{E(request.Account)}", ct: ct);
                var current = existing.ValueKind == JsonValueKind.Object ? NodeParsers.Text(existing, "directory") : null;
                if (!CertificateRules.SameAcmeDirectory(current, directory))
                    throw ApiException.Validation(string.Format(CultureInfo.CurrentCulture, Messages.Certificates_Acme_DirectoryMismatch, request.Account, current));
            }
            else
            {
                var tos = await reader.GetAsync<JsonElement>("cluster/acme/tos", new Dictionary<string, string?> { ["directory"] = directory }, ct);
                var upid = await writer.PostAsync("cluster/acme/account",
                    [new("name", request.Account), new("contact", request.Email), new("directory", directory), new("tos_url", tos.ValueKind == JsonValueKind.String ? tos.GetString() : null)], ct);
                if (upid is not null)
                {
                    // Registration with Let's Encrypt takes a few seconds: the command waits for the account to exist.
                    await tracker.TrackAsync(datacenter, upid, $"ACME : compte {request.Account}", user);
                    var registration = await tracker.WaitAsync(upid, ct);
                    if (registration.State != TaskState.Ok)
                        throw ApiException.InvalidState(registration.ExitStatus ?? request.Account);
                }
            }

            // 2. DNS challenge: plugin specific to the node (wilco-<nœud>), variables in base64 as Proxmox expects.
            var plugin = request.Dns ? "wilco-" + node : null;
            if (plugin is not null)
            {
                var data = Convert.ToBase64String(Encoding.UTF8.GetBytes(CertificateRules.PluginData(request.DnsData)));
                var plugins = await reader.GetAsync<List<JsonElement>>("cluster/acme/plugins", ct: ct);
                if (plugins.Any(p => NodeParsers.Text(p, "plugin") == plugin))
                    await writer.PutAsync($"cluster/acme/plugins/{E(plugin)}", [new("api", request.DnsApi), new("data", data)], ct);
                else
                    await writer.PostAsync("cluster/acme/plugins", [new("id", plugin), new("type", "dns"), new("api", request.DnsApi), new("data", data)], ct);
            }

            // 3. Domain and account on the node, then 4. certificate order (task tracked; the old one stays if it fails).
            await writer.PutAsync($"nodes/{E(node)}/config",
                [new("acme", "account=" + request.Account), new("acmedomain0", "domain=" + request.Domain + (plugin is null ? "" : ",plugin=" + plugin))], ct);
            return await writer.PostAsync($"nodes/{E(node)}/certificates/acme/certificate", null, ct);
        });
    }

    private async Task<OperationResult> AuditedAsync(DatacenterRecord datacenter, AppUser user, string action, string node, string details,
        Func<ProxmoxClient, Task<string?>> write)
    {
        var stopwatch = Stopwatch.StartNew();
        var context = new AuditContext { EntityName = node, Datacenter = datacenter, Details = details };
        try
        {
            var upid = await write(clients.CreateWriter(datacenter, user));
            await audit.LogAsync(user, action, AuditEntityTypes.Node, node, context with { Duration = stopwatch.Elapsed, Upid = upid });
            if (upid is not null)
                await tracker.TrackAsync(datacenter, upid, $"{node} : {details}", user);
            return new OperationResult { Upid = upid };
        }
        catch (ApiException ex)
        {
            await audit.LogAsync(user, action, AuditEntityTypes.Node, node, context.Failed(ex.Message, stopwatch.Elapsed));
            throw;
        }
        catch (OperationCanceledException)
        {
            // Request cancelled (tab closed, timeout) after sending: the certificate may have been set, the failure is audited before propagating the
            // cancellation.
            await audit.LogAsync(user, action, AuditEntityTypes.Node, node, context.Failed(Messages.GuestOp_Audit_Canceled, stopwatch.Elapsed));
            throw;
        }
    }

    /// <summary>
    ///     Unreachable datacenter whose fingerprint is pinned (without CA): the certificate presented by its main URL is read; if it differs
    ///     from the pinned one (ACME renewal), its line switches to "Changed" with the fingerprint, issuer and expiry of the certificate read.
    ///     Nothing is adopted.
    /// </summary>
    private async Task MarkChangedAsync(DatacenterRecord dc, List<CertificateEntryDto> pinned, CancellationToken ct)
    {
        var index = pinned.FindIndex(e => e.DatacenterId == dc.Id);
        if (dc.TlsCaCertificate is not null || string.IsNullOrWhiteSpace(dc.TlsFingerprint) || index < 0)
            return;
        var capture = await PresentedAsync(dc, null, ct);
        if (CertificateRules.ChangedFingerprint(dc.TlsFingerprint, capture.Fingerprint) is { } changed)
        {
            pinned[index] = pinned[index] with
            {
                State = CertificateState.Changed, PresentedFingerprint = changed, PresentedIssuer = capture.Issuer, PresentedNotAfter = capture.NotAfter,
                PresentedPubliclyTrusted = capture.PubliclyTrusted
            };
        }
    }

    /// <summary>
    ///     Certificate presented by the datacenter's main URL (without fallback); <paramref name="accepted" />: only fingerprint allowed for the
    ///     handshake (null: the pinned one). A TLS or call error does not prevent reading the certificate.
    /// </summary>
    private async Task<CertificateCapture> PresentedAsync(DatacenterRecord dc, string? accepted, CancellationToken ct)
    {
        var capture = new CertificateCapture();
        var connection = ProxmoxConnection.From(dc) with { FallbackUrls = [] };
        if (accepted is not null)
            connection = connection with { TlsFingerprint = accepted };
        try
        {
            await clients.CreateForTest(connection, capture).GetAsync<JsonElement>("version", ct: ct);
        }
        catch (Exception ex) when (ex is ApiException or HttpRequestException)
        {
            // Certificate refused by pinning, or node unreachable: only the certificate read counts.
        }

        return capture;
    }

    public async Task AcceptFingerprintAsync(string datacenterId, FingerprintAcceptRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var datacenter = await datacenters.GetAsync(datacenterId, ct)
                         ?? throw ApiException.NotFound(string.Format(CultureInfo.CurrentCulture, Messages.Error_Datacenter_NotFound, datacenterId));
        var next = ProxmoxValidator.NormalizeFingerprint(request.NewFingerprint);
        var context = new AuditContext
        {
            EntityName = datacenter.Name, Datacenter = datacenter,
            Detail = AuditDetail.Of(nameof(Messages.AuditText_Certificates_FingerprintAccepted), datacenter.TlsFingerprint ?? "-", next ?? request.NewFingerprint)
        };
        try
        {
            await clients.EnsureArmedAsync(datacenter, user, OperationCodes.ForAudit(AuditActions.DatacenterFingerprintAccept, null), ct);
            var observed = datacenter.TlsCaCertificate is null && next is not null ? (await PresentedAsync(datacenter, next, ct)).Fingerprint : null;
            if (!CertificateRules.CanAcceptFingerprint(datacenter.TlsFingerprint, request.OldFingerprint, next, observed))
                throw ApiException.Conflict(Messages.Certificates_Accept_Changed);
            // Read again just before writing: nothing if the pinned fingerprint has changed in the meantime.
            if (await datacenters.GetAsync(datacenter.Id, ct) is not { } current || !CertificateRules.ServesPin(current.TlsFingerprint, request.OldFingerprint))
                throw ApiException.Conflict(Messages.Certificates_Accept_Changed);
            await datacenters.UpdateAsync(current with { TlsFingerprint = next, UpdatedAt = time.GetUtcNow() }, ct);
            clients.Evict(current.Id);
            inventory.Invalidate(current.Id);
            await audit.LogAsync(user, AuditActions.DatacenterFingerprintAccept, AuditEntityTypes.Datacenter, current.Id, context with { Datacenter = current });
        }
        catch (ApiException ex)
        {
            await audit.LogAsync(user, AuditActions.DatacenterFingerprintAccept, AuditEntityTypes.Datacenter, datacenter.Id, context.Failed(ex.Message, TimeSpan.Zero));
            throw;
        }
    }

    public async Task AuditWilcoAsync(WilcoCertificateAuditRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var details = string.Format(CultureInfo.InvariantCulture, "certificat de Wilco {0} : {1}, expire le {2:yyyy-MM-dd}, empreinte {3}",
            request.Asked ? "à remplacer" : request.Regenerated ? "régénéré" : "importé", request.Subject, request.NotAfter, request.Fingerprint);
        var context = new AuditContext { EntityName = "Wilco", Details = details };
        await audit.LogAsync(user, request.Regenerated ? AuditActions.WilcoCertificateRegenerate : AuditActions.WilcoCertificateImport, AuditEntityTypes.Setting, "tls",
            request.Success ? context : context.Failed(request.Error ?? "", TimeSpan.Zero));
    }

    /// <summary>Reason for a refusal of the immediate check, readable.</summary>
    public static string CheckText(string? error) => error switch
    {
        CertificateRules.ErrorKey => Messages.Certificates_Check_Key,
        CertificateRules.ErrorExpired => Messages.Certificates_Check_Expired,
        CertificateRules.ErrorNoKey => Messages.Certificates_Check_NoKey,
        CertificateRules.ErrorEmpty => Messages.Certificates_Check_Empty,
        CertificateRules.ErrorTooBig => Messages.Certificates_Check_TooBig,
        CertificateRules.ErrorWrite => Messages.Certificates_Check_Write,
        _ => Messages.Certificates_Check_Unreadable
    };
}
