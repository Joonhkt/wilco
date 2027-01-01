using System.Globalization;
using System.Text.Json;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

public interface INodeOnboardingService
{
    /// <summary>
    ///     Checks step: the new host read through the SSH key, compared to the other hosts (read through the API); nothing is modified.
    /// </summary>
    Task<NodeChecksDto> ChecksAsync(string datacenterId, NodeJoinRequest request, AppUser user, CancellationToken ct);

    /// <summary>"Fix" a check: fix recomputed here, through the SSH key (arming, audit); a job for the update.</summary>
    Task<NodeFixResultDto> FixAsync(string datacenterId, NodeFixRequest request, AppUser user, CancellationToken ct);

    /// <summary>
    ///     Page of a node, "Set up the host": repositories, NTP and DNS of an existing node, compared to the other nodes as at the
    ///     Checks step; repositories and DNS through the API, NTP through the SSH key ("host-facts"); nothing is modified.
    /// </summary>
    Task<NodeChecksDto> SettingsAsync(string datacenterId, string node, AppUser user, CancellationToken ct);

    /// <summary>"Set up" the repositories, NTP or DNS of an existing node: same fix as "Fix", through the SSH key (arming, audit).</summary>
    Task<NodeFixResultDto> FixSettingAsync(string datacenterId, string node, string code, AppUser user, CancellationToken ct);

    /// <summary>The SSH key reaches the new host (after a restart, a network change); nothing is modified.</summary>
    Task<bool> ReachableAsync(string datacenterId, NodeJoinRequest request, AppUser user, CancellationToken ct);

    /// <summary>Network step: the network of the model host copied (bond, VLAN, jumbo), and what changes; nothing is modified.</summary>
    Task<NodeNetworkPlanDto> NetworkPlanAsync(string datacenterId, NodeNetworkRequest request, AppUser user, CancellationToken ct);

    /// <summary>Applies the suggested network, with automatic revert after the delay unless "Keep" (arming, audit).</summary>
    Task<NodeNetworkApplyDto> ApplyNetworkAsync(string datacenterId, NodeNetworkRequest request, AppUser user, CancellationToken ct);

    /// <summary>"Keep" the applied network (automatic revert stopped).</summary>
    Task KeepNetworkAsync(string datacenterId, NodeJoinRequest request, AppUser user, CancellationToken ct);

    /// <summary>"Revert now" to the old network configuration.</summary>
    Task RevertNetworkAsync(string datacenterId, NodeJoinRequest request, AppUser user, CancellationToken ct);

    /// <summary>iperf3 throughput from the new host to the model host (iperf3 installed if missing: arming, audit).</summary>
    Task<NodeIperfDto> IperfAsync(string datacenterId, NodeNetworkRequest request, AppUser user, CancellationToken ct);

    /// <summary>
    ///     Cluster step: what is done and what remains (node joined, Ceph, PBS, firewall, 2FA, HA test, accounts); nothing is modified.
    /// </summary>
    Task<NodeClusterStateDto> ClusterStateAsync(string datacenterId, NodeStepRequest request, AppUser user, CancellationToken ct);

    Task<NodePbsResultDto> AddPbsAsync(string datacenterId, NodeStepRequest request, AppUser user, CancellationToken ct);
    Task UndoPbsAsync(string datacenterId, NodePbsUndoRequest request, AppUser user, CancellationToken ct);
    Task<NodeFirewallResultDto> CopyFirewallAsync(string datacenterId, NodeStepRequest request, AppUser user, CancellationToken ct);
    Task UndoFirewallAsync(string datacenterId, NodeFirewallUndoRequest request, AppUser user, CancellationToken ct);
    Task<NodeTotpResultDto> AddTotpAsync(string datacenterId, NodeTotpRequest request, AppUser user, CancellationToken ct);
    Task UndoTotpAsync(string datacenterId, NodeTotpUndoRequest request, AppUser user, CancellationToken ct);
    Task<NodeHostExtrasDto> HostExtrasAsync(string datacenterId, NodeStepRequest request, AppUser user, CancellationToken ct);
    Task UndoHostExtrasAsync(string datacenterId, NodeHostExtrasUndoRequest request, AppUser user, CancellationToken ct);

    /// <summary>HA test: a running VM migrated to the new host, then brought back (a job, migrations audited).</summary>
    Task<JobDto> HaTestAsync(string datacenterId, NodeHaTestRequest request, AppUser user, CancellationToken ct);
}

/// <summary>
///     "Add a node" wizard, Checks, Network and Cluster steps; the Access step is the preview of the addition
///     (<see cref="INodeJoinService" />), joining the cluster its job (pvecm add). Before the addition, the new host is only read and modified
///     through the maintenance SSH key (wilco-maint script, Pvesh on the host); the other hosts through the API (read-only),
///     like host health. Each command that modifies passes the datacenter arming veto and is audited by
///     <see cref="NodeSshService" />; each write through the API, by the datacenter write client (veto), audited here.
/// </summary>
internal sealed partial class NodeOnboardingService(
    IInventoryService inventory,
    IProxmoxClientFactory clients,
    NodeSshService ssh,
    INodeJoinService joins,
    ICephSetupService ceph,
    IGuestOperationsService guests,
    IJobRunner jobs,
    IAuditService audit,
    ISettingsService settings,
    TimeProvider time,
    IInfraScope scope,
    ILogger<NodeOnboardingService> logger) : INodeOnboardingService
{
    private static readonly JsonSerializerOptions _Json = new() { PropertyNameCaseInsensitive = true };

    /// <summary>The new host, by its name and address (checked as for the addition).</summary>
    private static void Validate(string name, string address, string? link1 = null)
    {
        if (NodeJoinRules.Validate(new NodeJoinRequest { Name = name, Address = address, Link1 = link1 }) is { } invalid)
            throw ApiException.Validation(invalid);
    }

    /// <summary>
    ///     New host before the addition: refused if it is already in the cluster (name, address) or if its address is known elsewhere (node of
    ///     another datacenter, PBS); no key command is then sent to it.
    /// </summary>
    private async Task EnsureNewHostAsync(string datacenterId, string name, string address, string? link1, CancellationToken ct)
    {
        if (await joins.NewHostRefusalAsync(datacenterId, name, address, link1, ct) is { } refusal)
            throw ApiException.InvalidState(refusal);
    }

    /// <summary>The name of the new host alone (actions of the Cluster step: the host is reached through the cluster).</summary>
    private static void ValidateName(string name)
    {
        if (NodeSshRules.DelnodeArgument(name, "") is null)
            throw ApiException.Validation(F(Messages.NodeJoin_InvalidName, name));
    }

    public async Task<NodeChecksDto> ChecksAsync(string datacenterId, NodeJoinRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        Validate(request.Name, request.Address, request.Link1);
        await EnsureNewHostAsync(datacenterId, request.Name, request.Address, request.Link1, ct);
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var (dto, _) = await SurveyAsync(datacenter, request.Name, request.Address, request.Link1, user, ct);
        return dto;
    }

    public async Task<NodeFixResultDto> FixAsync(string datacenterId, NodeFixRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        Validate(request.Name, request.Address, request.Link1);
        await EnsureNewHostAsync(datacenterId, request.Name, request.Address, request.Link1, ct);
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var (_, checks) = await SurveyAsync(datacenter, request.Name, request.Address, request.Link1, user, ct);
        var check = checks.FirstOrDefault(c => c.Check.Code == request.Code)
                    ?? throw ApiException.Validation(F(Messages.Onboard_UnknownCheck, request.Code));
        if (check is not { Check.State: NodeCheckState.Fix, Command: { } command })
            throw ApiException.InvalidState(F(Messages.Onboard_NothingToFix, check.Check.Label));
        var details = F(Messages.Onboard_Audit_Fix, request.Name, check.Check.Label, check.Check.Change);

        if (check.Check.Job)
        {
            // Package update: long, in a job (output followed), like the maintenance of a node.
            await clients.EnsureArmedAsync(datacenter, user, OperationCodes.ForAudit(AuditActions.NodeUpgrade, AuditEntityTypes.Node), ct);
            var (name, address) = (request.Name, request.Address);
            var step = new JobStep(F(Messages.Onboard_Step_Upgrade, name), async (context, token) =>
            {
                var run = await ssh.RunAsync(datacenter, name, command, user, lines => context.AppendOutputAsync(lines), token, check.Argument, address,
                    auditDetails: details);
                if (!run.Success)
                    throw ApiException.InvalidState(run.Error ?? "");
                await context.ReportAsync(F(Messages.Onboard_UpgradeDone, name));
                return null;
            }) { MaxDuration = TimeSpan.FromHours(settings.GetInteger(MaintenanceSettings.StepMaxHours)) };
            // Number of the update of a host (23·81), not that of the addition.
            var job = await jobs.StartAsync(ToolIds.NodeAdd, F(Messages.Onboard_Step_Upgrade, name), datacenter, user, [step], 1, AppLinks.Datacenter(datacenter.Id),
                OperationCodes.ForAudit(AuditActions.NodeUpgrade, AuditEntityTypes.Node));
            return new NodeFixResultDto { Job = job, Message = F(Messages.Onboard_UpgradeLaunched, name) };
        }

        var result = await ssh.RunAsync(datacenter, request.Name, command, user, _ => Task.CompletedTask, ct, check.Argument, request.Address, auditDetails: details);
        if (!result.Success)
            throw ApiException.InvalidState(result.Error ?? F(Messages.Onboard_FixFailed, check.Check.Label));
        logger.LogInformation("Nouvel hôte {Node} de {Datacenter} : « {Check} » corrigé par {User}", request.Name, datacenter.Name, check.Check.Code, user.Email);
        if (check.Check.Reboots)
            return new NodeFixResultDto
            {
                Rebooting = true, RebootWaitMinutes = (int)Math.Max(1, settings.GetInteger(MaintenanceSettings.NodeReturnMinutes)), Message = F(Messages.Onboard_Rebooting, request.Name)
            };
        var (checksDto, _) = await SurveyAsync(datacenter, request.Name, request.Address, request.Link1, user, ct);
        return new NodeFixResultDto { Checks = checksDto, Message = F(Messages.Onboard_Fixed, check.Check.Label) };
    }

    public async Task<bool> ReachableAsync(string datacenterId, NodeJoinRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        Validate(request.Name, request.Address);
        await EnsureNewHostAsync(datacenterId, request.Name, request.Address, request.Link1, ct);
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        return (await ssh.RunAsync(datacenter, request.Name, NodeSshCommand.Check, user, _ => Task.CompletedTask, ct, address: request.Address)).Success;
    }

    // ------------------------------------------------------------------ existing node (page, "Set up the host")

    /// <summary>The three adjustable checks of an existing node.</summary>
    private static readonly string[] _SettingCodes = [NodeOnboardingRules.Repos, NodeOnboardingRules.Clock, NodeOnboardingRules.Dns];

    /// <summary>
    ///     "Set up the host" (Repositories, NTP and DNS are slow to read): the last reading of the node served
    ///     right away, read again in the background when it has passed the "interface.noeud.reglages-gardes" setting; only the first one waits. Per
    ///     person
    ///     (the SSH key reads in their name), bounded to the nodes opened within 12 hours (6.5 to 7.9 s when cold).
    /// </summary>
    private readonly Prefetch.ViewSnapshot<NodeChecksDto> _Settings = new(time);

    private static readonly TimeSpan _SettingsKept = TimeSpan.FromHours(12);

    // The line texts are written in the person's language; a reading in another language is never served again.
    private static string SettingsView(string node, AppUser user) => $"{node}|{user.Id}|{CultureInfo.CurrentUICulture.Name}";

    public async Task<NodeChecksDto> SettingsAsync(string datacenterId, string node, AppUser user, CancellationToken ct)
    {
        // Datacenter and node checked within the request, before the kept value; the background re-read reads the datacenter again (token changed in
        // between).
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        await EnsureNodeAsync(datacenter, node, ct);
        _Settings.Prune(time.GetUtcNow() - _SettingsKept);
        // The reading (NTP and clock through the key) serves the following visits for the duration of the setting, then is read again in the
        // background.
        var keep = TimeSpan.FromSeconds(Math.Max(0, settings.GetInteger(NoeudsSettings.HostSettingsKeepSeconds)));
        return await ScrubAsync(await _Settings.GetAsync(datacenter.Id, SettingsView(node, user), ReadSettings(datacenter.Id, node, user), keep, false, ct), ct);
    }

    /// <summary>A member node reads neither the name nor the address of a node outside its scope (reference node, messages).</summary>
    private async Task<NodeChecksDto> ScrubAsync(NodeChecksDto dto, CancellationToken ct)
    {
        var mask = await scope.TextMaskAsync(dto.Datacenter.Id, ct);
        return mask.IsEmpty
            ? dto
            : dto with
            {
                Member = mask.TextOrNull(dto.Member), Error = mask.TextOrNull(dto.Error),
                Checks = [.. dto.Checks.Select(c => c with { Message = mask.Text(c.Message), Change = mask.TextOrNull(c.Change) })]
            };
    }

    private Func<CancellationToken, Task<NodeChecksDto>> ReadSettings(string datacenterId, string node, AppUser user)
    {
        // Background re-read (preload): in the language of the view, not that of the server.
        var (culture, ui) = (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture);
        return async token =>
        {
            (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture) = (culture, ui);
            return (await SettingsSurveyAsync(await inventory.GetDatacenterAsync(datacenterId, token), node, user, token)).Dto;
        };
    }

    private async Task EnsureNodeAsync(DatacenterRecord datacenter, string node, CancellationToken ct)
    {
        if (!(await inventory.GetNodesAsync(datacenter, ct)).Any(n => n.Name == node))
            throw ApiException.NotFound(F(Messages.NodeSettings_UnknownNode, node));
    }

    public async Task<NodeFixResultDto> FixSettingAsync(string datacenterId, string node, string code, AppUser user, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var (_, checks) = await SettingsSurveyAsync(datacenter, node, user, ct);
        var check = checks.FirstOrDefault(c => c.Check.Code == code) ?? throw ApiException.Validation(F(Messages.Onboard_UnknownCheck, code));
        if (check is not { Check.State: NodeCheckState.Fix, Command: { } command })
            throw ApiException.InvalidState(F(Messages.Onboard_NothingToFix, check.Check.Label));
        var details = F(Messages.NodeSettings_Audit_Fix, node, check.Check.Label, check.Check.Change);
        var result = await ssh.RunAsync(datacenter, node, command, user, _ => Task.CompletedTask, ct, check.Argument, auditDetails: details);
        if (!result.Success)
            throw ApiException.InvalidState(result.Error ?? F(Messages.Onboard_FixFailed, check.Check.Label));
        // Read again and kept: the next visit shows the setting made.
        var dto = await _Settings.GetAsync(datacenter.Id, SettingsView(node, user), ReadSettings(datacenter.Id, node, user), TimeSpan.Zero, true, ct);
        return new NodeFixResultDto { Checks = await ScrubAsync(dto, ct), Message = F(Messages.Onboard_Fixed, check.Check.Label) };
    }

    /// <summary>
    ///     The node and the other online nodes through the API (repositories, time zone, DNS), its NTP and clock through the key; without a key,
    ///     the NTP line is "later" (unreadable), the other two are still read.
    /// </summary>
    private async Task<(NodeChecksDto Dto, IReadOnlyList<OnboardingCheck> Checks)> SettingsSurveyAsync(DatacenterRecord datacenter, string node, AppUser user,
        CancellationToken ct)
    {
        var nodes = await inventory.GetNodesAsync(datacenter, ct);
        if (!nodes.Any(n => n.Name == node))
            throw ApiException.NotFound(F(Messages.NodeSettings_UnknownNode, node));
        var reader = clients.CreateReader(datacenter);
        var members = nodes.Where(n => n.Online && n.Name != node).Select(n => n.Name).Order(StringComparer.Ordinal).ToList();
        var reference = members.FirstOrDefault();
        // All at the same time (node APIs, SSH key of the node and the reference), without the packages or the network, which
        // these three settings do not read (apt/versions is Proxmox's slowest reading).
        var selfTask = ReadMemberAsync(reader, node, ct, settingsOnly: true);
        var membersTask = Task.WhenAll(members.Select(m => ReadMemberAsync(reader, m, ct, settingsOnly: true)));
        var hostTask = HostFactsAsync(datacenter, node, null, [], [], user, ct);
        var referenceTask = reference is null ? null : HostFactsAsync(datacenter, reference, null, [], [], user, ct);
        await Task.WhenAll(new Task[] { selfTask, membersTask, hostTask, referenceTask ?? Task.CompletedTask });
        var (self, memberFacts) = (selfTask.Result, membersTask.Result);
        var (host, offset, _) = hostTask.Result;
        var ntp = referenceTask is null || host is null ? null : referenceTask.Result.Facts?.NtpServers;
        var survey = new OnboardingSurvey
        {
            Node = node, Address = "", HostRepositories = self.Repositories,
            HostSubscription = host?.Subscription is null ? null : host.Subscription == "active", ClockOffset = offset,
            HostTimezone = self.Timezone, HostNtp = host?.Ntp ?? false, HostDns = self.Dns,
            MemberRepositories = memberFacts.Where(f => f.Repositories is not null).ToDictionary(f => f.Node, f => f.Repositories!, StringComparer.Ordinal),
            MemberTimezones = memberFacts.Where(f => f.Timezone is not null).ToDictionary(f => f.Node, f => f.Timezone!, StringComparer.Ordinal),
            MemberDns = memberFacts.Where(f => f.Dns is not null).ToDictionary(f => f.Node, f => f.Dns!.Value, StringComparer.Ordinal),
            NtpServers = ntp is { Count: > 0 } servers ? servers : DefaultNtpServers(), DefaultDns = settings.GetText(NouvelHoteSettings.Dns),
            ClockThresholdSeconds = (int)settings.GetInteger(HealthSettings.ClockDriftSeconds)
        };
        var checks = NodeOnboardingRules.Checks(survey).Where(c => _SettingCodes.Contains(c.Check.Code))
            .Select(c => host is null && c.Check.Code == NodeOnboardingRules.Clock
                ? new OnboardingCheck(c.Check with { State = NodeCheckState.Later, Message = Messages.Onboard_Unread, Change = null })
                : c)
            .ToList();
        var dto = new NodeChecksDto { Datacenter = datacenter.ToRef(), Node = node, Member = reference, Checks = [.. checks.Select(c => c.Check)] };
        return (dto, checks);
    }

    // ------------------------------------------------------------------ lecture

    /// <summary>The new host through the SSH key ("host-facts"), the others through the API, then the checks.</summary>
    private async Task<(NodeChecksDto Dto, IReadOnlyList<OnboardingCheck> Checks)> SurveyAsync(DatacenterRecord datacenter, string node, string address,
        string? link1, AppUser user, CancellationToken ct)
    {
        inventory.Invalidate(datacenter.Id);
        var nodes = await inventory.GetNodesAsync(datacenter, ct);
        var reader = clients.CreateReader(datacenter);
        var members = nodes.Where(n => n.Online && n.Name != node).Select(n => n.Name).Order(StringComparer.Ordinal).ToList();
        var reference = members.FirstOrDefault();
        var corosync = await CorosyncTargetsAsync(reader, node, link1 is not null, ct);
        var pbs = await PbsServersAsync(reader, ct);
        var memberFacts = await Task.WhenAll(members.Select(m => ReadMemberAsync(reader, m, ct)));
        var rootTotp = await RootTotpAsync(reader, ct);

        var (host, offset, error) = await HostFactsAsync(datacenter, node, address, corosync.Select(t => t.Address).Distinct(StringComparer.Ordinal).ToList(), pbs,
            user, ct);
        var dto = new NodeChecksDto { Datacenter = datacenter.ToRef(), Node = node, Member = reference };
        if (host is null)
            return (dto with { Error = error }, []);

        var ntp = reference is null ? null : (await HostFactsAsync(datacenter, reference, null, [], [], user, ct)).Facts?.NtpServers;
        var survey = new OnboardingSurvey
        {
            Node = node, Address = address, Link1 = link1,
            HostPackages = Deserialize<List<PveAptVersion>>(host.Versions), HostRepositories = host.Repositories is { } repos ? HostRules.EnabledRepositories(repos) : null,
            HostSubscription = host.Subscription is null ? null : host.Subscription == "active", ClockOffset = offset,
            HostTimezone = host.Time is { } t ? NodeParsers.Text(t, "timezone") : null, HostNtp = host.Ntp, HostDns = host.Dns,
            HostInterfaces = host.Network is { } net ? HostRules.Interfaces(net) : null, Pings = host.Pings, PbsReach = host.Tcp,
            MemberPackages = memberFacts.Where(f => f.Packages is not null).ToDictionary(f => f.Node, f => (IReadOnlyList<PveAptVersion>)f.Packages!, StringComparer.Ordinal),
            MemberRepositories = memberFacts.Where(f => f.Repositories is not null).ToDictionary(f => f.Node, f => f.Repositories!, StringComparer.Ordinal),
            MemberTimezones = memberFacts.Where(f => f.Timezone is not null).ToDictionary(f => f.Node, f => f.Timezone!, StringComparer.Ordinal),
            MemberDns = memberFacts.Where(f => f.Dns is not null).ToDictionary(f => f.Node, f => f.Dns!.Value, StringComparer.Ordinal),
            MemberInterfaces = memberFacts.Where(f => f.Interfaces is not null).ToDictionary(f => f.Node, f => f.Interfaces!, StringComparer.Ordinal),
            NtpServers = ntp is { Count: > 0 } servers ? servers : DefaultNtpServers(), DefaultDns = settings.GetText(NouvelHoteSettings.Dns),
            Corosync = corosync, PbsServers = pbs, RootTwoFactor = rootTotp,
            ClockThresholdSeconds = (int)settings.GetInteger(HealthSettings.ClockDriftSeconds)
        };
        var checks = NodeOnboardingRules.Checks(survey);
        return (dto with { Checks = [.. checks.Select(c => c.Check)] }, checks);
    }

    private IReadOnlyList<string> DefaultNtpServers() =>
        settings.GetText(NouvelHoteSettings.NtpServers).Split([',', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>
    ///     "host-facts" on a host (the new one, or the model host for its NTP servers); the clock offset is measured between sending the
    ///     command and receiving its first line (the time, written before any reading). Null and the reason if the host cannot be read.
    /// </summary>
    private async Task<(HostFactsAnswer? Facts, long? Offset, string? Error)> HostFactsAsync(DatacenterRecord datacenter, string node, string? address,
        IReadOnlyCollection<string> pings, IReadOnlyCollection<string> pbs, AppUser user, CancellationToken ct)
    {
        var argument = NodeSshRules.HostFactsArgument(pings, pbs) ?? NodeSshRules.HostFactsArgument([], [])!;
        var before = time.GetUtcNow();
        DateTimeOffset? first = null;
        var run = await ssh.RunAsync(datacenter, node, NodeSshCommand.HostFacts, user, _ =>
        {
            first ??= time.GetUtcNow();
            return Task.CompletedTask;
        }, ct, argument.Length == 0 ? null : argument, address);
        if (!run.Success)
            return (null, null, run.Error);
        if (NodeSshRules.ParseHostFacts(run.Output) is not { } facts)
            return (null, null, F(Messages.Onboard_FactsUnreadable, node));
        return (facts, facts.Clock is { } clock ? HostRules.ClockOffset(clock, before, first ?? time.GetUtcNow()) : null, null);
    }

    /// <summary>
    ///     What another host says about itself through the API: packages, repositories, time zone, DNS, network; a refused reading is skipped.
    /// </summary>
    private sealed record MemberFacts(string Node)
    {
        public List<PveAptVersion>? Packages { get; init; }
        public IReadOnlySet<string>? Repositories { get; init; }
        public string? Timezone { get; init; }
        public JsonElement? Dns { get; init; }
        public IReadOnlyList<HostInterface>? Interfaces { get; init; }
    }

    private async Task<MemberFacts> ReadMemberAsync(ProxmoxClient reader, string node, CancellationToken ct, bool settingsOnly = false)
    {
        var path = $"nodes/{Uri.EscapeDataString(node)}";

        async Task<JsonElement?> ReadAsync(string what)
        {
            try
            {
                return await reader.GetAsync<JsonElement>($"{path}/{what}", ct: ct);
            }
            catch (ApiException ex)
            {
                logger.LogInformation("Nouvel hôte : {What} de {Node} illisible ({Message})", what, node, ex.Message);
                return null;
            }
        }

        var versions = settingsOnly ? Task.FromResult<JsonElement?>(null) : ReadAsync("apt/versions");
        var repositories = ReadAsync("apt/repositories");
        var clock = ReadAsync("time");
        var dns = ReadAsync("dns");
        var network = settingsOnly ? Task.FromResult<JsonElement?>(null) : ReadAsync("network");
        return new MemberFacts(node)
        {
            Packages = Deserialize<List<PveAptVersion>>(await versions),
            Repositories = await repositories is { } repos ? HostRules.EnabledRepositories(repos) : null,
            Timezone = await clock is { } c ? NodeParsers.Text(c, "timezone") : null,
            Dns = await dns,
            Interfaces = await network is { } net ? HostRules.Interfaces(net) : null
        };
    }

    private static T? Deserialize<T>(JsonElement? element) where T : class
    {
        if (element is not { ValueKind: JsonValueKind.Array or JsonValueKind.Object } value)
            return null;
        try
        {
            return value.Deserialize<T>(_Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Corosync addresses of the members (GET /cluster/config/join), link 0, and link 1 if the new host has one.</summary>
    private async Task<IReadOnlyList<CorosyncTarget>> CorosyncTargetsAsync(ProxmoxClient reader, string node, bool secondLink, CancellationToken ct)
    {
        try
        {
            var info = await reader.GetAsync<JsonElement>("cluster/config/join", ct: ct);
            if (!info.TryGetProperty("nodelist", out var list) || list.ValueKind != JsonValueKind.Array)
                return [];
            var targets = new List<CorosyncTarget>();
            foreach (var member in list.EnumerateArray())
            {
                if (NodeParsers.Text(member, "name") is not { } name || name == node)
                    continue;
                if (NodeParsers.Text(member, "ring0_addr") is { } ring0 && NodeSshRules.IsRouteTarget(ring0))
                    targets.Add(new CorosyncTarget(name, 0, ring0));
                if (secondLink && NodeParsers.Text(member, "ring1_addr") is { } ring1 && NodeSshRules.IsRouteTarget(ring1))
                    targets.Add(new CorosyncTarget(name, 1, ring1));
            }

            return targets;
        }
        catch (ApiException ex)
        {
            logger.LogDebug("Nouvel hôte : liens Corosync illisibles ({Message})", ex.Message);
            return [];
        }
    }

    /// <summary>Servers of the active PBS storages of the cluster (GET /storage type=pbs).</summary>
    private async Task<IReadOnlyList<string>> PbsServersAsync(ProxmoxClient reader, CancellationToken ct)
    {
        try
        {
            var configs = await reader.GetAsync<List<PveStorageConfig>>("storage", new Dictionary<string, string?> { ["type"] = "pbs" }, ct);
            return configs.Where(c => c.Disable is not 1 && c.Server is { Length: > 0 }).Select(c => c.Server!.Trim().ToLowerInvariant()).Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal).ToList();
        }
        catch (ApiException ex)
        {
            logger.LogDebug("Nouvel hôte : stockages PBS illisibles ({Message})", ex.Message);
            return [];
        }
    }

    /// <summary>root@pam has a second factor (GET /access/tfa); null if the list cannot be read.</summary>
    private async Task<bool?> RootTotpAsync(ProxmoxClient reader, CancellationToken ct)
    {
        try
        {
            return NodeOnboardingRules.RootHasTwoFactor(await reader.GetAsync<JsonElement>("access/tfa", ct: ct));
        }
        catch (ApiException ex)
        {
            logger.LogDebug("Nouvel hôte : 2FA illisible ({Message})", ex.Message);
            return null;
        }
    }
}
