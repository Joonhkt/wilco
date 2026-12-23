using System.Globalization;
using System.Text.Json;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Services;

/// <summary>
///     Health, host consistency ("new host"): package versions, repositories, clock, DNS, MTU and network names, corosync
///     links of each node, reachable PBS storages, account 2FA. Everything is read through the API (read only), in parallel on the online
///     hosts; a refused reading ends up in "Checks not done", never as an alert. Rules: <see cref="HostRules" />.
/// </summary>
internal sealed partial class HealthService
{
    /// <summary>Readings of an online host; null: unreadable API endpoint (already in "Checks not done").</summary>
    private sealed record HostFacts(string Node)
    {
        public IReadOnlyList<PveAptVersion>? Packages { get; init; }
        public IReadOnlySet<string>? Repositories { get; init; }

        /// <summary>Active subscription; null if it cannot be read (nothing is then asserted about the enterprise repository).</summary>
        public bool? Subscription { get; init; }

        /// <summary>Subscription expiry (<c>nextduedate</c>); null: no subscription or not read.</summary>
        public DateOnly? SubscriptionDue { get; init; }

        public long? ClockOffset { get; init; }
        public string? Timezone { get; init; }
        public JsonElement? Dns { get; init; }
        public IReadOnlyList<HostInterface>? Interfaces { get; init; }
    }

    /// <summary>Versions, repositories, clock, DNS and network: one reading per online host, then each rule isolated.</summary>
    private async Task CheckHostsAsync(ProxmoxClient reader, DatacenterRecord dc, IReadOnlyList<NodeSummary> nodes, AddFinding add, List<LocalText> skipped,
        CheckGuard guard, CancellationToken ct)
    {
        var facts = await Task.WhenAll(nodes.Where(n => n.Online).Select(n => ReadHostAsync(reader, dc, n.Name, skipped, ct)));

        guard.Run(() => Messages.Sante_Check_HostVersions, () =>
        {
            var packages = facts.Where(f => f.Packages is not null).ToDictionary(f => f.Node, f => f.Packages!, StringComparer.Ordinal);
            AddAll(add, () => VersionFinding(dc, HostRules.VersionGaps(packages)) is { } finding ? [finding] : []);
        });
        guard.Run(() => Messages.Sante_Check_HostRepositories, () => AddAll(add, () => RepositoryFindings(dc,
            facts.Where(f => f.Repositories is not null).ToDictionary(f => f.Node, f => (f.Repositories!, f.Subscription), StringComparer.Ordinal))));
        guard.Run(() => Messages.Sante_Check_HostSubscription, () => AddAll(add, () => SubscriptionFindings(dc,
            facts.Where(f => f.SubscriptionDue is { } due && HostRules.SubscriptionDueCounts(due, DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime), f.Repositories))
                .ToDictionary(f => f.Node, f => f.SubscriptionDue!.Value, StringComparer.Ordinal),
            DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime), (int)settings.GetInteger(HealthSettings.SubscriptionWarningDays))));
        // Offset measured by chrony, in milliseconds (SSH key, reached nodes): Ceph complains from 50 ms, well before a one-second offset.
        IReadOnlyDictionary<string, double> chrony;
        try
        {
            chrony = await tuning.ClockOffsetsAsync(dc, nodes, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogInformation("Santé de {Datacenter} : écart chrony illisible ({Message})", dc.Name, ex.Message);
            chrony = new Dictionary<string, double>(StringComparer.Ordinal);
        }

        guard.Run(() => Messages.Sante_Check_HostClock, () => AddAll(add, () => ClockFindings(dc,
            facts.Where(f => f.ClockOffset is not null).ToDictionary(f => f.Node, f => f.ClockOffset!.Value, StringComparer.Ordinal),
            facts.Where(f => f.Timezone is not null).ToDictionary(f => f.Node, f => f.Timezone!, StringComparer.Ordinal),
            (int)settings.GetInteger(HealthSettings.ClockDriftSeconds), chrony, (int)settings.GetInteger(HealthSettings.ClockCephMilliseconds))));
        guard.Run(() => Messages.Sante_Check_HostDns, () => AddAll(add, () => DnsFindings(dc,
            facts.Where(f => f.Dns is not null).ToDictionary(f => f.Node, f => f.Dns!.Value, StringComparer.Ordinal))));
        guard.Run(() => Messages.Sante_Check_HostNetwork, () => AddAll(add, () => NetworkFindings(dc,
            facts.Where(f => f.Interfaces is not null).ToDictionary(f => f.Node, f => f.Interfaces!, StringComparer.Ordinal), MaxItems)));
    }

    private async Task<HostFacts> ReadHostAsync(ProxmoxClient reader, DatacenterRecord dc, string node, List<LocalText> skipped, CancellationToken ct)
    {
        var path = $"nodes/{Uri.EscapeDataString(node)}";

        async Task<T?> ReadAsync<T>(Func<string> check, string what) where T : class
        {
            try
            {
                return await reader.GetAsync<T>($"{path}/{what}", ct: ct);
            }
            catch (ApiException ex)
            {
                lock (skipped)
                    skipped.Add(LocalText.Format(() => Messages.Hosts_Health_Skipped, dc.Name, new LocalText(check), node, ex.Text));
                return null;
            }
        }

        async Task<JsonElement?> ReadJsonAsync(Func<string> check, string what)
        {
            try
            {
                return await reader.GetAsync<JsonElement>($"{path}/{what}", ct: ct);
            }
            catch (ApiException ex)
            {
                lock (skipped)
                    skipped.Add(LocalText.Format(() => Messages.Hosts_Health_Skipped, dc.Name, new LocalText(check), node, ex.Text));
                return null;
            }
        }

        async Task<(bool? Active, DateOnly? Due)> SubscriptionAsync()
        {
            try
            {
                var subscription = NodeParsers.Subscription(await reader.GetAsync<JsonElement>($"{path}/subscription", ct: ct));
                return (subscription.Status == "active", subscription.NextDueDate);
            }
            catch (ApiException ex)
            {
                logger.LogInformation("Santé de {Datacenter} : abonnement de {Node} illisible ({Message})", dc.Name, node, ex.Message);
                return (null, null);
            }
        }

        async Task<(long? Offset, string? Timezone)> ClockAsync()
        {
            var before = time.GetUtcNow();
            var clock = await ReadJsonAsync(() => Messages.Sante_Check_HostClock, "time");
            var after = time.GetUtcNow();
            return clock is { } c && NodeParsers.Number(c, "time") is { } epoch
                ? (HostRules.ClockOffset((long)epoch, before, after), NodeParsers.Text(c, "timezone"))
                : (null, null);
        }

        var packages = ReadAsync<List<PveAptVersion>>(() => Messages.Sante_Check_HostVersions, "apt/versions");
        var repositories = ReadJsonAsync(() => Messages.Sante_Check_HostRepositories, "apt/repositories");
        var subscription = SubscriptionAsync();
        var clock = ClockAsync();
        var dns = ReadJsonAsync(() => Messages.Sante_Check_HostDns, "dns");
        var network = ReadJsonAsync(() => Messages.Sante_Check_HostNetwork, "network");
        var (offset, timezone) = await clock;
        var (subscriptionActive, subscriptionDue) = await subscription;
        return new HostFacts(node)
        {
            Packages = await packages,
            Repositories = await repositories is { } repos ? HostRules.EnabledRepositories(repos) : null,
            Subscription = subscriptionActive,
            SubscriptionDue = subscriptionDue,
            ClockOffset = offset,
            Timezone = timezone,
            Dns = await dns,
            Interfaces = await network is { } net ? HostRules.Interfaces(net) : null
        };
    }

    /// <summary>
    ///     Items of a pure core (<paramref name="build" />, called once per language, nothing but text): each added with its texts in
    ///     each language; the link, severity and object remain those of the core.
    /// </summary>
    private static void AddAll(AddFinding add, Func<IEnumerable<HealthFindingDto>> build)
    {
        foreach (var f in HealthTexts.InEachLanguage(build))
        {
            HealthFindingDto Local() => HealthTexts.InLanguage(f, HealthTexts.Current);
            add(new(f.Check!, f.Subject), f.Severity, () => Local().Category, () => Local().Title, () => Local().Detail, f.Link, () => Local().Items);
        }
    }

    private static HealthFindingDto Finding(DatacenterRecord dc, string check, string? subject, HealthSeverity severity, string category, string title,
        string detail, string link, IReadOnlyList<HealthItemDto>? items = null) => new()
    {
        Severity = severity, Check = check, Subject = subject, Category = category, Title = title, Detail = detail, DatacenterName = dc.Name,
        Link = link, Items = items ?? []
    };

    /// <summary>Hosts behind in version (one item per datacenter): each host and its late packages, to its Updates tab.</summary>
    internal static HealthFindingDto? VersionFinding(DatacenterRecord dc, IReadOnlyList<HostVersionGap> gaps)
    {
        if (gaps.Count == 0)
            return null;
        return Finding(dc, HealthCheckIds.HostVersions, null, HealthSeverity.Warning, Messages.Sante_Category_Hosts,
            gaps.Count == 1 ? Messages.Hosts_Health_VersionsOne : string.Format(CultureInfo.CurrentCulture, Messages.Hosts_Health_Versions, gaps.Count),
            Messages.Hosts_Health_VersionsDetail, AppLinks.Datacenter(dc.Id),
            gaps.Select(g => new HealthItemDto
            {
                Label = g.Node, Link = NodeLink(dc.Id, g.Node, "updates"),
                Note = Joined(g.Packages.Select(p => string.Format(CultureInfo.CurrentCulture, Messages.Hosts_Health_VersionsNote, p.Package, p.Version, p.Latest)), 3)
            }).ToList());
    }

    /// <summary>
    ///     Repositories: one item per host and per problem (no Proxmox repository, test repository, enterprise without an active subscription), to its
    ///     Updates tab; then an information if the hosts do not follow the same repositories.
    /// </summary>
    internal static IEnumerable<HealthFindingDto> RepositoryFindings(DatacenterRecord dc,
        IReadOnlyDictionary<string, (IReadOnlySet<string> Enabled, bool? Subscription)> byNode)
    {
        foreach (var (node, (enabled, subscription)) in byNode.OrderBy(n => n.Key, StringComparer.Ordinal))
        {
            foreach (var problem in HostRules.RepositoryProblems(enabled, subscription ?? true))
            {
                var (check, title, detail) = problem switch
                {
                    RepositoryProblem.NoProxmoxRepository => (HealthCheckIds.HostRepositoryNone, Messages.Hosts_Health_NoRepository, Messages.Hosts_Health_NoRepositoryDetail),
                    RepositoryProblem.TestRepository => (HealthCheckIds.HostRepositoryTest, Messages.Hosts_Health_TestRepository, Messages.Hosts_Health_TestRepositoryDetail),
                    _ => (HealthCheckIds.HostRepositoryEnterprise, Messages.Hosts_Health_EnterpriseNoSubscription, Messages.Hosts_Health_EnterpriseNoSubscriptionDetail)
                };
                yield return Finding(dc, check, node, HealthSeverity.Warning, Messages.Sante_Category_Hosts, string.Format(CultureInfo.CurrentCulture, title, node),
                    detail, NodeLink(dc.Id, node, "updates"));
            }
        }

        if (HostRules.RepositoriesDiffer(byNode.ToDictionary(n => n.Key, n => n.Value.Enabled, StringComparer.Ordinal)))
            yield return Finding(dc, HealthCheckIds.HostRepositoriesDiffer, null, HealthSeverity.Info, Messages.Sante_Category_Hosts,
                Messages.Hosts_Health_RepositoriesDiffer, Messages.Hosts_Health_RepositoriesDifferDetail, AppLinks.Datacenter(dc.Id),
                HostRules.Divergent(byNode.ToDictionary(n => n.Key, n => HostRules.Key(n.Value.Enabled), StringComparer.Ordinal)).Select(node => new HealthItemDto
                {
                    Label = node, Link = NodeLink(dc.Id, node, "updates"),
                    Note = byNode[node].Enabled.Count == 0 ? Messages.Hosts_Health_RepositoriesNone : HostRules.Handles(byNode[node].Enabled)
                }).ToList());
    }

    /// <summary>
    ///     Proxmox subscription: one item per host whose expiry falls in less than <paramref name="warningDays" /> days (warning)
    ///     or has passed (critical), to the Updates tab of the node; without an expiry read, nothing.
    /// </summary>
    internal static IEnumerable<HealthFindingDto> SubscriptionFindings(DatacenterRecord dc, IReadOnlyDictionary<string, DateOnly> dueByNode, DateOnly today,
        int warningDays)
    {
        foreach (var (node, due) in dueByNode.OrderBy(n => n.Key, StringComparer.Ordinal))
        {
            var days = HostRules.SubscriptionDaysLeft(due, today);
            if (days > warningDays)
                continue;
            var expired = days < 0;
            yield return Finding(dc, HealthCheckIds.HostSubscription, node, expired ? HealthSeverity.Critical : HealthSeverity.Warning, Messages.Sante_Category_Hosts,
                string.Format(CultureInfo.CurrentCulture, expired ? Messages.Hosts_Health_SubscriptionExpired : Messages.Hosts_Health_SubscriptionExpiring, node,
                    due.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
                string.Format(CultureInfo.CurrentCulture, Messages.Hosts_Health_SubscriptionDetail, warningDays), NodeLink(dc.Id, node, "updates"));
        }
    }

    /// <summary>Clock: one warning per host offset beyond the threshold; an information if the time zones differ.</summary>
    internal static IEnumerable<HealthFindingDto> ClockFindings(DatacenterRecord dc, IReadOnlyDictionary<string, long> offsets,
        IReadOnlyDictionary<string, string> timezones, int thresholdSeconds, IReadOnlyDictionary<string, double>? chronyMilliseconds = null, int cephThresholdMs = 50)
    {
        foreach (var (node, offset) in offsets.Where(o => HostRules.ClockDrifts(o.Value, thresholdSeconds)).OrderBy(o => o.Key, StringComparer.Ordinal))
            yield return Finding(dc, HealthCheckIds.HostClock, node, HealthSeverity.Warning, Messages.Sante_Category_Hosts,
                string.Format(CultureInfo.CurrentCulture, Messages.Hosts_Health_Clock, node, offset > 0 ? $"+{HostRules.Number(offset)}" : HostRules.Number(offset)),
                string.Format(CultureInfo.CurrentCulture, Messages.Hosts_Health_ClockDetail, thresholdSeconds), NodeLink(dc.Id, node, "services"));

        // Below the threshold in seconds but above that of Ceph: the chrony offset in milliseconds (a node already reported above is not duplicated).
        foreach (var (node, ms) in (chronyMilliseconds ?? new Dictionary<string, double>()).Where(c => ChronyRules.ExceedsCeph(c.Value, cephThresholdMs)
                     && !(offsets.TryGetValue(c.Key, out var seconds) && HostRules.ClockDrifts(seconds, thresholdSeconds))).OrderBy(c => c.Key, StringComparer.Ordinal))
            yield return Finding(dc, HealthCheckIds.HostClock, node, HealthSeverity.Warning, Messages.Sante_Category_Hosts,
                string.Format(CultureInfo.CurrentCulture, Messages.Hosts_Health_ClockMs, node, (ms > 0 ? "+" : "") + ms.ToString("0.#", CultureInfo.CurrentCulture)),
                string.Format(CultureInfo.CurrentCulture, Messages.Hosts_Health_ClockMsDetail, cephThresholdMs), NodeLink(dc.Id, node, "services"));

        if (HostRules.TimezonesDiffer(timezones))
            yield return Finding(dc, HealthCheckIds.HostTimezones, null, HealthSeverity.Info, Messages.Sante_Category_Hosts,
                Messages.Hosts_Health_TimezonesDiffer, Messages.Hosts_Health_TimezonesDifferDetail, AppLinks.Datacenter(dc.Id),
                timezones.OrderBy(t => t.Key, StringComparer.Ordinal).Select(t => new HealthItemDto { Label = t.Key, Link = NodeLink(dc.Id, t.Key), Note = t.Value })
                    .ToList());
    }

    /// <summary>DNS: one warning per host without a server; an information if servers or search domain differ.</summary>
    internal static IEnumerable<HealthFindingDto> DnsFindings(DatacenterRecord dc, IReadOnlyDictionary<string, JsonElement> dnsByNode)
    {
        foreach (var node in dnsByNode.Where(d => HostRules.DnsServers(d.Value).Count == 0).Select(d => d.Key).Order(StringComparer.Ordinal))
            yield return Finding(dc, HealthCheckIds.HostDns, node, HealthSeverity.Warning, Messages.Sante_Category_Hosts,
                string.Format(CultureInfo.CurrentCulture, Messages.Hosts_Health_NoDns, node), Messages.Hosts_Health_NoDnsDetail, NodeLink(dc.Id, node, "network"));

        var keys = dnsByNode.ToDictionary(d => d.Key, d => HostRules.DnsKey(d.Value), StringComparer.Ordinal);
        if (HostRules.DnsDiffer(keys))
            yield return Finding(dc, HealthCheckIds.HostDnsDiffer, null, HealthSeverity.Info, Messages.Sante_Category_Hosts,
                Messages.Hosts_Health_DnsDiffer, Messages.Hosts_Health_DnsDifferDetail, AppLinks.Datacenter(dc.Id),
                HostRules.Divergent(keys).Select(node => new HealthItemDto { Label = node, Link = NodeLink(dc.Id, node, "network"), Note = keys[node] }).ToList());
    }

    /// <summary>
    ///     Network: one item per bridge whose MTU differs from host to host, one per bridge with a port of smaller MTU, and one item for the
    ///     datacenter if names are missing or if the ports differ from one host to another (each host and what it is missing).
    /// </summary>
    internal static IEnumerable<HealthFindingDto> NetworkFindings(DatacenterRecord dc, IReadOnlyDictionary<string, IReadOnlyList<HostInterface>> interfacesByNode,
        int maxItems)
    {
        foreach (var mismatch in HostRules.BridgeMtuMismatches(interfacesByNode))
            yield return Finding(dc, HealthCheckIds.BridgeMtu, mismatch.Bridge, HealthSeverity.Warning, Messages.Sante_Category_Hosts,
                string.Format(CultureInfo.CurrentCulture, Messages.Hosts_Health_BridgeMtu, mismatch.Bridge), Messages.Hosts_Health_BridgeMtuDetail,
                AppLinks.Datacenter(dc.Id),
                mismatch.NodesByMtu.SelectMany(m => m.Value.Select(node => new HealthItemDto
                {
                    Label = node, Link = NodeLink(dc.Id, node, "network"),
                    Note = string.Format(CultureInfo.CurrentCulture, Messages.Hosts_Health_BridgeMtuNote, HostRules.Number(m.Key))
                })).OrderBy(i => i.Label, StringComparer.Ordinal).Take(maxItems).ToList());

        foreach (var (node, interfaces) in interfacesByNode.OrderBy(n => n.Key, StringComparer.Ordinal))
        {
            foreach (var gap in HostRules.PortMtuGaps(interfaces))
                yield return Finding(dc, HealthCheckIds.PortMtu, $"{node}/{gap.Bridge}/{gap.Port}", HealthSeverity.Warning, Messages.Sante_Category_Hosts,
                    string.Format(CultureInfo.CurrentCulture, Messages.Hosts_Health_PortMtu, node, gap.Bridge, HostRules.Number(gap.BridgeMtu), gap.Port,
                        HostRules.Number(gap.PortMtu)),
                    Messages.Hosts_Health_PortMtuDetail, NodeLink(dc.Id, node, "network"));
        }

        var names = HostRules.InterfaceGaps(interfacesByNode);
        if (names.Count > 0)
            yield return Finding(dc, HealthCheckIds.InterfaceNames, null, HealthSeverity.Warning, Messages.Sante_Category_Hosts,
                string.Format(CultureInfo.CurrentCulture, Messages.Hosts_Health_InterfacesKind,
                    names.Count == 1 ? Messages.Hosts_Health_InterfacesOne : string.Format(CultureInfo.CurrentCulture, Messages.Hosts_Health_Interfaces, names.Count),
                    HostRules.InterfaceGapKind(names, interfacesByNode) switch
                    {
                        NameGapKind.Cards => Messages.Hosts_Health_Interfaces_Cards,
                        NameGapKind.Both => Messages.Hosts_Health_Interfaces_Both,
                        _ => Messages.Hosts_Health_Interfaces_Bridges
                    }),
                Messages.Hosts_Health_InterfacesDetail, AppLinks.Datacenter(dc.Id),
                names.Take(maxItems).Select(g => new HealthItemDto
                {
                    Label = g.Node, Link = NodeLink(dc.Id, g.Node, "network"),
                    Note = string.Join(" · ", (g.Missing.Count > 0
                            ? [string.Format(CultureInfo.CurrentCulture, Messages.Hosts_Health_InterfacesMissing, string.Join(", ", g.Missing))]
                            : Array.Empty<string>())
                        .Concat(g.Ports.Select(p => string.Format(CultureInfo.CurrentCulture, Messages.Hosts_Health_InterfacesPorts, Ports(p.Ports), p.Interface,
                            Ports(p.Usual)))))
                }).ToList());
    }

    private static string Ports(IReadOnlyList<string> ports) => ports.Count == 0 ? "—" : string.Join(" ", ports);

    /// <summary>Corosync: one warning per node and per link declared but cut towards an online peer, to the node's Network tab.</summary>
    internal static IEnumerable<HealthFindingDto> CorosyncLinkDownFindings(DatacenterRecord dc, IReadOnlyDictionary<string, string> outputs,
        IReadOnlyDictionary<int, string> names, IReadOnlySet<string> online) =>
        CorosyncRules.DownLinks(outputs, names, online).Select(d => Finding(dc, HealthCheckIds.CorosyncLinkDown, $"{d.Node}/{d.Link}", HealthSeverity.Warning,
            Messages.Sante_Category_Datacenter,
            string.Format(CultureInfo.CurrentCulture, Messages.Hosts_Health_CorosyncLinkDown, d.Node, d.Link),
            string.Format(CultureInfo.CurrentCulture, Messages.Hosts_Health_CorosyncLinkDownDetail, ObjectList.Block(d.Peers)), NodeLink(dc.Id, d.Node, "network")));

    /// <summary>Corosync: one warning per node that lacks a link the others declare.</summary>
    internal static IEnumerable<HealthFindingDto> CorosyncMissingLinkFindings(DatacenterRecord dc, JsonElement corosyncNodes) =>
        CorosyncRules.MissingLinks(corosyncNodes).Select(m => Finding(dc, HealthCheckIds.CorosyncMissingLink, m.Node, HealthSeverity.Warning,
            Messages.Sante_Category_Datacenter,
            string.Format(CultureInfo.CurrentCulture, Messages.Hosts_Health_CorosyncMissingLink, m.Node, string.Join(", ", m.Links)),
            Messages.Hosts_Health_CorosyncMissingLinkDetail, NodeLink(dc.Id, m.Node, "network")));

    /// <summary>PBS storages and shared storages (CIFS, NFS, etc.) inactive on online hosts: one warning per storage, its hosts as badges.</summary>
    private async Task CheckPbsStoragesAsync(ProxmoxClient reader, DatacenterRecord dc, IReadOnlyList<NodeSummary> nodes, IReadOnlyList<StorageSummary> storages,
        AddFinding add, CancellationToken ct)
    {
        if (!storages.Any(s => s is { Active: false } && (s.Type == "pbs" || s.Shared)))
            return;
        IReadOnlySet<string> disabled;
        try
        {
            var configs = await reader.GetAsync<List<PveStorageConfig>>("storage", ct: ct);
            disabled = configs.Where(c => c.Disable is 1).Select(c => c.Storage).ToHashSet(StringComparer.Ordinal);
        }
        catch (ApiException ex)
        {
            // Unreadable configuration (Datastore.Audit on /storage): a disabled storage does not show as active, the alert stays correct.
            logger.LogInformation("Santé de {Datacenter} : configuration des stockages illisible ({Message})", dc.Name, ex.Message);
            disabled = new HashSet<string>(StringComparer.Ordinal);
        }

        AddAll(add, () => PbsStorageFindings(dc, HostRules.InactivePbsStorages(storages, nodes, disabled)));
        AddAll(add, () => SharedStorageFindings(dc, HostRules.InactiveSharedStorages(storages, nodes, disabled)));
    }

    internal static IEnumerable<HealthFindingDto> SharedStorageFindings(DatacenterRecord dc, IReadOnlyList<(string Storage, IReadOnlyList<string> Nodes)> inactive) =>
        inactive.Select(s => Finding(dc, HealthCheckIds.SharedStorageInactive, s.Storage, HealthSeverity.Warning, Messages.Sante_Category_Storage,
            string.Format(CultureInfo.CurrentCulture, Messages.Hosts_Health_SharedStorage, s.Storage), Messages.Hosts_Health_SharedStorageDetail,
            AppLinks.Datacenter(dc.Id),
            s.Nodes.Select(n => new HealthItemDto { Label = n, Link = NodeLink(dc.Id, n, "storage"), Note = Messages.Hosts_Health_PbsStorageNote }).ToList()));

    internal static IEnumerable<HealthFindingDto> PbsStorageFindings(DatacenterRecord dc, IReadOnlyList<(string Storage, IReadOnlyList<string> Nodes)> inactive) =>
        inactive.Select(s => Finding(dc, HealthCheckIds.PbsStorageInactive, s.Storage, HealthSeverity.Warning, Messages.Sante_Category_Storage,
            string.Format(CultureInfo.CurrentCulture, Messages.Hosts_Health_PbsStorage, s.Storage), Messages.Hosts_Health_PbsStorageDetail,
            AppLinks.Datacenter(dc.Id),
            s.Nodes.Select(n => new HealthItemDto { Label = n, Link = NodeLink(dc.Id, n, "storage"), Note = Messages.Hosts_Health_PbsStorageNote }).ToList()));

    /// <summary>
    ///     2FA of the Proxmox accounts: full list only if the token has Sys.Audit or User.Modify on /access/groups (otherwise Proxmox only
    ///     returns the token's account); unreadable rights or lists: "Checks not done".
    /// </summary>
    private async Task CheckTwoFactorAsync(ProxmoxClient reader, DatacenterRecord dc, AddFinding add, List<LocalText> skipped, CancellationToken ct)
    {
        try
        {
            var privileges = await TokenPrivileges.ReadAsync(reader, HostRules.TwoFactorPath, ct);
            if (!HostRules.TwoFactorPrivileges.Any(privileges.Contains))
            {
                skipped.Add(LocalText.Format(() => Messages.Hosts_Health_SkippedTwoFactor, dc.Name, new LocalText(() => Messages.Hosts_Health_TwoFactorRights)));
                return;
            }

            var users = reader.GetAsync<JsonElement>("access/users", ct: ct);
            var tfa = reader.GetAsync<JsonElement>("access/tfa", ct: ct);
            var domains = reader.GetAsync<JsonElement>("access/domains", ct: ct);
            var missing = HostRules.UsersWithoutTwoFactor(await users, await tfa, await domains, HostRules.TokenUser(dc.TokenId), time.GetUtcNow());
            var max = MaxItems;
            AddAll(add, () => TwoFactorFinding(dc, missing, max) is { } finding ? [finding] : []);
        }
        catch (ApiException ex)
        {
            skipped.Add(LocalText.Format(() => Messages.Hosts_Health_SkippedTwoFactor, dc.Name, ex.Text));
        }
    }

    internal static HealthFindingDto? TwoFactorFinding(DatacenterRecord dc, IReadOnlyList<string> users, int maxItems) =>
        users.Count == 0
            ? null
            : Finding(dc, HealthCheckIds.TwoFactor, null, HealthSeverity.Warning, Messages.Sante_Category_Security,
                users.Count == 1 ? Messages.Hosts_Health_TwoFactorOne : string.Format(CultureInfo.CurrentCulture, Messages.Hosts_Health_TwoFactor, users.Count),
                Messages.Hosts_Health_TwoFactorDetail, AppLinks.Datacenter(dc.Id),
                users.Take(maxItems).Select(u => new HealthItemDto
                {
                    Label = u, Note = string.Format(CultureInfo.CurrentCulture, Messages.Hosts_Health_TwoFactorNote, HostRules.Realm(u))
                }).ToList());

    /// <summary>The first <paramref name="visible" /> texts separated by "·", then "+N" for the rest.</summary>
    private static string Joined(IEnumerable<string> parts, int visible)
    {
        var list = parts.ToList();
        var shown = string.Join(" · ", list.Take(visible));
        return list.Count > visible ? $"{shown} · {string.Format(CultureInfo.CurrentCulture, Messages.Hosts_Health_More, list.Count - visible)}" : shown;
    }
}
