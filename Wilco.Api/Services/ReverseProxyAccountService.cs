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
using Wilco.Api.Proxmox;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>
///     "Install the write account" of a reverse proxy whose server is a VM of a managed datacenter: like the automatic connection
///     of a Docker host, the command of the "Prepare the proxy server" help run as root in the VM by the QEMU agent.
/// </summary>
public interface IReverseProxyAccountService
{
    /// <summary>The VM of the proxy server, the exact command (passkey) or the reason for refusal. Nothing is written, nothing is audited.</summary>
    Task<ReverseProxyAccountProbeDto> ProbeAsync(string proxyId, CancellationToken ct) => ProbeAsync(proxyId, ReverseProxyAccountStep.Write, ct);

    /// <summary>Like <see cref="ProbeAsync(string, CancellationToken)" />, for a "Connect" action (read, read and write, remove the write).</summary>
    Task<ReverseProxyAccountProbeDto> ProbeAsync(string proxyId, ReverseProxyAccountStep step, CancellationToken ct);

    /// <summary>Runs the command read by the dialog (refused if it changed), then the SSH test of the account; audited (4454), success and failure.</summary>
    Task<ReverseProxyAccountResultDto> InstallAsync(string proxyId, ReverseProxyAccountRequest request, AppUser user, CancellationToken ct) =>
        InstallAsync(proxyId, ReverseProxyAccountStep.Write, request, user, ct);

    /// <summary>Like the installation of the write account, for a "Connect" action; audited under its number (4455, 4456, 4457), success and failure.</summary>
    Task<ReverseProxyAccountResultDto> InstallAsync(string proxyId, ReverseProxyAccountStep step, ReverseProxyAccountRequest request, AppUser user, CancellationToken ct);
}

internal sealed class ReverseProxyAccountService(
    IReverseProxyStore store,
    IReverseProxyWriteService sites,
    IReverseProxyService proxies,
    ProxyModules modules,
    IGuestServicesService services,
    IInventoryService inventory,
    INetworkService network,
    IProxmoxClientFactory clients,
    IGuestCommandService guestCommands,
    IGuestCommandShell commandShell,
    NodeSshService ssh,
    ISettingsService settings,
    IAuditService audit,
    IGuestOperationsService guests,
    FunctionGuard functions,
    ILogger<ReverseProxyAccountService> logger) : IReverseProxyAccountService
{
    /// <summary>
    ///     Root in the VM by the agent (read, read and write, removal): the permission of Docker's root actions, "VM command"
    ///     on the targeted VM (scope of a limited account included), on top of the role of the action.
    /// </summary>
    private static readonly FunctionAttribute _GuestCommand = new(Capabilities.VmCommand) { Check = FunctionCheck.Guest };

    /// <summary>Seeing the VM (inventory): only the seen VMs are named in the "ambiguous address" refusal.</summary>
    private static readonly FunctionAttribute _GuestRead = new(Capabilities.Infrastructure) { Check = FunctionCheck.Guest };

    private sealed record Plan(ReverseProxyDto Proxy, ReverseProxyAccountStep Step, string User, string ReadUser, GuestContext? Context, string? Reason, string? Command,
        bool Paste = false, string? Manual = null, bool AgentMissing = false, bool ApiRead = false, GuestIdentity? Identity = null, IReadOnlyList<string>? Parts = null)
    {
        /// <summary>HAProxy whose read is set up by this action (read account, restricted key).</summary>
        public bool PutsRead => Proxy.Kind == ReverseProxyKind.HaProxy && Step is ReverseProxyAccountStep.Read or ReverseProxyAccountStep.ReadWrite;

        public string ConfigPath => Proxy.ConfigPath ?? ReverseProxySites.DefaultConfigPath;
    }

    public async Task<ReverseProxyAccountProbeDto> ProbeAsync(string proxyId, ReverseProxyAccountStep step, CancellationToken ct)
    {
        var plan = await PlanAsync(proxyId, step, ct);
        return new ReverseProxyAccountProbeDto
        {
            ManualCommand = plan.Reason is null || plan.Paste ? plan.Manual : null, Step = step, ApiRead = plan.ApiRead, ReadUser = plan.ReadUser,
            Ready = plan.Reason is null, Reason = plan.Reason, AgentMissing = plan.AgentMissing, DatacenterId = plan.Context?.Datacenter.Id, VmId = plan.Context?.Guest.VmId ?? 0,
            VmName = plan.Context?.Guest.Name ?? "", User = plan.User, Command = plan.Reason is null ? plan.Command : null,
            Identity = plan.Reason is null ? plan.Identity : null
        };
    }

    public async Task<ReverseProxyAccountResultDto> InstallAsync(string proxyId, ReverseProxyAccountStep step, ReverseProxyAccountRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        // Root in the VM: the command permission on the VM sent back by the dialog, checked (and traced if missing) before any read. Without a
        // VM sent back, nothing can be run: the VM of the read is compared further down with that of the request (refusal audited).
        if (step != ReverseProxyAccountStep.Write && !string.IsNullOrEmpty(request.DatacenterId) && request.VmId > 0)
            await CheckGuestAsync(_GuestCommand, request.DatacenterId, request.VmId, true, ct);

        var plan = await PlanAsync(proxyId, step, ct);
        var vm = plan.Context?.Guest.Name ?? "";
        var where = vm.Length > 0 ? vm : plan.Proxy.Name;
        var what = step switch
        {
            ReverseProxyAccountStep.Read => F(Messages.ProxyAgent_ReadAudit, plan.ReadUser, where),
            ReverseProxyAccountStep.ReadWrite when plan.PutsRead => F(Messages.ProxyAgent_ReadWriteAudit, plan.ReadUser, plan.User, where),
            ReverseProxyAccountStep.RemoveWrite => F(Messages.ProxyAgent_RemoveAudit, plan.User, where),
            _ => F(Messages.ProxyAgent_Audit, plan.User, where)
        };
        string? failure = null;
        var done = false;
        try
        {
            if (plan.Reason is { } before)
            {
                (failure, done) = (before, true);
                throw ApiException.Validation(before);
            }

            if (!string.Equals(plan.Command, request.Command.Trim(), StringComparison.Ordinal))
            {
                (failure, done) = (Messages.ProxyAgent_Changed, true);
                throw ApiException.Validation(Messages.ProxyAgent_Changed);
            }

            var context = plan.Context!;
            // The VM shown: the address read again still carries this VM, and it is the same machine (identity gate); otherwise nothing is run.
            if (request.DatacenterId != context.Datacenter.Id || request.VmId != context.Guest.VmId
                || request.Identity is not { } shown || shown.DatacenterId != context.Datacenter.Id || shown.VmId != context.Guest.VmId
                || await guests.EnsureSameGuestAsync(shown, ct) != GuestIdentityMatch.Same)
            {
                (failure, done) = (Messages.ProxyAgent_VmChanged, true);
                throw ApiException.Validation(Messages.ProxyAgent_VmChanged);
            }

            // HAProxy "Read and write": the read then the write, run one after the other (each under the length of a
            // command in the VM); the second only if the first succeeded, like the command shown (";" after an "exit").
            int? exit = null;
            foreach (var part in plan.Parts ?? [plan.Command!])
            {
                var result = await guestCommands.RunAsync(context.Datacenter.Id, context.Guest.VmId, new GuestCommandRequest { Command = part }, user, ct);
                exit = result.TimedOut ? null : result.ExitCode;
                if (exit != 0)
                    break;
            }

            failure = Outcome(plan, vm, exit);
            // Test of the read (HAProxy: SSH of the read account, cat of the file), then of the write (key, sudo, proxy file).
            if (failure is null && plan.PutsRead && await proxies.ReadNowAsync(proxyId, ct) is { State: not ReverseProxyReadState.Read } reading)
                failure = F(Messages.ProxyAgent_ReadVerifyFailed, vm, plan.ReadUser, reading.Error ?? "?");
            if (failure is null && step is ReverseProxyAccountStep.Write or ReverseProxyAccountStep.ReadWrite && await sites.OptionsAsync(proxyId, null, user, ct) is { Writable: false } options)
                failure = F(Messages.ProxyAgent_VerifyFailed, vm, plan.User, options.WhyNot ?? "?");
            // Then an order that is not wilco's, on each account set up: refused, otherwise another line with this key is left there.
            foreach (var write in new[] { false, true })
            {
                var account = write ? plan.User : plan.ReadUser;
                if (failure is null && (write ? step is ReverseProxyAccountStep.Write or ReverseProxyAccountStep.ReadWrite : plan.PutsRead && (step == ReverseProxyAccountStep.Read || account != plan.User))
                                    && await sites.CheckKeyAsync(proxyId, write, user, ct) is { } open)
                    failure = F(Messages.ProxyAgent_VerifyFailed, vm, account, open);
            }

            done = true;
        }
        catch (ApiException ex) when (!done)
        {
            // Arming refused, agent silent at launch, node SSH key missing: the reason of the free command, returned as is.
            (failure, done) = (ex.Message, true);
            throw;
        }
        finally
        {
            var outcome = done ? failure : F(Messages.Docker_Interrupted, what);
            await audit.LogAsync(user, AuditAction(step), AuditEntityTypes.Network, $"proxy/{plan.Proxy.Id}", new AuditContext
            {
                EntityName = plan.Proxy.Name, Datacenter = plan.Context?.Datacenter, Success = outcome is null,
                Detail = AuditDetail.Verbatim(what) + (outcome is null ? null : AuditDetail.Of(nameof(Messages.Words_Semicolon)) + outcome)
            });
        }

        if (failure is not null)
            logger.LogWarning("Reverse proxy {Proxy} : {Step} non posé par l'agent : {Error}", plan.Proxy.Name, step, failure);
        return failure is null ? new ReverseProxyAccountResultDto { Message = Done(plan) } : new ReverseProxyAccountResultDto { Error = failure };
    }

    private static string AuditAction(ReverseProxyAccountStep step) => step switch
    {
        ReverseProxyAccountStep.Read => AuditActions.ReverseProxyReadAccount,
        ReverseProxyAccountStep.ReadWrite => AuditActions.ReverseProxyReadWriteAccount,
        ReverseProxyAccountStep.RemoveWrite => AuditActions.ReverseProxyWriteRemove,
        _ => AuditActions.ReverseProxyWriteAccount
    };

    private static string Done(Plan plan) => plan.Step switch
    {
        ReverseProxyAccountStep.Read => F(Messages.ProxyAgent_ReadDone, plan.Proxy.Name, plan.ReadUser),
        ReverseProxyAccountStep.ReadWrite when plan.PutsRead => F(Messages.ProxyAgent_ReadWriteDone, plan.Proxy.Name, plan.ReadUser, plan.User),
        ReverseProxyAccountStep.RemoveWrite => F(Messages.ProxyAgent_RemoveDone, plan.Proxy.Name, plan.User),
        _ => F(Messages.ProxyAgent_Done, plan.Proxy.Name, plan.User)
    };

    /// <summary>Reason for a non-zero exit code: the read part (code 46) names the read account; the removal refused by visudo has its own text.</summary>
    private static string? Outcome(Plan plan, string vm, int? exit)
    {
        var refusal = ReverseProxyAgentRules.After(exit);
        if (plan.Step == ReverseProxyAccountStep.RemoveWrite && refusal == ReverseProxyAgentRefusal.SudoRejected)
            return F(Messages.ProxyAgent_RemoveRejected, vm);
        return refusal is ReverseProxyAgentRefusal.ReadFailed or ReverseProxyAgentRefusal.PathRefused
            ? ReverseProxyAgentRules.Reason(refusal, plan.Proxy.Name, vm, plan.ReadUser, plan.ConfigPath)
            : ReverseProxyAgentRules.Reason(refusal, plan.Proxy.Name, vm, plan.User, exitCode: exit);
    }

    /// <summary>
    ///     The proxy, its accounts, the VM carrying its address (only one among the guests of the datacenters), the refusals of the Docker connection
    ///     (VM, powered on, agent answering, Linux), the node's SSH key, then the command of the action: read (read account and key restricted to
    ///     cat), write account (key and sudo rules of the help; Traefik: its directory read from its static configuration by the agent), both,
    ///     or the removal of the write. Traefik for reading: nothing to set up, it is read through its API (its static configuration is never changed).
    /// </summary>
    private async Task<Plan> PlanAsync(string proxyId, ReverseProxyAccountStep step, CancellationToken ct)
    {
        var plan = await AutoPlanAsync(proxyId, step, ct);
        // "By hand" always offered: also when the agent can, the same script to paste; not for a refusal that makes it useless (Windows, refused path).
        return plan.Reason is null || plan.Paste ? plan with { Manual = await ManualAsync(plan, ct) } : plan;
    }

    /// <summary>
    ///     Without a guest agent: the same command formatted for a root shell. Traefik: the server reads its directory from its
    ///     static configuration itself. Null without a key or without a safe rule.
    /// </summary>
    /// <summary>Bound of a file written by the root script (KB), written into the script on "Connect".</summary>
    private int MaxKiB() => (int)Math.Clamp(settings.GetInteger(ReverseProxySettings.WriteMaxKiB), 16, 65536);

    private async Task<string?> ManualAsync(Plan plan, CancellationToken ct)
    {
        var key = await ssh.PublicKeyAsync(ct);
        if (string.IsNullOrWhiteSpace(key))
            return null;
        var (proxy, user) = (plan.Proxy, plan.User);
        var tag = ReverseProxyAgentRules.InstanceTag(proxy.Id);
        if (plan.Step == ReverseProxyAccountStep.RemoveWrite)
            return ReverseProxyAgentRules.Manual(ReverseProxyAgentRules.RemoveWriteCommand(user, key, tag));
        if (plan.Step == ReverseProxyAccountStep.Read)
            return ReverseProxyAgentRules.Manual(ReverseProxyAgentRules.ReadCommand(plan.ReadUser, plan.ConfigPath, key, tag));
        if (proxy.Kind != ReverseProxyKind.HaProxy)
            return ReverseProxyAgentRules.ManualTraefikCommand(user, key, settings.GetText(ReverseProxySettings.TraefikStaticConfig).Trim(), tag, MaxKiB());
        return ReverseProxyAgentRules.Manual(plan.Step == ReverseProxyAccountStep.ReadWrite
            ? ReverseProxyAgentRules.ReadWriteCommand(plan.ReadUser, plan.ConfigPath, user, key, tag, MaxKiB())
            : ReverseProxyAgentRules.HaproxyCommand(user, key, plan.ConfigPath, tag, MaxKiB()));
    }

    private async Task<Plan> AutoPlanAsync(string proxyId, ReverseProxyAccountStep step, CancellationToken ct)
    {
        var proxy = (await store.GetTargetsAsync(ct)).FirstOrDefault(t => t.Proxy.Id == proxyId)?.Proxy ?? throw ApiException.NotFound(Messages.Error_Proxy_NotFound);
        var user = settings.GetText(ReverseProxySettings.WriteUser).Trim();
        var readUser = proxy.Kind == ReverseProxyKind.HaProxy ? (proxy.Username ?? ReverseProxySites.DefaultUser).Trim() : "";
        var empty = new Plan(proxy, step, user, readUser, null, null, null);
        // The accounts set up here are those of the client of wilco itself, which this proxy no longer has: nothing is run in its VM.
        if (step != ReverseProxyAccountStep.RemoveWrite && await modules.PlaceOfAsync(AppUser.System, proxy, RecordUse.Read, ct) is not null)
            return empty with { Reason = F(Messages.Docker_NotByModule, proxy.Name) };
        // Traefik for reading: its API, nothing to install (its static configuration and its restart stay manual, "API open" help).
        if (step == ReverseProxyAccountStep.Read && proxy.Kind != ReverseProxyKind.HaProxy)
            return empty with { Reason = F(Messages.ProxyAgent_TraefikApi, proxy.Name), ApiRead = true };
        if (step != ReverseProxyAccountStep.Read && !ReverseProxySiteValidator.IsSshUser(user))
            return empty with { Reason = Messages.Error_ProxySite_NoWriteUser };
        if (empty.PutsRead && !ReverseProxySiteValidator.IsSshUser(readUser))
            return empty with { Reason = F(Messages.ProxyAgent_ReadFailed, proxy.Name, readUser, empty.ConfigPath) };
        if (step == ReverseProxyAccountStep.RemoveWrite && proxy.Kind == ReverseProxyKind.HaProxy && string.Equals(readUser, user, StringComparison.Ordinal))
            return empty with { Reason = F(Messages.ProxyAgent_SameUser, proxy.Name, user) };
        // Read only when the read account is the write account: the key restricted to cat would replace the write key.
        if (step == ReverseProxyAccountStep.Read && proxy.Kind == ReverseProxyKind.HaProxy && string.Equals(readUser, user, StringComparison.Ordinal))
            return empty with { Reason = F(Messages.ProxyAgent_SameUserRead, proxy.Name, user) };
        // Saved paths outside the proxy's directories (old proxy, import): neither read permission nor sudo rule set up, the reason told.
        if (proxy.Kind == ReverseProxyKind.HaProxy && step != ReverseProxyAccountStep.RemoveWrite && !ReverseProxyValidator.IsHaproxyConfigPath(empty.ConfigPath))
            return empty with { Reason = F(Messages.ProxyAgent_PathRefused, proxy.Name, empty.ConfigPath) };
        var traefikConfig = settings.GetText(ReverseProxySettings.TraefikStaticConfig).Trim();
        if (proxy.Kind != ReverseProxyKind.HaProxy && step is ReverseProxyAccountStep.Write or ReverseProxyAccountStep.ReadWrite
                                                   && !ReverseProxyValidator.IsTraefikStaticConfigPath(traefikConfig))
            return empty with { Reason = F(Messages.ProxyAgent_TraefikPathRefused, proxy.Name, traefikConfig) };
        var host = ReverseProxySites.Host(proxy.Address);
        var read = await services.GetAllAsync(ct);
        var owners = read.SelectMany(d => d.Guests.Where(g => string.Equals(g.Address, host, StringComparison.OrdinalIgnoreCase))
            .Select(g => (d.DatacenterId, g.VmId))).Distinct().ToList();
        // The services are those of the running VMs: the address of a stopped one, or not read yet, is in the Network report.
        if (owners.Count == 0)
            foreach (var datacenter in read)
                owners.AddRange((await network.GetGuestIpsAsync(datacenter.DatacenterId, ct))
                    .Where(g => string.Equals(GuestServiceRules.ServiceAddress(g.Ips), host, StringComparison.OrdinalIgnoreCase)).Select(g => (datacenter.DatacenterId, g.VmId)));
        if (owners.Count == 0)
            return empty with { Reason = ReverseProxyAgentRules.Reason(ReverseProxyAgentRefusal.NoVm, proxy.Name, "", user), Paste = true };
        // Several VMs (overlapping client networks, several datacenters): nothing is run; only the seen VMs are named.
        if (owners.Count > 1)
            return empty with { Reason = F(Messages.ProxyAgent_Ambiguous, proxy.Name, host, await VisibleNamesAsync(owners, ct)), Paste = true };
        // Root in the VM: without the command permission on it, the reason (an out-of-view VM stays "not a managed VM"), the command to paste remains.
        if (step != ReverseProxyAccountStep.Write && await GuestRefusalAsync(owners[0].DatacenterId, owners[0].VmId, ct) is var (hidden, denied) && (hidden || denied is not null))
            return empty with { Reason = denied ?? ReverseProxyAgentRules.Reason(ReverseProxyAgentRefusal.NoVm, proxy.Name, "", user), Paste = true };

        var context = await inventory.FindFreshGuestAsync(owners[0].DatacenterId, owners[0].VmId, ct);
        var guest = context.Guest;
        var (answers, windows, _) = await GuestAgentCheck.ReadAsync(clients, settings, context, ct);
        var refusal = ReverseProxyAgentRules.Before(true, guest.Type, guest.IsTemplate, guest.IsRunning, answers, windows);
        var reason = ReverseProxyAgentRules.Reason(refusal, proxy.Name, guest.Name, user);
        var paste = ReverseProxyAgentRules.CanPaste(refusal);
        // Node SSH key missing or other blocker of the path through the agent: the server is fine, the command to paste is still offered.
        if (reason is null && await commandShell.ProblemAsync(context, ct) is { } node)
            (reason, paste) = (node, true);
        var plan = empty with { Context = context };
        if (reason is not null)
            return plan with { Reason = reason, Paste = paste, AgentMissing = refusal == ReverseProxyAgentRefusal.AgentSilent };

        var key = await ssh.PublicKeyAsync(ct);
        if (string.IsNullOrWhiteSpace(key))
            return plan with { Reason = F(Messages.Proxy_NoKey, proxy.Name) };
        var tag = ReverseProxyAgentRules.InstanceTag(proxy.Id);
        var parts = proxy.Kind != ReverseProxyKind.HaProxy ? null
            : step == ReverseProxyAccountStep.ReadWrite ? ReverseProxyAgentRules.ReadWriteParts(readUser, plan.ConfigPath, user, key, tag, MaxKiB())
            : step == ReverseProxyAccountStep.Write ? ReverseProxyAgentRules.HaproxyParts(user, key, plan.ConfigPath, tag, MaxKiB())
            : null;
        var command = step switch
        {
            ReverseProxyAccountStep.Read => ReverseProxyAgentRules.ReadCommand(readUser, plan.ConfigPath, key, tag),
            ReverseProxyAccountStep.RemoveWrite => ReverseProxyAgentRules.RemoveWriteCommand(user, key, tag),
            _ when proxy.Kind == ReverseProxyKind.HaProxy => parts is null ? ReverseProxyAgentRules.HaproxyCommand(user, key, plan.ConfigPath, tag, MaxKiB()) : ReverseProxyAgentRules.JoinParts(parts),
            _ => null
        };
        if (command is null && proxy.Kind != ReverseProxyKind.HaProxy && step is ReverseProxyAccountStep.Write or ReverseProxyAccountStep.ReadWrite)
        {
            var path = traefikConfig;
            var directory = ReverseProxyEditRules.TraefikDirectory(await FileAsync(context, path, ct));
            if (directory is null)
                return plan with { Reason = ReverseProxyAgentRules.Reason(ReverseProxyAgentRefusal.NoDirectory, proxy.Name, guest.Name, user, path) };
            parts = ReverseProxyAgentRules.TraefikParts(user, key, path, directory, tag, MaxKiB());
            command = parts is null ? null : ReverseProxyAgentRules.JoinParts(parts);
        }

        return command is null
            ? plan with { Reason = F(Messages.Error_ProxySite_NoDirectory, proxy.Name, proxy.ConfigPath ?? "") }
            : plan with { Command = command, Parts = parts, Identity = await guests.CaptureIdentityAsync(context.Datacenter.Id, guest.VmId, ct) };
    }

    /// <summary>Check of a function on the VM (same guard as [Function] of the Docker routes): 404 out of view, 403 without the function.</summary>
    private Task CheckGuestAsync(FunctionAttribute function, string datacenterId, int vmId, bool audited, CancellationToken ct) =>
        functions.CheckAsync(function, name => name == function.VmIdRoute ? vmId.ToString(System.Globalization.CultureInfo.InvariantCulture) : datacenterId,
            $"reverse-proxy {datacenterId}/{vmId}", ct, audited);

    /// <summary>Read of the dialog: VM out of view (true, nothing is revealed), or the reason for the missing command permission; (false, null): permission present.</summary>
    private async Task<(bool Hidden, string? Denied)> GuestRefusalAsync(string datacenterId, int vmId, CancellationToken ct)
    {
        try
        {
            await CheckGuestAsync(_GuestCommand, datacenterId, vmId, false, ct);
            return (false, null);
        }
        catch (ApiException ex) when (ex.StatusCode == StatusCodes.Status404NotFound)
        {
            return (true, null);
        }
        catch (ApiException ex) when (ex.StatusCode == StatusCodes.Status403Forbidden)
        {
            return (false, ex.Message);
        }
    }

    /// <summary>"(vm1 · dc1, vm2 · dc2)": the VMs the person sees among those carrying the address; empty if they see none.</summary>
    private async Task<string> VisibleNamesAsync(IEnumerable<(string DatacenterId, int VmId)> owners, CancellationToken ct)
    {
        var names = new List<string>();
        foreach (var (datacenterId, vmId) in owners)
        {
            try
            {
                await CheckGuestAsync(_GuestRead, datacenterId, vmId, false, ct);
                var found = await inventory.FindGuestAsync(datacenterId, vmId, ct);
                names.Add($"{found.Guest.Name} ({found.Datacenter.Name})");
            }
            catch (ApiException)
            {
                // Out of view: neither name nor datacenter.
            }
        }

        return names.Count == 0 ? "" : " (" + string.Join(", ", names) + ")";
    }

    /// <summary>File read in the VM by the agent (agent/file-read, read-only); null if it is absent or the read refused.</summary>
    private async Task<string?> FileAsync(GuestContext context, string path, CancellationToken ct)
    {
        try
        {
            var read = await clients.CreateReader(context.Datacenter).GetAsync<JsonElement>($"{context.Path}/agent/file-read",
                new Dictionary<string, string?> { ["file"] = path }, settings.AgentTimeout(), ct);
            return JsonRead.Str(read, "content");
        }
        catch (Exception ex) when (ex is ApiException or HttpRequestException || (ex is TaskCanceledException && !ct.IsCancellationRequested))
        {
            return null;
        }
    }
}
