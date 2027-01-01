using Wilco.Connecteur.Proxmox;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Entities.Interfaces;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Wilco.Api.Auth;
using Wilco.Api.Configuration;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using Wilco.Connecteur.Ssh;
using Renci.SshNet.Common;
using Wilco.Connecteur.Coffre;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>
///     Where to run a command on a node or a PBS: address, expected host fingerprint (null: first time), never the private key (read from the
///     vault by the connector),
///     command under the veto or not (the fake Proxmox reads it as GET if it modifies nothing or is exempt), optional standard input.
/// </summary>
internal sealed record NodeShellTarget(
    DatacenterRecord Datacenter,
    AppUser User,
    string Node,
    string Address,
    string? ExpectedHostKey,
    bool Modifies = true,
    string? Input = null)
{
    /// <summary>What the connector receives for the SSH connection: neither the datacenter nor the person.</summary>
    public SshNodeTarget Ssh => new(Address, ExpectedHostKey, Input);

    /// <summary>Never the standard input (root password of "join"), even in a log.</summary>
    public override string ToString() =>
        $"{nameof(NodeShellTarget)} {{ Node = {Node}, Address = {Address}, User = {User.Email}, Modifies = {Modifies}, Input = {(Input is null ? "(aucune)" : "***")} }}";
}

/// <summary>Transport of a command of the maintenance SSH key: real SSH, or fake Proxmox in demo.</summary>
internal interface INodeShell
{
    /// <summary>Runs the command (the restricted script of the node chooses what to do), output delivered line by line.</summary>
    Task<NodeShellResult> ExecuteAsync(NodeShellTarget target, string command, Func<IReadOnlyList<string>, Task> onLines, CancellationToken ct);
}

/// <summary>
///     Real SSH through the connector: each command becomes a signed order (command, node, argument), judged by the catalog and the veto of the
///     connector, which alone opens the connection; it receives the address, the key and the expected fingerprint.
/// </summary>
internal sealed class ConnecteurNodeShell(IProxmoxClientFactory clients) : INodeShell
{
    public async Task<NodeShellResult> ExecuteAsync(NodeShellTarget target, string command, Func<IReadOnlyList<string>, Task> onLines, CancellationToken ct)
    {
        try
        {
            return await clients.NodeCommandAsync(target.Datacenter, target.User, target.Node, command, target.Ssh, onLines, ct);
        }
        catch (ApiException ex) when (ex.Code == ApiErrorCodes.ProxmoxUnreachable)
        {
            // Tunnel cut: same as a node that does not answer, the caller decides whether to try again.
            throw new NodeShellUnreachableException(ex.Message, ex);
        }
        catch (OtherHostKeyException ex)
        {
            throw new NodeShellHostKeyException(ex.Seen);
        }
        catch (UnknownOutcomeException ex)
        {
            // Answer lost on the way back: the command may be running on the node. Said and audited like a connection cut in the middle.
            throw new NodeShellInterruptedException(ex.Message, ex);
        }
    }
}

/// <summary>
///     Demo: the command is played by the fake Proxmox or the fake PBS (nodes/{nœud}/fake-ssh: as GET for a reading, as POST under the
///     arming veto like any write for a command that modifies), which applies its effect (HA maintenance, packages up to date,
///     governor, banner, new script) and returns realistic output. No SSH connection.
/// </summary>
internal sealed class SimulatedNodeShell(IProxmoxClientFactory clients) : INodeShell
{
    public async Task<NodeShellResult> ExecuteAsync(NodeShellTarget target, string command, Func<IReadOnlyList<string>, Task> onLines, CancellationToken ct)
    {
        FakeSshAnswer answer;
        var path = $"nodes/{target.Node}/fake-ssh";
        try
        {
            var (signed, body) = Request(command, target.Input);
            answer = target.Modifies
                ? await clients.CreateWriter(target.Datacenter, target.User).PostDataAsync<FakeSshAnswer>(path, signed, body, ct)
                : await clients.CreateReader(target.Datacenter).GetAsync<FakeSshAnswer>(path, new Dictionary<string, string?> { ["command"] = command }, ct);
        }
        catch (ProxmoxApiException ex)
        {
            throw new NodeShellUnreachableException(ex.Message, ex);
        }

        if (answer.Output.Count > 0)
            await onLines(answer.Output);
        if (answer.Errors.Count > 0)
            await onLines(answer.Errors);
        return new NodeShellResult(answer.Exit, answer.HostKey, NodeSshRules.Stderr(answer.Errors));
    }

    /// <summary>
    ///     Signed fields in order, and body actually sent when the command reads an input: as on a real node, the standard input
    ///     never travels in the order. Carried in the order, the full script escaped in JSON exceeded the maximum size of an
    ///     order ("securite.zone.charge-max", 256 KB): "Order refused by the connector (Malforme)" at each simulated "self-update".
    ///     Only the new script and the configuration files go to the fake Proxmox: never a password ("join") or a TOTP ("tfa-root").
    /// </summary>
    internal static (Dictionary<string, string?> Signed, Func<HttpContent>? Body) Request(string command, string? input)
    {
        var signed = new Dictionary<string, string?> { ["command"] = command };
        if (input is null || !InputIsPublic(command))
            return (signed, null);
        return (signed, () => new FormUrlEncodedContent([new("command", command), new("input", input)]));
    }

    private static bool InputIsPublic(string command) =>
        Enum.GetValues<NodeSshCommand>().Any(c => NodeSshRules.InputIsPublic(c) && command.Split(' ', 2)[0] == NodeSshRules.Wire(c));

    private sealed record FakeSshAnswer
    {
        public int Exit { get; init; }
        public string HostKey { get; init; } = "";
        public List<string> Output { get; init; } = [];

        /// <summary>Simulated error output (stderr): the message from qm.</summary>
        public List<string> Errors { get; init; } = [];
    }
}

/// <summary>
///     Outcome of a command of the SSH key: successful, or the reason (node unreachable, host key changed, script too old, error code),
///     with the end of the output; the whole output for a short command (all except the update). <paramref name="CommandFailed" />: the
///     command was indeed run on the node and returned an error code (not a connection or script problem).
/// </summary>
internal sealed record NodeSshRun(bool Success, string? Error, string? Tail, string Output = "", bool CommandFailed = false, LocalText? ErrorText = null)
{
    /// <summary>Exit code of the command (null: not run, connection lost).</summary>
    public int? ExitCode { get; init; }

    /// <summary>Cause of a connection or script failure, for the short line of "Check".</summary>
    public NodeSshVerifyReason Reason { get; init; }

    /// <summary>Reading cut: its output went past the limit of the Settings.</summary>
    public bool OutputTooLarge { get; init; }

    /// <summary>End of the error output of the command (bounded), empty without error.</summary>
    public string Stderr { get; init; } = "";

    /// <summary>The outputs never appear (logs, exceptions): some commands return secrets, such as the recovery codes of root.</summary>
    public override string ToString() =>
        $"NodeSshRun {{ Success = {Success}, ExitCode = {ExitCode}, Reason = {Reason}, CommandFailed = {CommandFailed}, Output = ***, Tail = ***, Stderr = *** }}";

    /// <summary>Error followed by the end of the output when there is one (text of a refusal or of a log).</summary>
    public string ErrorAndTail() => Tail is { Length: > 0 } tail ? $"{Error} {tail}".Trim() : Error ?? "";
}

/// <summary>VM targeted by a command run in a VM of the node ("pkg-update"): the audit names it, not the node.</summary>
/// <summary>
///     VM of a command traced on it; <paramref name="Upid" />: local bar that follows the command, whose end gives the outcome of the entry.
/// </summary>
internal sealed record NodeSshAuditGuest(int VmId, string Name, GuestType Type, string? Upid = null);

/// <summary>Maintenance key as seen by the shell of a node: present, host fingerprint kept and confirmed, script version, address.</summary>
internal sealed record NodeShellSshState(bool HasKey, string? HostKey, bool Confirmed, int? ScriptVersion, string Address);

public interface INodeSshService
{
    Task<NodeSshStatusDto> GetStatusAsync(CancellationToken ct);

    /// <summary>Creates the key (refused if it exists); audited.</summary>
    Task<NodeSshStatusDto> CreateKeyAsync(AppUser user, CancellationToken ct);

    /// <summary>Deletes the key and the kept fingerprints; audited. It stays in the authorized_keys of the nodes, to be removed by hand.</summary>
    Task DeleteKeyAsync(AppUser user, CancellationToken ct);

    /// <summary>Forgets the kept fingerprint of a node or a PBS (reinstalled); audited.</summary>
    Task ForgetHostAsync(string endpointId, string node, AppUser user, CancellationToken ct);

    /// <summary>
    ///     A person compared the fingerprint kept for a node or a PBS: the commands that modify it may go. Only for the one that is kept
    ///     (another: refused with the one to compare); audited.
    /// </summary>
    Task ConfirmHostAsync(string endpointId, string node, string fingerprint, AppUser user, CancellationToken ct);

    /// <summary>
    ///     Tries the key on a node or a PBS ("check": nothing is modified); keeps its fingerprint the first time, and the script version.
    /// </summary>
    Task<NodeSshTestDto> TestAsync(string endpointId, string node, AppUser user, CancellationToken ct);

    /// <summary>Replaces the script of a joined node or PBS with that of the application ("self-update"): arming, audit.</summary>
    Task<NodeSshTestDto> UpdateScriptAsync(string endpointId, string node, AppUser user, CancellationToken ct);

    /// <summary>The key exists: the maintenance steps try it before asking for a manual action.</summary>
    Task<bool> IsReadyAsync(CancellationToken ct);
}

/// <summary>
///     Maintenance SSH key of the nodes and PBS: one ECDSA key for the whole application, private part encrypted in the database and never
///     returned, installed by the administrator on each node with a script that only accepts a few commands on the node itself
///     (<see cref="NodeSshRules" />). Each command that modifies the node passes the arming veto of the datacenter (or of the PBS), is audited
///     (success and failure) and its output goes to the caller; the node host key is kept at the first connection, then required. The script
///     version is read again before a command that modifies the node or requires a recent script: an older script that is still able to
///     update itself is first replaced ("self-update", audited); too old, the installation command has to be pasted again once.
/// </summary>
internal sealed class NodeSshService(
    IDbContextFactory<WilcoDbContext> contexts,
    IEncryptionService encryption,
    ICoffreSecrets coffre,
    IDatacenterRepository datacenters,
    IPbsServerRepository pbsServers,
    IInventoryService inventory,
    IProxmoxClientFactory clients,
    INodeShell shell,
    IAuditService audit,
    IOptions<WilcoOptions> options,
    TimeProvider time,
    ILogger<NodeSshService> logger,
    ISettingsService? settings = null) : INodeSshService
{
    /// <summary>Lines of the end of the output kept with an error.</summary>
    private const int TailLines = 40;

    /// <summary>Limit of a reading when the settings are not there (value by default of the setting).</summary>
    private const int DefaultOutputMegabytes = 4;

    private static LocalText L(Func<string> format, params object?[] args) => LocalText.Format(format, args);

    public async Task<NodeSshStatusDto> GetStatusAsync(CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var key = await db.NodeSshKeys.AsNoTracking().FirstOrDefaultAsync(ct);
        var hosts = await db.NodeSshHosts.AsNoTracking().OrderBy(h => h.DatacenterId).ThenBy(h => h.Node).ToListAsync(ct);
        var waiting = await db.AllWaitingAsync(HostKeys.Nodes, ct);
        var endpoints = (await datacenters.GetAllAsync(ct)).Concat(await pbsServers.GetAllAsync(ct)).ToDictionary(d => d.Id, StringComparer.Ordinal);
        var remote = endpoints.Values.Where(clients.IsRemote).Select(e => e.Id).ToList();
        return new NodeSshStatusDto
        {
            RemoteKeyEndpoints = remote.Count > 0 ? remote : null,
            HasKey = key is not null,
            PublicKey = key?.PublicKey,
            Fingerprint = key?.Fingerprint,
            CreatedAt = key?.CreatedAt,
            CreatedBy = key?.CreatedBy,
            InstallCommand = key is null ? null : NodeSshRules.InstallCommand(key.PublicKey, SigningPublicKey()),
            Simulated = options.Value.SimulatedNodeShell,
            ScriptVersion = NodeSshRules.ScriptVersion,
            Doc = NodeSshCatalog.Build(),
            Hosts = hosts.Select(h => new NodeSshHostDto
            {
                DatacenterId = h.DatacenterId, DatacenterName = endpoints.TryGetValue(h.DatacenterId, out var e) ? e.Name : h.DatacenterId,
                Kind = endpoints.TryGetValue(h.DatacenterId, out var k) ? k.Kind : EndpointKind.Pve, Node = h.Node, Address = h.Address,
                Fingerprint = h.Fingerprint, PinnedAt = h.PinnedAt, ScriptVersion = h.ScriptVersion, ScriptState = NodeSshRules.ScriptState(h.ScriptVersion),
                Unconfirmed = waiting.GetValueOrDefault(HostKeys.Node(h.DatacenterId, h.Node)) == h.Fingerprint
            }).ToList()
        };
    }

    private static readonly Lock _SigningLock = new();

    /// <summary>Script signing key (vault), created at first use; never in a log or outside the API.</summary>
    private ECDsa SigningKey()
    {
        lock (_SigningLock)
        {
            var key = ECDsa.Create();
            if (coffre.Lire(CleSecret.DeLaSignature()) is { Length: > 0 } pem)
            {
                key.ImportFromPem(pem);
                return key;
            }

            key.GenerateKey(ECCurve.NamedCurves.nistP256);
            coffre.Ecrire(CleSecret.DeLaSignature(), key.ExportECPrivateKeyPem());
            return key;
        }
    }

    private string SigningPublicKey()
    {
        using var key = SigningKey();
        return NodeScriptSigning.PublicKey(key);
    }

    /// <summary>Script sent to "self-update": it carries the public signing key, and its signature.</summary>
    internal string SignedScript()
    {
        using var key = SigningKey();
        return NodeScriptSigning.Sign(NodeSshRules.NodeScript(NodeScriptSigning.PublicKey(key)), key);
    }

    /// <summary>Key creation one call at a time: two clicks never leave in the vault a private key that is not the saved one.</summary>
    private static readonly SemaphoreSlim _Create = new(1, 1);

    /// <summary>
    ///     Only one script update at a time per node: two commands started together on an outdated script wrote
    ///     the same temporary file on the node ("mv: cannot stat …new.body").
    /// </summary>
    private readonly ConcurrentDictionary<(string Endpoint, string Node), SemaphoreSlim> _ScriptUpdates = new();

    /// <summary>Package commands in progress per node (<see cref="PackagesRunning" />).</summary>
    private readonly ConcurrentDictionary<(string Endpoint, string Node), int> _Packages = new();

    public async Task<NodeSshStatusDto> CreateKeyAsync(AppUser user, CancellationToken ct)
    {
        await _Create.WaitAsync(ct);
        try
        {
            await CreateKeyLockedAsync(user, ct);
        }
        finally
        {
            _Create.Release();
        }

        return await GetStatusAsync(ct);
    }

    private async Task CreateKeyLockedAsync(AppUser user, CancellationToken ct)
    {
        await using (var db = await contexts.CreateDbContextAsync(ct))
        {
            if (await db.NodeSshKeys.AnyAsync(ct))
                throw ApiException.InvalidState(Messages.NodeSsh_KeyExists);
            using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var blob = NodeSshRules.PublicKeyBlob(ecdsa.ExportParameters(false));
            var fingerprint = NodeSshRules.Fingerprint(blob);
            // Private key to the connector vault before the commit: a vault that does not write saves nothing. Empty column,
            // except in a rollback to a version without a vault (Wilco:VaultBackToDatabase), where it is written too, encrypted.
            var pem = ecdsa.ExportECPrivateKeyPem();
            db.NodeSshKeys.Add(new NodeSshKeyRow
            {
                PrivateKey = options.Value.VaultBackToDatabase ? encryption.Encrypt(pem)! : "", PublicKey = NodeSshRules.PublicKeyLine(blob), Fingerprint = fingerprint,
                CreatedAt = time.GetUtcNow(), CreatedBy = user.Email
            });
            await db.SaveWithVaultAsync(() => coffre.Ecrire(CleSecret.DeLaCleSsh(), pem), ct);
            await audit.LogAsync(user, AuditActions.NodeSshKey, AuditEntityTypes.Setting, "node-ssh-key",
                new AuditContext { EntityName = Messages.NodeSsh_EntityName, Detail = AuditDetail.Of(nameof(Messages.NodeSsh_Audit_Created), fingerprint) });
        }
    }

    public async Task DeleteKeyAsync(AppUser user, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var key = await db.NodeSshKeys.FirstOrDefaultAsync(ct) ?? throw ApiException.NotFound(Messages.NodeSsh_NoKey);
        db.NodeSshKeys.Remove(key);
        db.NodeSshHosts.RemoveRange(db.NodeSshHosts);
        db.AppSettings.RemoveRange(db.AppSettings.Where(s => s.Key.StartsWith(HostKeys.Nodes)));
        await db.SaveChangesAsync(ct);
        coffre.Effacer(CleSecret.DeLaCleSsh());
        await audit.LogAsync(user, AuditActions.NodeSshKey, AuditEntityTypes.Setting, "node-ssh-key",
            new AuditContext { EntityName = Messages.NodeSsh_EntityName, Detail = AuditDetail.Of(nameof(Messages.NodeSsh_Audit_Deleted), key.Fingerprint) });
    }

    public async Task ForgetHostAsync(string endpointId, string node, AppUser user, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var host = await db.NodeSshHosts.FirstOrDefaultAsync(h => h.DatacenterId == endpointId && h.Node == node, ct)
                   ?? throw ApiException.NotFound(F(Messages.NodeSsh_HostUnknown, node));
        db.NodeSshHosts.Remove(host);
        await db.SaveChangesAsync(ct);
        await db.ForgetAsync(HostKeys.Node(endpointId, node), ct);
        var endpoint = await FindEndpointAsync(endpointId, ct);
        await audit.LogAsync(user, AuditActions.NodeSshKey, EntityType(endpoint), node,
            new AuditContext { EntityName = EntityName(endpoint, node), Datacenter = endpoint, Detail = AuditDetail.Of(nameof(Messages.NodeSsh_Audit_Forgotten), host.Fingerprint, host.Address) });
    }

    public async Task ConfirmHostAsync(string endpointId, string node, string fingerprint, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(user);
        var endpoint = await GetEndpointAsync(endpointId, ct);
        node = NodeOf(endpoint, node);
        var name = EntityName(endpoint, node);
        await using var db = await contexts.CreateDbContextAsync(ct);
        var host = await db.NodeSshHosts.AsNoTracking().FirstOrDefaultAsync(h => h.DatacenterId == endpoint.Id && h.Node == node, ct)
                   ?? throw ApiException.NotFound(F(Messages.NodeSsh_HostUnknown, name));
        var row = HostKeys.Node(endpoint.Id, node);
        var kept = host.Fingerprint == fingerprint.Trim();
        if (kept && !await db.IsWaitingAsync(row, host.Fingerprint, ct))
            return;
        if (!kept || !user.IsPerson)
            throw ApiException.InvalidState(F(Messages.NodeSsh_HostKeyToConfirm, name, host.Fingerprint));
        if (await db.ConfirmAsync(row, host.Fingerprint, ct))
            await audit.LogAsync(user, AuditActions.NodeSshKey, EntityType(endpoint), node,
                new AuditContext { EntityName = name, Datacenter = endpoint, Detail = AuditDetail.Of(nameof(Messages.NodeSsh_Audit_Confirmed), host.Fingerprint, host.Address) });
    }

    /// <summary>Fingerprint kept for a node or a PBS, null before the first contact.</summary>
    internal async Task<string?> HostKeyAsync(string endpointId, string node, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return await db.NodeSshHosts.Where(h => h.DatacenterId == endpointId && h.Node == node).Select(h => h.Fingerprint).FirstOrDefaultAsync(ct);
    }

    public async Task<bool> IsReadyAsync(CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return await db.NodeSshKeys.AnyAsync(ct)
               || (await datacenters.GetAllAsync(ct)).Any(clients.IsRemote) || (await pbsServers.GetAllAsync(ct)).Any(clients.IsRemote);
    }

    /// <summary>
    ///     wilco's private key, decrypted, for reading the tunnels of a firewall over SSH (read-only account); null: no key.
    ///     Never leaves the API.
    /// </summary>
    internal async Task<string?> PrivateKeyAsync(CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        if (!await db.NodeSshKeys.AnyAsync(ct))
            return null;
        // Column still filled (before the transfer, rollback) first, otherwise the vault.
        var key = await db.NodeSshKeys.AsNoTracking().FirstAsync(ct);
        return key.PrivateKey.Length > 0 && encryption.Decrypt(key.PrivateKey) is { Length: > 0 } pem ? pem : coffre.Lire(CleSecret.DeLaCleSsh()) is { Length: > 0 } gardee ? gardee : null;
    }

    /// <summary>wilco's public key (OpenSSH line), to put on a read-only account (HAProxy); null: no key.</summary>
    internal async Task<string?> PublicKeyAsync(CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return (await db.NodeSshKeys.AsNoTracking().FirstOrDefaultAsync(ct))?.PublicKey;
    }

    public async Task<NodeSshTestDto> TestAsync(string endpointId, string node, AppUser user, CancellationToken ct)
    {
        var endpoint = await GetEndpointAsync(endpointId, ct);
        node = NodeOf(endpoint, node);
        // A node of the datacenter only: another name would be taken for an address (root and the wilco key to any host,
        // fingerprint kept as that of a "node").
        if (endpoint.Kind == EndpointKind.Pve && !(await inventory.GetNodesAsync(endpoint, ct)).Any(n => string.Equals(n.Name, node, StringComparison.Ordinal)))
            throw ApiException.NotFound(F(Messages.Maintenance_NodeNotFound, node, endpoint.Name));
        var run = await RunAsync(endpoint, node, NodeSshCommand.Check, user, _ => Task.CompletedTask, ct);
        if (!run.Success)
            return new NodeSshTestDto { Success = false, Message = run.Error ?? "", Reason = run.Reason };
        var version = NodeSshRules.ParseCheck(run.Output)?.Version;
        var message = F(Messages.NodeSsh_TestOk, EntityName(endpoint, node));
        return new NodeSshTestDto
        {
            Success = true, ScriptVersion = version,
            Message = NodeSshRules.ScriptState(version) switch
            {
                NodeSshScriptState.Reinstall => message + " " + F(Messages.NodeSsh_TestReinstall, NodeScriptVersion.Text(version), NodeSshRules.ScriptVersionText),
                NodeSshScriptState.SelfUpdate => message + " " + F(Messages.NodeSsh_TestSelfUpdate, NodeScriptVersion.Text(version), NodeSshRules.ScriptVersionText),
                _ => message
            }
        };
    }

    public async Task<NodeSshTestDto> UpdateScriptAsync(string endpointId, string node, AppUser user, CancellationToken ct)
    {
        var endpoint = await GetEndpointAsync(endpointId, ct);
        node = NodeOf(endpoint, node);
        await EnsureJoinedAsync(endpoint, node, ct);
        // A script more recent than that of the application (another wilco, return to a previous version) is never brought
        // back: version read again if it is not known, refusal audited.
        var version = (await JoinedAsync(endpoint.Id, ct)).GetValueOrDefault(node);
        if (version is null && (await RunAsync(endpoint, node, NodeSshCommand.Check, user, _ => Task.CompletedTask, ct)) is { Success: true } check)
            version = NodeSshRules.ParseCheck(check.Output)?.Version;
        if (NodeSshRules.ScriptState(version) == NodeSshScriptState.Newer)
        {
            var refusal = F(Messages.NodeSsh_ScriptNewer, EntityName(endpoint, node), NodeScriptVersion.Text(version), NodeSshRules.ScriptVersionText);
            await audit.LogAsync(user, AuditActions.NodeSshScript, EntityType(endpoint), node, new AuditContext
            {
                EntityName = EntityName(endpoint, node), Datacenter = endpoint, Success = false, Detail = AuditDetail.Of(nameof(Messages.AuditText_NodeSsh_Refused), refusal)
            });
            throw ApiException.InvalidState(refusal);
        }

        var run = await RunAsync(endpoint, node, NodeSshCommand.SelfUpdate, user, _ => Task.CompletedTask, ct);
        // The new script installs its dependencies at the "check" that follows its replacement; a failure is said in plain words.
        // The installation runs in the background on the node, the update succeeds without waiting for it.
        var (installed, running, failed) = run.Success ? NodeSshRules.ParseDependencies(run.Output) : (null, null, null);
        return new NodeSshTestDto
        {
            Success = run.Success && failed is null,
            Message = !run.Success ? run.Error ?? ""
                : failed is not null ? F(Messages.NodeSsh_DepsFailed, EntityName(endpoint, node), NodeSshRules.ScriptVersionText, failed)
                : F(Messages.NodeSsh_ScriptUpdated, EntityName(endpoint, node), NodeSshRules.ScriptVersionText)
                  + (installed is null ? "" : " " + F(Messages.NodeSsh_DepsInstalled, installed))
                  + (running switch { null => "", "" => " " + Messages.NodeSsh_DepsRunningNoList, _ => " " + F(Messages.NodeSsh_DepsRunning, running) })
        };
    }

    /// <summary>Joined nodes and PBS of an access point (fingerprint kept), with the version of their script.</summary>
    internal async Task<IReadOnlyDictionary<string, int?>> JoinedAsync(string endpointId, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return await db.NodeSshHosts.AsNoTracking().Where(h => h.DatacenterId == endpointId)
            .ToDictionaryAsync(h => h.Node, h => h.ScriptVersion, StringComparer.Ordinal, ct);
    }

    /// <summary>Refusal (invalid state) if the key has never been tried on this node: tunings never make the first contact.</summary>
    internal async Task EnsureJoinedAsync(DatacenterRecord endpoint, string node, CancellationToken ct)
    {
        if (!(await JoinedAsync(endpoint.Id, ct)).ContainsKey(node))
            throw ApiException.InvalidState(F(Messages.NodeSsh_NotJoined, EntityName(endpoint, node)));
    }

    /// <summary>
    ///     Runs a command of the restricted script on the node. Any command that modifies the node first passes the arming veto (refusal:
    ///     <see cref="ApiException" /> "locked", like a Proxmox write) and is audited, successful or not; "check" also verifies that
    ///     the address really answers for this node. Before a command that modifies the node or requires a recent script, the script version is
    ///     read again if it is not known to be up to date; a script that can update itself is first replaced. A connection or host key
    ///     error, a script too old or a non-zero code are returned in <see cref="NodeSshRun.Error" />: the caller then moves to the manual
    ///     action. <paramref name="address" />: address of a node not yet in the cluster (adding a node); <paramref name="input" />:
    ///     standard input of the command ("join" password, never written to the audit or a log); <paramref name="auditDetails" />:
    ///     readable detail of the audit instead of the command line. A command exempt from arming (<see cref="ArmingExemptions" />)
    ///     never replaces the script: a script too old is refused, its update stays armed. Nor does an action signed with a passkey, which signs
    ///     nothing else.
    /// </summary>
    public async Task<NodeSshRun> RunAsync(DatacenterRecord datacenter, string node, NodeSshCommand command, AppUser user,
        Func<IReadOnlyList<string>, Task> onLines, CancellationToken ct, string? argument = null, string? address = null, string? input = null,
        string? auditDetails = null, NodeSshAuditGuest? auditGuest = null, string? auditAction = null)
    {
        NodeSshSession session;
        await using (var db = await contexts.CreateDbContextAsync(ct))
        {
            var key = await db.NodeSshKeys.AsNoTracking().FirstOrDefaultAsync(ct);
            // The key is read from the vault by the connector; here, only its presence (no key: nothing is tried). A connector outside the
            // stack has its own.
            if (!clients.IsRemote(datacenter) && (key is null || coffre.Lire(CleSecret.DeLaCleSsh()) is not { Length: > 0 }))
                return new NodeSshRun(false, Messages.NodeSsh_NoKey, null, ErrorText: new LocalText(() => Messages.NodeSsh_NoKey));
            var pinned = await db.NodeSshHosts.AsNoTracking().FirstOrDefaultAsync(h => h.DatacenterId == datacenter.Id && h.Node == node, ct);
            session = new NodeSshSession(datacenter, user, node)
            {
                HostKey = pinned?.Fingerprint, Version = pinned?.ScriptVersion, AuditDetails = auditDetails, AuditGuest = auditGuest, AuditAction = auditAction
            };
        }

        var modifies = NodeSshRules.Modifies(command);
        var exempt = ArmingExemptions.Match(command) is not null;
        // Free command in a VM under "Production arming by passkey": the veto judges the exact command against the signed scope; the
        // pre-check without a command, which no command scope covers, would wrongly refuse it.
        var signedCommand = command == NodeSshCommand.GuestRun && !string.IsNullOrEmpty(argument) && settings?.GetBoolean(ZoneSettings.ProductionPasskey) == true;
        if (modifies && !signedCommand)
            await clients.EnsureNodeCommandArmedAsync(datacenter, user, command, ct);
        session.Address = address ?? await AddressAsync(datacenter, node, ct);
        var wire = NodeSshRules.Wire(command, argument);
        session.Wire = wire;

        // Unblocking a VM is never the first contact with a node: "Try" first (host key knowingly kept).
        if (NodeSshRules.NeedsTriedKey(command) && session.HostKey is null)
            return await FinishAsync(session, command, wire, new Execution(L(() => Messages.NodeSsh_TryFirst, EntityName(datacenter, node)), "", null), modifies);

        // Nobody has compared the host key of this node yet: it is only read. Never seen, "check" keeps its key, and the person has one to compare.
        if (modifies && await HostKeyRefusalAsync(session, ct) is { } unconfirmed)
            return await FinishAsync(session, command, wire, unconfirmed, modifies);

        // A script refuses a command it does not know (code 2) although the kept version said it knew it (stale kept value, script
        // replaced or old on this node): the version is read again once, then the script update or the "script too old" refusal applies.
        Execution? refused = null;
        int? believed = null;
        // Command in a VM ("guest-run"): timeout on the API side too (maximum duration of the argument and a margin), even if the node does not
        // return.
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (command == NodeSshCommand.GuestRun && GuestCommandRules.SecondsOf(argument) is { } seconds)
            limit.CancelAfter(TimeSpan.FromSeconds(seconds + GuestCommandRules.MarginSeconds));
        for (var attempt = 0; ; attempt++)
        {
            // Script version read again ("check") if it is not known to be up to date, before a command that modifies the node or requires a recent
            // script.
            if (command != NodeSshCommand.Check && (modifies || NodeSshRules.MinVersion(command) > 1) && (session.Version ?? 0) < NodeSshRules.ScriptVersion)
            {
                var check = await ExecuteAsync(session, NodeSshCommand.Check, null, null, _ => Task.CompletedTask, ct);
                if (check.Error is not null)
                    return await FinishAsync(session, command, wire, check, modifies);
            }

            // Read again, the version is the one that was believed: the script's refusal was a real refusal (argument, right), nothing to replay. Without
            // an argument, an "up to date" script that refuses a command of its version does not know it (same version, other content): it is
            // kept as to be updated (Health, button) and the window says so.
            if (attempt > 0 && session.Version == believed)
            {
                if (string.IsNullOrEmpty(argument) && NodeSshRules.ScriptState(session.Version) == NodeSshScriptState.Current)
                {
                    await RememberVersionAsync(session, NodeScriptVersion.Stale, true, ct);
                    return await FinishAsync(session, command, wire, StaleScript(datacenter, node), modifies);
                }

                return await FinishAsync(session, command, wire, refused!, modifies);
            }

            if (modifies && !exempt && !ArmedByPasskey(datacenter) && command != NodeSshCommand.SelfUpdate && NodeSshRules.ScriptState(session.Version) == NodeSshScriptState.SelfUpdate)
                await SelfUpdateOnceAsync(session, onLines, ct);

            if (session.Version is { } version && version < NodeSshRules.MinVersion(command))
            {
                // A script that can update itself will be updated through the key (button, or before a command that modifies); older, to be pasted again.
                return await FinishAsync(session, command, wire, OldScript(datacenter, node, version, command), modifies);
            }

            Execution result;
            // Update requested (button, Health): never at the same time as another on this node.
            var gate = command == NodeSshCommand.SelfUpdate ? ScriptGate(session) : null;
            if (gate is not null)
                await gate.WaitAsync(limit.Token);
            using var packages = HoldPackages(session, command);
            try
            {
                result = await ExecuteAsync(session, command, argument, command == NodeSshCommand.SelfUpdate ? SignedScript() : input, onLines, limit.Token);
            }
            catch (OperationCanceledException) when (modifies)
            {
                // Cancelled or timed out (update): the command may have gone, it is audited as failed before the cancellation goes up.
                await FinishAsync(session, command, wire, new Execution(L(() => Messages.NodeSsh_Canceled, EntityName(datacenter, node), Shown(command, wire)), "", null, true), modifies);
                if (TimedOut(ct, limit.Token))
                    throw new TimeoutException(Messages.Error_Timeout);
                throw;
            }
            catch (OperationCanceledException) when (TimedOut(ct, limit.Token))
            {
                throw new TimeoutException(Messages.Error_Timeout);
            }
            finally
            {
                gate?.Release();
            }

            if (attempt == 0 && result.Error is not null && result.ExitCode == 2 && command is not (NodeSshCommand.Check or NodeSshCommand.SelfUpdate)
                && NodeSshRules.MinVersion(command) > 1)
            {
                refused = result;
                believed = session.Version;
                session.Version = null;
                continue;
            }

            return await FinishAsync(session, command, wire, result, modifies);
        }
    }

    /// <summary>
    ///     Why nothing may be written on this node yet; null: its host key was compared. A connector outside the stack keeps its own: "check"
    ///     first gives the one it sees, compared with the one kept here.
    /// </summary>
    private async Task<Execution?> HostKeyRefusalAsync(NodeSshSession session, CancellationToken ct)
    {
        if ((session.HostKey is null || clients.IsRemote(session.Endpoint))
            && await ExecuteAsync(session, NodeSshCommand.Check, null, null, _ => Task.CompletedTask, ct) is { Error: not null } check)
            return check;
        var name = EntityName(session.Endpoint, session.Node);
        if (session.HostKey is not { } kept)
            return new Execution(L(() => Messages.NodeSsh_TryFirst, name), "", null);
        await using var db = await contexts.CreateDbContextAsync(ct);
        return await db.IsWaitingAsync(HostKeys.Node(session.Endpoint.Id, session.Node), kept, ct)
            ? new Execution(L(() => Messages.NodeSsh_HostKeyToConfirm, name, kept), "", null)
            : null;
    }

    /// <summary>The command timeout fired (and not the person cancelling): returned as "timed out" (504), not as a cancellation.</summary>
    internal static bool TimedOut(CancellationToken caller, CancellationToken limit) => !caller.IsCancellationRequested && limit.IsCancellationRequested;

    /// <summary>A command that installs or removes packages was started on this node by this process and has not ended (whoever waits for it, or not).</summary>
    public bool PackagesRunning(string datacenterId, string node) => _Packages.TryGetValue((datacenterId, node), out var count) && count > 0;

    /// <summary>The node says that packages are being installed on it, by anyone; false if it was never joined or cannot say it.</summary>
    public async Task<bool> PackagesBusyAsync(DatacenterRecord datacenter, string node, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(datacenter);
        if (!(await JoinedAsync(datacenter.Id, ct)).ContainsKey(node))
            return false;
        try
        {
            var run = await RunAsync(datacenter, node, NodeSshCommand.PackagesBusy, AppUser.System, static _ => Task.CompletedTask, ct);
            if (!run.Success)
                logger.LogInformation("Paquets en cours sur {Node} : non lus ({Reason})", node, run.Error);
            return run.Success && NodeSshRules.IsPackagesBusy(run.Output);
        }
        catch (ApiException e)
        {
            // An older remote connector does not know the command.
            logger.LogInformation("Paquets en cours sur {Node} : non lus ({Reason})", node, e.Message);
            return false;
        }
    }

    /// <summary>Counts the command as running on the node until it is disposed; null for a command that does not touch the packages.</summary>
    private Release? HoldPackages(NodeSshSession session, NodeSshCommand command)
    {
        if (!NodeSshRules.InstallsPackages(command))
            return null;
        var key = (session.Endpoint.Id, session.Node);
        _Packages.AddOrUpdate(key, 1, static (_, count) => count + 1);
        return new Release(() => _Packages.AddOrUpdate(key, 0, static (_, count) => count - 1));
    }

    private sealed class Release(Action release) : IDisposable
    {
        public void Dispose() => release();
    }

    private SemaphoreSlim ScriptGate(NodeSshSession session) => _ScriptUpdates.GetOrAdd((session.Endpoint.Id, session.Node), static _ => new SemaphoreSlim(1, 1));

    /// <summary>
    ///     Replaces the script before a command that modifies, once per node: a command started at the same time waits, reads the version again
    ///     on the node and sends nothing if the script has just been updated. The command itself never queues.
    /// </summary>
    private async Task SelfUpdateOnceAsync(NodeSshSession session, Func<IReadOnlyList<string>, Task> onLines, CancellationToken ct)
    {
        var gate = ScriptGate(session);
        var waited = !gate.Wait(0, ct);
        if (waited)
            await gate.WaitAsync(ct);
        try
        {
            // Another command has just held the slot: the version is read again on the node (the database may keep the one read before its update).
            if (waited && (await ExecuteAsync(session, NodeSshCommand.Check, null, null, _ => Task.CompletedTask, ct)).Error is null
                       && NodeSshRules.ScriptState(session.Version) != NodeSshScriptState.SelfUpdate)
                return;
            var update = await ExecuteAsync(session, NodeSshCommand.SelfUpdate, null, SignedScript(), onLines, ct);
            await FinishAsync(session, NodeSshCommand.SelfUpdate, NodeSshRules.Wire(NodeSshCommand.SelfUpdate), update, modifies: true);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>Outcome of a command: log of an error, audit of a command that modifies the node (success and failure).</summary>
    private async Task<NodeSshRun> FinishAsync(NodeSshSession session, NodeSshCommand command, string wire, Execution result, bool modifies)
    {
        // QEMU agent of a Windows VM busy (read again later): as information, not as a warning.
        if (result.Error is not null)
            logger.Log(PackageUpdateRules.AgentBusy(result.Stderr) ? LogLevel.Information : LogLevel.Warning,
                "Clé SSH de maintenance, {Node} sur {Datacenter} ({Command}) : {Error}{Stderr}", session.Node, session.Endpoint.Name, Shown(command, wire), result.Error,
                result.Stderr.Length > 0 ? " ; stderr : " + result.Stderr : "");
        if (modifies)
        {
            // Removal of a node ("delnode", "conf-move"…): traced on the removed node (argument), run from that of the session.
            var entity = NodeSshRules.RemoteNode(command, wire.Split(' ', 2) is [_, var argument] ? argument : null) ?? session.Node;
            // Command played in a VM (update of its packages): traced on the VM, under the number of its action.
            var guest = command == NodeSshCommand.SelfUpdate ? null : session.AuditGuest;
            // Update at startup (WILCO_SCRIPTS_AUTO): its own operation number, under the system user "wilco (démarrage)".
            var auditAction = command == NodeSshCommand.SelfUpdate && session.User.Id == ArmingExemptions.ScriptsAutoPrincipal ? AuditActions.NodeSshScriptAuto
                : command != NodeSshCommand.SelfUpdate && session.AuditAction is { } action ? action : AuditAction(command, wire);
            await audit.LogAsync(session.User, auditAction, guest is null ? EntityType(session.Endpoint) : AuditEntityTypes.FromGuest(guest.Type),
                guest?.VmId.ToString(CultureInfo.InvariantCulture) ?? entity,
                new AuditContext
                {
                    EntityName = guest?.Name ?? EntityName(session.Endpoint, entity), Datacenter = session.Endpoint, Upid = guest?.Upid,
                    // Command duration, measured from the opening of the session (the same as "in 4.7 s" of the detail).
                    Duration = Stopwatch.GetElapsedTime(session.Started),
                    // Command in a VM that the script did not run (guest absent from this node, silent QEMU agent): a failure, never a success.
                    Success = result.Error is null && (command != NodeSshCommand.GuestRun || GuestCommandRules.ReadOutput(result.Output, int.MaxValue).Launched),
                    Detail = (command != NodeSshCommand.SelfUpdate && session.AuditDetails is { } details ? AuditDetail.Verbatim(details) : AuditDetail.Of(nameof(Messages.NodeSsh_Audit_Command), Shown(command, wire), session.Address))
                             + (command == NodeSshCommand.HelperScript && HelperScriptRules.Version(result.Output) is { } version
                                 ? AuditDetail.Of(nameof(Messages.Words_Semicolon)) + AuditDetail.Of(nameof(Messages.HelperScript_Audit_Version), version)
                                 : null)
                             + (command == NodeSshCommand.GuestRun ? GuestRunResult(result, session) : null)
                             + (result.Error is null ? null : AuditDetail.Of(nameof(Messages.Words_Semicolon)) + result.Error.ToString())
                });
        }

        return new NodeSshRun(result.Error is null, result.Error?.ToString(), result.Error is null ? result.Tail : ErrorText.Clean(result.Tail), result.Output, result.CommandFailed, result.Error)
        {
            ExitCode = result.ExitCode, Stderr = result.Stderr, Reason = result.Reason, OutputTooLarge = result.TooLarge
        };
    }

    /// <summary>
    ///     A command on the node: fingerprint kept at the first connection, script version read in the answer to "check" (and to
    ///     "self-update", which answers it), exit code checked.
    /// </summary>
    private async Task<Execution> ExecuteAsync(NodeSshSession session, NodeSshCommand command, string? argument, string? input,
        Func<IReadOnlyList<string>, Task> onLines, CancellationToken ct)
    {
        var tail = new Queue<string>();
        var all = new StringBuilder();
        var modifies = NodeSshRules.Modifies(command);
        var megabytes = settings?.GetInteger(DockerSettings.OutputMegabytes) ?? DefaultOutputMegabytes;
        // The connector bounds one line, never the total: root of one container could fill the memory with short lines. The output of a free
        // command in a VM has its own limit, always kept whole.
        var cap = Math.Max(DockerOutputLimit.Characters(megabytes), command == NodeSshCommand.GuestRun ? 2 * GuestCommandRules.MaxOutputBytes : 0);
        var tooLarge = false;
        async Task KeepAsync(IReadOnlyList<string> lines)
        {
            foreach (var line in lines)
            {
                tail.Enqueue(line);
                if (tail.Count > TailLines)
                    tail.Dequeue();
                if (command == NodeSshCommand.Upgrade || tooLarge)
                    continue;
                if (all.Length + line.Length + 1 > cap)
                {
                    tooLarge = true;
                    // A reading is cut. An action already started on the node is never cut: the rest is only no longer kept.
                    if (!modifies)
                        throw new InvalidDataException($"sortie de plus de {megabytes} Mo");
                    continue;
                }

                all.Append(line).Append('\n');
            }

            await onLines(lines);
        }

        var wire = NodeSshRules.Wire(command, argument);
        LocalText? error = null;
        var failed = false;
        int? exitCode = null;
        var stderr = "";
        var reason = NodeSshVerifyReason.Other;
        var target = new NodeShellTarget(session.Endpoint, session.User, session.Node, session.Address, session.HostKey,
            modifies && ArmingExemptions.Match(command) is null, input);
        try
        {
            var result = await shell.ExecuteAsync(target, wire, KeepAsync, ct);
            (exitCode, stderr) = (result.ExitCode, result.Stderr);
            var checks = (command is NodeSshCommand.Check or NodeSshCommand.SelfUpdate) && result.ExitCode == 0;
            var answered = checks ? NodeSshRules.ParseCheck(all.ToString()) : null;
            // The address answers for another node: the host key of this machine is not kept for this one (it would not be "joined").
            var wrongNode = answered is not null && session.Endpoint.Kind == EndpointKind.Pve
                                                  && !string.Equals(answered.Node, session.Node, StringComparison.OrdinalIgnoreCase);
            if (session.HostKey is null && result.HostKey.Length > 0 && !wrongNode)
            {
                // Kept in the meantime by another try (double click, two tabs): that one is authoritative, compared to the one seen here.
                session.HostKey = await PinAsync(session.Endpoint.Id, session.Node, session.Address, result.HostKey, ct);
            }

            // Seen by a connector that keeps its own key, or by a simultaneous try: the one kept here is authoritative.
            if (session.HostKey is { } kept && result.HostKey.Length > 0 && !string.Equals(kept, result.HostKey, StringComparison.Ordinal))
            {
                error = L(() => Messages.NodeSsh_HostKeyChanged, session.Node, session.Address, result.HostKey, kept);
                return new Execution(error, all.ToString(), tail.Count == 0 ? null : string.Join('\n', tail));
            }

            if (checks)
            {
                if (answered is null)
                {
                    reason = NodeSshVerifyReason.ScriptMissing;
                    error = command == NodeSshCommand.Check ? L(() => Messages.NodeSsh_NotInstalled, EntityName(session.Endpoint, session.Node)) : L(() => Messages.NodeSsh_SelfUpdateFailed, session.Node);
                }
                else if (wrongNode)
                    error = L(() => Messages.NodeSsh_WrongNode, session.Node, session.Address, answered.Node);
                else
                    await RememberVersionAsync(session, answered.Version, answered.Content is not null, ct);
            }
            else if (command == NodeSshCommand.Check)
            {
                reason = NodeSshVerifyReason.ScriptMissing;
                error = L(() => Messages.NodeSsh_NotInstalled, EntityName(session.Endpoint, session.Node));
            }
            else if (result.ExitCode != 0)
            {
                error = L(() => Messages.NodeSsh_Failed, EntityName(session.Endpoint, session.Node), Shown(command, wire), result.ExitCode);
                // Code 2: the script refused the command (too old, argument); otherwise the command ran and failed.
                failed = result.ExitCode != 2;
            }
        }
        catch (NodeShellHostKeyException ex)
        {
            // The same as here: a remote connector keeps the other one.
            error = L(() => Messages.NodeSsh_HostKeyChanged, session.Node, session.Address, ex.Seen, session.HostKey is { } kept && kept != ex.Seen ? kept : "?");
        }
        catch (NodeShellUnreachableException ex)
        {
            // Authentication refusal: the key is not yet in authorized_keys; everything else = machine unreachable.
            reason = ex.Message.Contains("denied", StringComparison.OrdinalIgnoreCase) || ex.Message.Contains("authentication", StringComparison.OrdinalIgnoreCase)
                ? NodeSshVerifyReason.KeyMissing : NodeSshVerifyReason.Unreachable;
            error = reason == NodeSshVerifyReason.KeyMissing
                ? L(() => Messages.NodeSsh_KeyRefused, EntityName(session.Endpoint, session.Node), session.Address)
                : L(() => Messages.NodeSsh_Unreachable, EntityName(session.Endpoint, session.Node), session.Address, ex.Message);
        }
        catch (Exception ex) when (tooLarge && !modifies && ex is NodeShellInterruptedException or InvalidDataException)
        {
            error = L(() => Messages.Docker_OutputTooLarge, EntityName(session.Endpoint, session.Node), megabytes);
            return new Execution(error, "", null, true) { TooLarge = true };
        }
        catch (NodeShellInterruptedException ex)
        {
            error = L(() => Messages.NodeSsh_Interrupted, EntityName(session.Endpoint, session.Node), Shown(command, wire), ex.Message);
            failed = true;
        }

        return new Execution(error, all.ToString(), tail.Count == 0 ? null : string.Join('\n', tail), failed) { ExitCode = exitCode, Stderr = stderr, Reason = reason };
    }

    /// <summary>
    ///     Free command in a VM ("guest-run"): exit code, duration and number of output lines in the audit detail, never its
    ///     text (an output may carry a secret; old entries keep the key GuestCommand_Audit_Result).
    /// </summary>
    private static AuditDetail GuestRunResult(Execution result, NodeSshSession session)
    {
        var output = GuestCommandRules.ReadOutput(result.Output, GuestCommandRules.MaxOutputOf(session.Wire) ?? GuestCommandRules.MaxOutputBytes);
        return AuditDetail.Of(nameof(Messages.GuestCommand_Audit_Lines), output.ExitCode?.ToString(CultureInfo.InvariantCulture) ?? "?",
            Math.Round(Stopwatch.GetElapsedTime(session.Started).TotalSeconds, 1).ToString(CultureInfo.InvariantCulture),
            GuestCommandRules.LineCount(output.Text).ToString(CultureInfo.InvariantCulture), output.Truncated ? Messages.GuestCommand_Truncated : "");
    }

    /// <summary>"defender-set number:on" and "number:off": two actions (re-enable, disable), two numbers.</summary>
    /// <summary>
    ///     Line sent as it is shown (message, log, audit): a "guest-run" without its base64 script, which may carry a
    ///     secret or a single-use link (VM, duration and output size only).
    /// </summary>
    private static string Shown(NodeSshCommand command, string wire) =>
        command == NodeSshCommand.GuestRun && wire.LastIndexOf(':') is var cut and > 0 ? wire[..cut] : wire;

    private static string AuditAction(NodeSshCommand command, string wire) => command == NodeSshCommand.DefenderSet
        ? wire.EndsWith(":on", StringComparison.Ordinal) ? AuditActions.GuestDefenderOn : AuditActions.GuestDefenderOff
        : AuditAction(command);

    private static string AuditAction(NodeSshCommand command) => command switch
    {
        NodeSshCommand.Upgrade or NodeSshCommand.UpgradeOnly => AuditActions.NodeUpgrade,
        NodeSshCommand.SelfUpdate => AuditActions.NodeSshScript,
        NodeSshCommand.Governor => AuditActions.NodeGovernor,
        NodeSshCommand.NagRemove => AuditActions.SubscriptionNag,
        NodeSshCommand.UpdateCerts => AuditActions.NodeCertificate,
        NodeSshCommand.OsdCreate or NodeSshCommand.OsdDestroy or NodeSshCommand.OsdPurge or NodeSshCommand.CephReset or NodeSshCommand.CephUnblock => AuditActions.CephOsd,
        NodeSshCommand.CephDirClean or NodeSshCommand.CephConfWrite => AuditActions.CephSetup,
        NodeSshCommand.CrushSite or NodeSshCommand.CrushRule or NodeSshCommand.CrushRulePrune => AuditActions.CephSites,
        NodeSshCommand.CephUpgrade => AuditActions.CephAlign,
        NodeSshCommand.CephCrashArchive or NodeSshCommand.CephCrashList or NodeSshCommand.CephMute or NodeSshCommand.CephConfigGet => AuditActions.CephCrash,
        NodeSshCommand.CephEventsClear => AuditActions.CephEvents,
        NodeSshCommand.CephPoolQuota or NodeSshCommand.CephPoolQuotas => AuditActions.CephPool,
        NodeSshCommand.CephDeepScrub => AuditActions.CephScrub,
        NodeSshCommand.CephPgRepair => AuditActions.CephRepair,
        NodeSshCommand.Delnode or NodeSshCommand.ConfMove or NodeSshCommand.ConfDrop or NodeSshCommand.NodeForget => AuditActions.NodeRemove,
        NodeSshCommand.Join => AuditActions.NodeAdd,
        NodeSshCommand.CorosyncPing or NodeSshCommand.CorosyncConfRead or NodeSshCommand.CorosyncLinkWrite => AuditActions.CorosyncLink,
        NodeSshCommand.CorosyncLinkEdit => AuditActions.CorosyncLinkEdit,
        NodeSshCommand.CorosyncRestart => AuditActions.CorosyncRestart,
        NodeSshCommand.PbsServiceRestart => AuditActions.PbsServiceRestart,
        NodeSshCommand.DirCreate => AuditActions.StorageDirCreate,
        NodeSshCommand.CephPoolDelete => AuditActions.CephPoolDestroy,
        NodeSshCommand.QDeviceRestart => AuditActions.QDeviceRestart,
        NodeSshCommand.QDeviceInstall or NodeSshCommand.QDeviceSetup or NodeSshCommand.QDeviceUninstall or NodeSshCommand.QnetdInstall
            or NodeSshCommand.QnetdRemove or NodeSshCommand.RootPubkey => AuditActions.QDeviceSetup,
        NodeSshCommand.ZpoolOffline or NodeSshCommand.ZpoolReplace => AuditActions.ZfsDiskReplace,
        NodeSshCommand.ZpoolClear => AuditActions.ZfsClear,
        NodeSshCommand.ZpoolScrub => AuditActions.ZfsScrub,
        NodeSshCommand.LvThinMeta => AuditActions.LvmThinMeta,
        NodeSshCommand.SmartTest => AuditActions.NodeSmartTest,
        NodeSshCommand.ZfsArcMax => AuditActions.NodeZfsArc,
        NodeSshCommand.ReplicateSnapDel => AuditActions.SnapshotDelete,
        NodeSshCommand.SysClean or NodeSshCommand.KernelPurge or NodeSshCommand.CephMonCompact => AuditActions.NodeDiskClean,
        NodeSshCommand.CtFeatures => AuditActions.ContainerOptions,
        NodeSshCommand.CephMdsFail => AuditActions.CephDaemonsRestart,
        NodeSshCommand.CrushRuleCreate => AuditActions.CephCrushRuleCreate,
        NodeSshCommand.CrushRuleRm => AuditActions.CephCrushRuleDelete,
        NodeSshCommand.CrushRuleRename => AuditActions.CephCrushRuleEdit,
        NodeSshCommand.CephSpace or NodeSshCommand.CephTrashPurge or NodeSshCommand.CephBalancerUpmap => AuditActions.CephCleanup,
        NodeSshCommand.Unlock => AuditActions.GuestUnlock,
        NodeSshCommand.PkgUpdate => AuditActions.GuestPackages,
        NodeSshCommand.DistUpgrade => AuditActions.GuestDistUpgrade,
        NodeSshCommand.PveUpgrade or NodeSshCommand.RepoBack => AuditActions.NodeMajorUpgrade,
        NodeSshCommand.HelperScript => AuditActions.HelperScript,
        NodeSshCommand.HostBackup => AuditActions.NodeHostBackup,
        NodeSshCommand.HostRestore => AuditActions.NodeHostRestore,
        NodeSshCommand.Ntp or NodeSshCommand.Repos or NodeSshCommand.Dns or NodeSshCommand.NicNames or NodeSshCommand.Accounts or NodeSshCommand.AccountsRemove
            or NodeSshCommand.Exporter or NodeSshCommand.ExporterRemove or NodeSshCommand.SnippetAgent => AuditActions.NodeSetup,
        NodeSshCommand.NetApply or NodeSshCommand.NetGuard or NodeSshCommand.NetKeep or NodeSshCommand.NetRevert or NodeSshCommand.NicPin or NodeSshCommand.NicPinUndo => AuditActions.NodeNetwork,
        NodeSshCommand.IperfServer or NodeSshCommand.Iperf => AuditActions.NodeIperf,
        NodeSshCommand.TfaRoot or NodeSshCommand.TfaRootRemove or NodeSshCommand.TfaRecovery => AuditActions.RootTwoFactor,
        NodeSshCommand.RunReadonly => AuditActions.AiCommand,
        NodeSshCommand.GuestRun => AuditActions.GuestCommand,
        NodeSshCommand.SnippetUser or NodeSshCommand.SnippetUserRemove => AuditActions.CloudInit,
        _ => AuditActions.NodeHaMaintenance
    };

    private static string EntityType(DatacenterRecord? endpoint) => endpoint?.Kind == EndpointKind.Pbs ? AuditEntityTypes.PbsServer : AuditEntityTypes.Node;

    /// <summary>Name of a node in the messages: the node, or the PBS name.</summary>
    internal static string EntityName(DatacenterRecord? endpoint, string node) => endpoint?.Kind == EndpointKind.Pbs ? endpoint.Name : node;

    /// <summary>A PBS has only one "node", that of its API.</summary>
    private static string NodeOf(DatacenterRecord endpoint, string node) => endpoint.Kind == EndpointKind.Pbs ? NodeSshRules.PbsNode : node;

    /// <summary>Datacenter or PBS server with this identifier (not found: 404).</summary>
    internal async Task<DatacenterRecord> GetEndpointAsync(string endpointId, CancellationToken ct) =>
        await FindEndpointAsync(endpointId, ct) ?? throw ApiException.NotFound(F(Messages.Error_Datacenter_NotFound, endpointId));

    private async Task<DatacenterRecord?> FindEndpointAsync(string endpointId, CancellationToken ct) =>
        await datacenters.GetAsync(endpointId, ct) ?? await pbsServers.GetAsync(endpointId, ct);

    /// <summary>Node address in the cluster (cluster/status), otherwise its name (resolved by the container DNS); the URL host of a PBS.</summary>
    /// <summary>
    ///     What the shell of a node reads to choose its route: the key exists (database and vault), the fingerprint and the script
    ///     version kept for this node, its address (empty without a key or without a fingerprint).
    /// </summary>
    internal async Task<NodeShellSshState> ShellStateAsync(DatacenterRecord datacenter, string node, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var hasKey = clients.IsRemote(datacenter) || await db.NodeSshKeys.AnyAsync(ct) && coffre.Lire(CleSecret.DeLaCleSsh()) is { Length: > 0 };
        var pinned = await db.NodeSshHosts.AsNoTracking().FirstOrDefaultAsync(h => h.DatacenterId == datacenter.Id && h.Node == node, ct);
        var confirmed = pinned is not null && !await db.IsWaitingAsync(HostKeys.Node(datacenter.Id, node), pinned.Fingerprint, ct);
        return new NodeShellSshState(hasKey, pinned?.Fingerprint, confirmed, pinned?.ScriptVersion,
            hasKey && pinned is not null ? await AddressAsync(datacenter, node, ct) : "");
    }

    private async Task<string> AddressAsync(DatacenterRecord datacenter, string node, CancellationToken ct)
    {
        if (datacenter.Kind == EndpointKind.Pbs)
            return Uri.TryCreate(datacenter.ApiUrl, UriKind.Absolute, out var url) ? url.Host : datacenter.ApiUrl;
        var nodes = await inventory.GetNodesAsync(datacenter, ct);
        return nodes.FirstOrDefault(n => string.Equals(n.Name, node, StringComparison.Ordinal))?.Ip is { Length: > 0 } ip ? ip : node;
    }

    /// <summary>
    ///     Keeps the fingerprint seen if the node does not have one yet, to be compared by a person; returns the one that is kept (its own, or that of a simultaneous try).
    /// </summary>
    private async Task<string> PinAsync(string datacenterId, string node, string address, string fingerprint, CancellationToken ct)
    {
        async Task<string?> PinnedAsync()
        {
            await using var db = await contexts.CreateDbContextAsync(ct);
            return (await db.NodeSshHosts.AsNoTracking().FirstOrDefaultAsync(h => h.DatacenterId == datacenterId && h.Node == node, ct))?.Fingerprint;
        }

        if (await PinnedAsync() is { } known)
            return known;
        try
        {
            await using var db = await contexts.CreateDbContextAsync(ct);
            db.NodeSshHosts.Add(new NodeSshHostRow { DatacenterId = datacenterId, Node = node, Address = address, Fingerprint = fingerprint, PinnedAt = time.GetUtcNow() });
            await db.UpsertAsync(HostKeys.Node(datacenterId, node), fingerprint, time, "", ct);
            return fingerprint;
        }
        catch (DbUpdateException)
        {
            // Kept between the read and the write by a simultaneous try: that one is authoritative.
            if (await PinnedAsync() is { } raced)
                return raced;
            throw;
        }
    }

    /// <summary>
    ///     Version read, kept for the session and in the database. A script without a hash (<paramref name="hashed" /> false) that announces the
    ///     application version does not lift a "to update" already kept: only its update (script with the right hash) does.
    /// </summary>
    private async Task RememberVersionAsync(NodeSshSession session, int version, bool hashed, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var host = await db.NodeSshHosts.FirstOrDefaultAsync(h => h.DatacenterId == session.Endpoint.Id && h.Node == session.Node, ct);
        if (!hashed && version == NodeSshRules.ScriptVersion && host?.ScriptVersion == NodeScriptVersion.Stale)
            version = NodeScriptVersion.Stale;
        session.Version = version;
        if (host is null)
            return;
        host.ScriptVersion = version;
        host.ScriptSeenAt = time.GetUtcNow();
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Connection to a node for the duration of a command (and its prerequisites: version, script update).</summary>
    private sealed class NodeSshSession(DatacenterRecord endpoint, AppUser user, string node)
    {
        public DatacenterRecord Endpoint { get; } = endpoint;
        public AppUser User { get; } = user;
        public string Node { get; } = node;
        public string Address { get; set; } = node;
        public string? HostKey { get; set; }
        public int? Version { get; set; }

        /// <summary>Readable detail of the audit of the requested command (not of the script update that precedes it).</summary>
        public string? AuditDetails { get; init; }

        /// <summary>Audit action of the action that runs the command (MTU aligned…), instead of that of the command.</summary>
        public string? AuditAction { get; init; }

        /// <summary>VM targeted by the command (update of its packages), traced instead of the node; null otherwise.</summary>
        public NodeSshAuditGuest? AuditGuest { get; init; }

        /// <summary>Start of the requested command (duration traced by the audit of a command in a VM).</summary>
        public long Started { get; } = Stopwatch.GetTimestamp();

        /// <summary>Line of the requested command (its output bound, for the audit).</summary>
        public string? Wire { get; set; }
    }

    internal bool ArmedByPasskey(DatacenterRecord datacenter) =>
        datacenter.Protection == DatacenterProtection.Production && settings?.GetBoolean(ZoneSettings.ProductionPasskey) == true;

    /// <summary>
    ///     Why the script of the node cannot run these commands, asked before the first step of a job signed with a passkey, which will not replace it on
    ///     the way; null if it can, if the job may replace it, or if the node does not answer (each command then says so).
    /// </summary>
    public async Task<string?> ScriptRefusalAsync(DatacenterRecord datacenter, string node, IEnumerable<NodeSshCommand> commands, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(datacenter);
        if (!ArmedByPasskey(datacenter) || !(await JoinedAsync(datacenter.Id, ct)).ContainsKey(node)
            || !(await RunAsync(datacenter, node, NodeSshCommand.Check, AppUser.System, static _ => Task.CompletedTask, ct)).Success
            || (await JoinedAsync(datacenter.Id, ct)).GetValueOrDefault(node) is not { } version)
            return null;
        return commands.Where(c => version < NodeSshRules.MinVersion(c)).Select(c => OldScript(datacenter, node, version, c).Error?.ToString()).FirstOrDefault();
    }

    /// <summary>Why the script last seen on the node does not know this command, and where to update it; null: it does, or its version is not known yet.</summary>
    internal async Task<string?> OldScriptAsync(DatacenterRecord datacenter, string node, NodeSshCommand command, CancellationToken ct) =>
        (await JoinedAsync(datacenter.Id, ct)).GetValueOrDefault(node) is { } version && version < NodeSshRules.MinVersion(command)
            ? OldScript(datacenter, node, version, command).Error?.ToString()
            : null;

    /// <summary>A script that can update itself is updated with the key (button, or before a command that modifies); older, it is pasted again.</summary>
    private static Execution OldScript(DatacenterRecord? datacenter, string node, int version, NodeSshCommand command) =>
        version == NodeScriptVersion.Stale
            ? StaleScript(datacenter, node)
            : new Execution(L(() => NodeSshRules.ScriptState(version) == NodeSshScriptState.SelfUpdate ? Messages.NodeSsh_ScriptOutdated : Messages.NodeSsh_ScriptTooOld,
                EntityName(datacenter, node), NodeScriptVersion.Text(version), NodeScriptVersion.Text(NodeSshRules.MinVersion(command))), "", null) { Reason = NodeSshVerifyReason.ScriptOld };

    /// <summary>Refusal from a script that carries the application version without having its content: to be updated through the key.</summary>
    private static Execution StaleScript(DatacenterRecord? datacenter, string node) =>
        new(L(() => Messages.NodeSsh_ScriptStale, EntityName(datacenter, node)), "", null) { Reason = NodeSshVerifyReason.ScriptOld };

    /// <summary>Outcome of a command; the error is rendered in the language of whoever reads it (Health writes it in the background).</summary>
    private sealed record Execution(LocalText? Error, string Output, string? Tail, bool CommandFailed = false)
    {
        public int? ExitCode { get; init; }
        public string Stderr { get; init; } = "";
        public NodeSshVerifyReason Reason { get; init; }
        public bool TooLarge { get; init; }
    }
}
