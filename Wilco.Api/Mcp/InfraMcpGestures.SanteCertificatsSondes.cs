using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Validation;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using Wilco.Api.Controllers;
using Wilco.Api.Exceptions;

namespace Wilco.Api.Mcp;

/// <summary>
///     Functions through the MCP server (every new function is there too): action
///     of a Health item, certificates and ACME, Gatus probes, Docker containers sorted by image date. Each tool reuses the service of the
///     page (never a second write path) and the right of its action (<see cref="McpMirrorAttribute" />); a write to a datacenter
///     is armed (request that names the target and the action), audited by its service.
/// </summary>
internal sealed partial class InfraMcpGestures
{
    private const string ProbeTypes = "http, tcp, udp, icmp, dns, ssh, starttls, tls, grpc, websocket, sctp, domainexpiration, certificateexpiration, external";

    // ------------------------------------------------------------------ health

    [McpServerTool(Name = "diagnose_health_point", Title = "Diagnose a health item", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Diagnose one get_health item (target, check, subject): cause, proposed gesture and target, certificate fingerprints, and whether fix_health_point can do it now.")]
    [McpMirror(typeof(HealthController), nameof(HealthController.DiagnoseAsync))]
    public Task<string> DiagnoseHealthPointAsync([Description("target of the item (get_health).")] [Required] [MaxLength(64)] string target,
        [Description("check of the item (get_health).")] [Required] [MaxLength(128)] string check,
        [Description("subject of the item (get_health); omit when it has none.")] [MaxLength(256)] string? subject = null, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            await gate.CheckAsync(Mirror(), new McpTarget(target.Trim()), Tool(), false, ct);
            var fix = await fixes.DiagnoseAsync(gate.User, target.Trim(), check.Trim(), TextRules.NullIfBlank(subject), ct)
                      ?? throw new McpException(Messages.Error_Mcp_HealthPointUnknown);
            return InfraMcpRules.HealthFix(fix, await gate.IsPbsTargetAsync(target.Trim(), ct), FixPreviewId(target.Trim(), fix));
        });

    [McpServerTool(Name = "fix_health_point", Title = "Fix a health item", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Apply the gesture diagnose_health_point proposes for one get_health item, only that one; the request names item, target, gesture. Without previewId, may answer a preview." + Arming)]
    [McpMirror(typeof(HealthController), nameof(HealthController.FixAsync))]
    public Task<string> FixHealthPointAsync([Description("target of the item (get_health).")] [Required] [MaxLength(64)] string target,
        [Description("check of the item (get_health).")] [Required] [MaxLength(128)] string check,
        [Description("subject of the item (get_health); omit when it has none.")] [MaxLength(256)] string? subject = null,
        [Description("previewId given by diagnose_health_point, once the person agreed.")] [MaxLength(32)] string? previewId = null, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            // A PBS server item: clear message, without an audited access refusal.
            if (await gate.IsPbsTargetAsync(target.Trim(), ct))
                throw new McpException(Messages.Error_Mcp_HealthFixOutside);
            DatacenterDto dc;
            try
            {
                dc = await gate.DatacenterAsync(target.Trim(), ct, Tool());
            }
            catch (McpException ex)
            {
                throw new McpException(Messages.Error_Mcp_HealthFixOutside, ex);
            }

            await gate.CheckAsync(Mirror(), new McpTarget(dc.Id), Tool(), true, ct);
            var point = (Check: check.Trim(), Subject: TextRules.NullIfBlank(subject));
            var fix = await FixableAsync(dc, point.Check, point.Subject, ct);
            // List or choice: only the one of the diagnosis shown to the person; another one is shown first, and nothing is done.
            if (InfraMcpRules.HealthFixNeedsPreview(fix) && FixPreviewId(dc.Id, fix) is var expected && !McpPreviewRules.Check(expected, previewId))
                return (string.IsNullOrWhiteSpace(previewId) ? "" : Messages.Mcp_SMasse_PreviewChanged + Environment.NewLine) + InfraMcpRules.HealthFix(fix, previewId: expected);
            var (wanted, shown) = (Name(dc, fix, point.Subject, point.Check), fix.Shown);
            var record = await inventory.GetDatacenterAsync(dc.Id, ct);
            return await gate.RunArmedAsync([new McpGesture(record, TokenArmingRules.HealthFix, null, wanted)], async () =>
            {
                // Diagnosis re-read under the approval: an action other than the one approved is never performed.
                var again = await fixes.DiagnoseAsync(gate.User, dc.Id, point.Check, point.Subject, ct);
                if (!InfraMcpRules.CanFix(again) || Name(dc, again!, point.Subject, point.Check) != wanted)
                    throw new McpException(Messages.Error_Mcp_HealthFixChanged);
                // What was seen for the approved request (named fingerprint), never the re-read: the action refuses a changed ground.
                var result = await fixes.ApplyAsync(gate.User, dc.Id, point.Check, point.Subject, ct, shown)
                             ?? throw new McpException(string.Format(C, Messages.Error_Mcp_HealthFixNone, again!.Cause));
                return InfraMcpRules.Operation(string.Format(C, Messages.Mcp_What_HealthFix, wanted), result);
            }, ct);
        });

    private static string FixPreviewId(string target, HealthFixDto fix) => InfraMcpRules.HealthFixPreviewId(target, fix);

    private static string Name(DatacenterDto dc, HealthFixDto fix, string? subject, string check) =>
        TokenArmingRules.HealthFixName(dc.Name, fix.TargetLabel ?? subject ?? check, fix.Gesture!, InfraMcpRules.HealthFixSeen(fix));

    /// <summary>
    ///     Proposed and feasible action of this item, with what the diagnosis shows (<see cref="HealthFixDto.Shown" />); unknown item, without
    ///     an action or blocked: refusal.
    /// </summary>
    private async Task<HealthFixDto> FixableAsync(DatacenterDto dc, string check, string? subject, CancellationToken ct)
    {
        var fix = await fixes.DiagnoseAsync(gate.User, dc.Id, check, subject, ct) ?? throw new McpException(Messages.Error_Mcp_HealthPointUnknown);
        return InfraMcpRules.CanFix(fix) ? fix : throw new McpException(string.Format(C, Messages.Error_Mcp_HealthFixNone, fix.Blocker ?? fix.Cause));
    }

    // ------------------------------------------------------------------ certificats

    [McpServerTool(Name = "list_certificates", Title = "List certificates", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Certificates page: the interface, nodes, PBS, IPMI and Gatus probes, with state and days left (closest expiry first).")]
    [McpMirror(typeof(CertificatesController), nameof(CertificatesController.GetAsync))]
    public Task<string> ListCertificatesAsync([Description("Max lines (default 100, at most 500).")] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null,
        CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            await gate.CheckAsync(Mirror(), new McpTarget(""), Tool(), false, ct);
            // Certificate of the UI (passed by it to the API): the same list as the Certificates page.
            var overview = await certificates.GetAsync(ct);
            if (await webCertificate.GetAsync(ct) is { } served)
                overview = overview with
                {
                    Entries = [CertificateRules.WilcoEntry(served, publicAddress.Url, overview.WarningDays, overview.CriticalDays, time.GetUtcNow()), .. overview.Entries]
                };
            return InfraMcpRules.Certificates(overview, InfraMcpRules.Limit(limit));
        });

    [McpServerTool(Name = "enable_acme", Title = "Enable ACME on a node", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Enable ACME (Let's Encrypt) on a node, like Enable ACME on the Certificates page: account, e-mail, domain, HTTP or DNS challenge. " +
                 "The arming request names the node." + Arming)]
    [McpMirror(typeof(CertificatesController), nameof(CertificatesController.ActivateAcmeAsync))]
    public Task<string> EnableAcmeAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description("Node name.")] [Required] [MaxLength(64)] string node,
        [Description("Domain of the node certificate (pve1.example.com).")] [Required] [MaxLength(253)] string domain,
        [Description("E-mail of the ACME account.")] [Required] [MaxLength(254)] string email,
        [Description("ACME account name (default 'default').")] [MaxLength(64)] string account = "default",
        [Description("DNS challenge instead of HTTP (default false).")] bool dns = false,
        [Description("DNS only: Proxmox DNS plugin API (cf, ovh...).")] [MaxLength(64)] string? dnsApi = null,
        [Description("DNS only: plugin data (KEY=value lines). Never logged.")] [MaxLength(4096)] string? dnsData = null,
        [Description("Staging directory of Let's Encrypt (test certificates).")] bool staging = false, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var dc = await gate.DatacenterAsync(datacenter, ct, Tool());
            await gate.CheckAsync(Mirror(), new McpTarget(dc.Id), Tool(), true, ct);
            var target = node.Trim();
            if (ProxmoxValidator.NodeName(target) is { } nodeError)
                throw new McpException(nodeError);
            var request = new AcmeActivationRequest
            {
                Account = account.Trim(), Email = email.Trim(), Domain = domain.Trim(), Dns = dns, DnsApi = dnsApi?.Trim() ?? "",
                DnsData = dnsData ?? "", Staging = staging
            };
            var record = await inventory.GetDatacenterAsync(dc.Id, ct);
            return await gate.RunArmedAsync([new McpGesture(record, TokenArmingRules.Acme, null, target)], async () =>
                InfraMcpRules.Operation(string.Format(C, Messages.Mcp_What_Acme, target), await certificates.ActivateAcmeAsync(dc.Id, target, request, gate.User, ct)), ct);
        });

    // ------------------------------------------------------------------ sondes Gatus

    [McpServerTool(Name = "list_probes", Title = "List Gatus probes", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Gatus probes of the Probes page: id, name, type, target, client and interval. Optional client code filter.")]
    [McpMirror(typeof(SondesController), nameof(SondesController.ListAsync))]
    public Task<string> ListProbesAsync([Description("Client code; omit for all.")] [MaxLength(64)] string? client = null,
        [Description("Max lines (default 100, at most 500).")] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            await gate.CheckAsync(Mirror(), new McpTarget(""), Tool(), false, ct);
            var code = TextRules.NullIfBlank(client);
            // Same rule as the page (body of the action, which the gate does not replay): without "Integrations", the client seen only.
            var manages = UserRoles.ManageIntegrations.Split(',').Any(gate.User.Roles.Contains);
            bool allowed;
            try
            {
                allowed = await SondesController.CanReadAsync(manages, access.Current, code, clients, ct);
            }
            catch (ApiException ex)
            {
                throw new McpException(ex.Message, ex);
            }

            if (!allowed)
                // Without "Integrations" and without a client: the reason, not "Client introuvable : . ".
                throw new McpException(code is null ? Messages.Mcp_Probe_ClientRequired : string.Format(C, Messages.Clients_Error_NotFound, code));
            var list = await probes.ListAsync(code, ct);
            return list.Count == 0 ? Messages.Mcp_Probe_None : InfraMcpRules.Lines(list, InfraMcpRules.Probe, InfraMcpRules.Limit(limit));
        });

    [McpServerTool(Name = "create_probe", Title = "Create a Gatus probe", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Create a Gatus probe (Probes page, '$' refused). Type: " + ProbeTypes + ".")]
    [McpMirror(typeof(SondesController), nameof(SondesController.AddAsync))]
    public Task<string> CreateProbeAsync([Description("Client code.")] [Required] [MaxLength(64)] string client,
        [Description("Probe name.")] [Required] [MaxLength(ProbeValidator.MaxName)] string name,
        [Description("Type: " + ProbeTypes + ".")] [Required] [MaxLength(32)] string type,
        [Description("Target: URL, host:port, address or domain, as the type needs.")] [Required] [MaxLength(ProbeValidator.MaxTarget)] string target,
        [Description("Gatus conditions ([STATUS] == 200, [RESPONSE_TIME] < 500...).")] string[]? conditions = null,
        [Description("Interval in seconds (5 to 86400, default 60).")] [Range(5, 86400)] int intervalSeconds = 60,
        [Description("Alert after this many failures in a row (0: never).")] [Range(0, ProbeValidator.MaxAlertAfterFailures)] int alertAfterFailures = 0,
        [Description("HTTP method (http only).")] [MaxLength(16)] string? method = null,
        [Description("Accept an invalid TLS certificate.")] bool insecure = false,
        [Description("gRPC only: TLS.")] bool grpcTls = false,
        [Description("ssh only: account name (the password is a Gatus variable, never given here).")] [MaxLength(100)] string? sshUsername = null, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            await gate.CheckAsync(Mirror(), new McpTarget(""), Tool(), true, ct);
            var request = BuildProbe(client, name, type, target, conditions, intervalSeconds, alertAfterFailures, method, insecure, grpcTls, sshUsername);
            return InfraMcpRules.Probe(await probes.AddAsync(request, gate.User, ct));
        });

    [McpServerTool(Name = "update_probe", Title = "Update a Gatus probe", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Update a Gatus probe (list_probes id), like Edit on the Probes page ('$' refused). Omitted fields keep their value; VM link, headers, body and DNS query are kept.")]
    [McpMirror(typeof(SondesController), nameof(SondesController.UpdateAsync))]
    public Task<string> UpdateProbeAsync([Description("Probe id (list_probes).")] [Range(1, int.MaxValue)] int id,
        [Description("Client code.")] [Required] [MaxLength(64)] string client,
        [Description("Probe name.")] [Required] [MaxLength(ProbeValidator.MaxName)] string name,
        [Description("Type: " + ProbeTypes + ".")] [Required] [MaxLength(32)] string type,
        [Description("Target: URL, host:port, address or domain, as the type needs.")] [Required] [MaxLength(ProbeValidator.MaxTarget)] string target,
        [Description("Gatus conditions ([STATUS] == 200, [RESPONSE_TIME] < 500...).")] string[]? conditions = null,
        [Description("Interval in seconds (5 to 86400).")] [Range(5, 86400)] int? intervalSeconds = null,
        [Description("Alert after this many failures in a row (0: never).")] [Range(0, ProbeValidator.MaxAlertAfterFailures)] int? alertAfterFailures = null,
        [Description("HTTP method (http only).")] [MaxLength(16)] string? method = null,
        [Description("Accept an invalid TLS certificate.")] bool? insecure = null,
        [Description("gRPC only: TLS.")] bool? grpcTls = null,
        [Description("ssh only: account name.")] [MaxLength(100)] string? sshUsername = null, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            await gate.CheckAsync(Mirror(), new McpTarget(""), Tool(), true, ct);
            // Start from the existing probe (link to the VM, headers, body, DNS query, SSH account) and replace only the fields provided.
            var existing = (await probes.ListAsync(null, ct)).FirstOrDefault(p => p.Id == id);
            var request = BuildProbe(client, name, type, target, conditions ?? existing?.Conditions.ToArray(), intervalSeconds ?? existing?.IntervalSeconds ?? 60,
                alertAfterFailures ?? existing?.AlertAfterFailures ?? 0, method ?? existing?.Options.Method, insecure ?? existing?.Options.Insecure ?? false,
                grpcTls ?? existing?.Options.GrpcTls ?? false, sshUsername ?? existing?.Options.SshUsername, existing);
            return InfraMcpRules.Probe(await probes.UpdateAsync(id, request, gate.User, ct));
        });

    [McpServerTool(Name = "delete_probe", Title = "Delete a Gatus probe", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Delete a Gatus probe (id from list_probes), like Delete on the Probes page.")]
    [McpMirror(typeof(SondesController), nameof(SondesController.DeleteAsync))]
    public Task<string> DeleteProbeAsync([Description("Probe id (list_probes).")] [Range(1, int.MaxValue)] int id, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            await gate.CheckAsync(Mirror(), new McpTarget(""), Tool(), true, ct);
            await probes.DeleteAsync(id, gate.User, ct);
            return string.Format(C, Messages.Mcp_Probe_Deleted, id);
        });

    /// <summary>Request of a probe; the validation (including the refusal of "$" variables) is that of the service, the same as the page.</summary>
    internal static ProbeRequest BuildProbe(string client, string name, string type, string target, string[]? conditions, int interval, int alertAfter,
        string? method, bool insecure, bool grpcTls, string? sshUsername = null, ProbeDto? existing = null)
    {
        if (!Enum.TryParse<ProbeType>(type.Trim(), true, out var kind) || !Enum.IsDefined(kind) || int.TryParse(type, out _))
            throw new McpException(string.Format(C, Messages.Error_Mcp_ProbeType, type));
        var request = new ProbeRequest
        {
            ClientCode = client.Trim(), Name = name.Trim(), Type = kind, Target = target.Trim(), Conditions = conditions ?? [], IntervalSeconds = interval,
            AlertAfterFailures = alertAfter, DatacenterId = existing?.DatacenterId, VmId = existing?.VmId,
            Options = (existing?.Options ?? new ProbeOptions()) with
            {
                Method = TextRules.NullIfBlank(method), Insecure = insecure, GrpcTls = grpcTls,
                SshUsername = TextRules.NullIfBlank(sshUsername)
            }
        };
        return ProbeValidator.Probe(request) is { } error ? throw new McpException(error) : request;
    }

    // ------------------------------------------------------------------ Docker

    [McpServerTool(Name = "list_docker_containers", Title = "List the Docker containers of a VM", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Docker containers of a VM declared as a Docker host (Docker page): name, image, state and image date. sort: 'name' (default) or " +
                 "'image-date' (newest image first).")]
    [McpMirror(typeof(DockerHostController), nameof(DockerHostController.ReadAsync))]
    public Task<string> ListDockerContainersAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Vm)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description("'name' (default) or 'image-date'.")] [AllowedValues("name", InfraMcpRules.SortImageDate)] string? sort = null,
        [Description("Max lines (default 100, at most 500).")] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var dc = await gate.DatacenterAsync(datacenter, ct);
            await gate.CheckAsync(Mirror(), new McpTarget(dc.Id, vmId), Tool(), false, ct);
            return InfraMcpRules.DockerContainers(await docker.ReadAsync(dc.Id, vmId, true, ct), sort, InfraMcpRules.Limit(limit));
        });
}
