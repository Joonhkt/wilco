using System.Globalization;
using System.Text.Json;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using static Entities.Localization.Text;

namespace Wilco.Api.Proxmox;

/// <summary>Corosync address of a cluster member, per link (0, 1).</summary>
internal sealed record CorosyncTarget(string Member, int Link, string Address);

/// <summary>
///     What the Checks step of "Add a node" reads: the new host through the SSH key ("host-facts", already read in comparable forms)
///     and the other hosts through the API (read-only), like host health (<see cref="HostRules" />).
/// </summary>
internal sealed record OnboardingSurvey
{
    public required string Node { get; init; }
    public required string Address { get; init; }
    public string? Link1 { get; init; }

    public IReadOnlyList<PveAptVersion>? HostPackages { get; init; }
    public IReadOnlySet<string>? HostRepositories { get; init; }
    public bool? HostSubscription { get; init; }
    public long? ClockOffset { get; init; }
    public string? HostTimezone { get; init; }
    public bool HostNtp { get; init; }
    public JsonElement? HostDns { get; init; }
    public IReadOnlyList<HostInterface>? HostInterfaces { get; init; }
    public IReadOnlyDictionary<string, double?> Pings { get; init; } = new Dictionary<string, double?>();
    public IReadOnlyDictionary<string, bool> PbsReach { get; init; } = new Dictionary<string, bool>();

    public IReadOnlyDictionary<string, IReadOnlyList<PveAptVersion>> MemberPackages { get; init; } = new Dictionary<string, IReadOnlyList<PveAptVersion>>();
    public IReadOnlyDictionary<string, IReadOnlySet<string>> MemberRepositories { get; init; } = new Dictionary<string, IReadOnlySet<string>>();
    public IReadOnlyDictionary<string, string> MemberTimezones { get; init; } = new Dictionary<string, string>();
    public IReadOnlyDictionary<string, JsonElement> MemberDns { get; init; } = new Dictionary<string, JsonElement>();
    public IReadOnlyDictionary<string, IReadOnlyList<HostInterface>> MemberInterfaces { get; init; } = new Dictionary<string, IReadOnlyList<HostInterface>>();

    /// <summary>NTP servers of the model host (or those of the "hotes.nouveau.ntp" setting).</summary>
    public IReadOnlyList<string> NtpServers { get; init; } = [];

    /// <summary>DNS of the "hotes.nouveau.dns" setting ("domain,server,server"), proposed when no node has DNS to copy; empty: none.</summary>
    public string DefaultDns { get; init; } = "";

    public IReadOnlyList<CorosyncTarget> Corosync { get; init; } = [];
    public IReadOnlyList<string> PbsServers { get; init; } = [];

    /// <summary>root@pam has a second factor; null: unreadable (token rights).</summary>
    public bool? RootTwoFactor { get; init; }

    public int ClockThresholdSeconds { get; init; } = 5;
}

/// <summary>A check and, if it is to be fixed through the SSH key, the command that fixes it.</summary>
internal sealed record OnboardingCheck(NodeCheckDto Check, NodeSshCommand? Command = null, string? Argument = null);

/// <summary>
///     Checks of the new host (pure core, tested), in the order of the screen: versions, repositories, clock, DNS, network cards, MTU,
///     Corosync, PBS, root 2FA. Each difference found says what "Fix" changes and the SSH key command that does it (like the
///     other hosts); what is set at a later step (network, cluster) is "later". Comparison rules: <see cref="HostRules" />.
/// </summary>
internal static class NodeOnboardingRules
{
    public const string Versions = "versions";
    public const string Repos = "repos";
    public const string Clock = "clock";
    public const string Dns = "dns";
    public const string Nics = "nics";
    public const string Mtu = "mtu";
    public const string Corosync = "corosync";
    public const string Pbs = "pbs";
    public const string TwoFactor = "tfa";

    public static IReadOnlyList<OnboardingCheck> Checks(OnboardingSurvey survey)
    {
        ArgumentNullException.ThrowIfNull(survey);
        return [VersionCheck(survey), RepositoryCheck(survey), ClockCheck(survey), DnsCheck(survey), NicCheck(survey), MtuCheck(survey), CorosyncCheck(survey),
            PbsCheck(survey), TwoFactorCheck(survey)];
    }

    private static OnboardingCheck Ok(string code, string label, string message) =>
        new(new NodeCheckDto { Code = code, Label = label, State = NodeCheckState.Ok, Message = message });

    private static OnboardingCheck Later(string code, string label, string message) =>
        new(new NodeCheckDto { Code = code, Label = label, State = NodeCheckState.Later, Message = message });

    private static OnboardingCheck Fix(string code, string label, string message, string change, NodeSshCommand command, string? argument,
        bool reboots = false, bool job = false) =>
        new(new NodeCheckDto { Code = code, Label = label, State = NodeCheckState.Fix, Message = message, Change = change, Reboots = reboots, Job = job },
            command, argument);

    /// <summary>Most frequent value (on a tie: the smallest), null without a value.</summary>
    internal static T? MostCommon<T>(IEnumerable<T> values, Func<T, string> key) where T : class =>
        values.GroupBy(key, StringComparer.Ordinal).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal).FirstOrDefault()?.First();

    // ------------------------------------------------------------------ versions

    private static OnboardingCheck VersionCheck(OnboardingSurvey s)
    {
        var label = Messages.Onboard_Check_Versions;
        if (s.HostPackages is not { } packages)
            return Later(Versions, label, Messages.Onboard_Unread);
        var all = new Dictionary<string, IReadOnlyList<PveAptVersion>>(s.MemberPackages, StringComparer.Ordinal) { [s.Node] = packages };
        var manager = packages.FirstOrDefault(p => p.Package == "pve-manager") is { } pve ? HostRules.Installed(pve) ?? "?" : "?";
        if (HostRules.VersionGaps(all).FirstOrDefault(g => g.Node == s.Node) is not { } gap)
            return Ok(Versions, label, F(Messages.Onboard_VersionsOk, manager));
        var first = gap.Packages.FirstOrDefault(p => p.Package == "pve-manager") ?? gap.Packages[0];
        return Fix(Versions, label, F(Messages.Onboard_VersionsBehind, gap.Packages.Count, $"{first.Package} {first.Version} → {first.Latest}"),
            F(Messages.Onboard_VersionsChange, gap.Packages.Count), NodeSshCommand.Upgrade, null, job: true);
    }

    // ------------------------------------------------------------------ repositories

    private static OnboardingCheck RepositoryCheck(OnboardingSurvey s)
    {
        var label = Messages.Onboard_Check_Repos;
        if (s.HostRepositories is not { } enabled)
            return Later(Repos, label, Messages.Onboard_Unread);
        var reference = MostCommon(s.MemberRepositories.Values, HostRules.Handles);
        if (reference is null || reference.SetEquals(enabled))
            return Ok(Repos, label, F(Messages.Onboard_ReposOk, enabled.Count == 0 ? Messages.Hosts_Health_RepositoriesNone : HostRules.Handles(enabled)));
        if (s.HostSubscription is false && HostRules.RepositoryProblems(reference, subscriptionActive: false).Contains(RepositoryProblem.EnterpriseWithoutSubscription))
            return Later(Repos, label, Messages.Onboard_ReposSubscription);
        var current = enabled.Count == 0 ? Messages.Hosts_Health_RepositoriesNone : HostRules.Handles(enabled);
        return NodeSshRules.ReposArgument([.. reference.Order(StringComparer.Ordinal)]) is { } argument
            ? Fix(Repos, label, F(Messages.Onboard_ReposDiffer, current, HostRules.Handles(reference)), F(Messages.Onboard_ReposChange, HostRules.Handles(reference)),
                NodeSshCommand.Repos, argument)
            : Later(Repos, label, F(Messages.Onboard_ReposDiffer, current, HostRules.Handles(reference)));
    }

    // ------------------------------------------------------------------ horloge

    private static OnboardingCheck ClockCheck(OnboardingSurvey s)
    {
        var label = Messages.Onboard_Check_Clock;
        var timezone = MostCommon(s.MemberTimezones.Values, t => t);
        var otherZone = timezone is not null && s.HostTimezone is not null && s.HostTimezone != timezone;
        var drift = s.ClockOffset is { } o && HostRules.ClockDrifts(o, s.ClockThresholdSeconds);
        if (s.HostNtp && !drift && !otherZone)
            // The difference read is displayed as a reading: "on time (offset 0 s), NTP active".
            return Ok(Clock, label, s.ClockOffset is { } gap ? F(Messages.Onboard_ClockOkOffset, HostRules.Number(gap)) : Messages.Onboard_ClockOk);

        var reasons = new List<string>();
        if (!s.HostNtp)
            reasons.Add(Messages.Onboard_ClockNoNtp);
        if (otherZone)
            reasons.Add(F(Messages.Onboard_ClockZone, s.HostTimezone, timezone));
        var message = string.Join(", ", reasons);
        if (s.ClockOffset is { } offset && offset != 0)
        {
            var shift = F(Messages.Onboard_ClockOffset, offset > 0 ? $"+{HostRules.Number(offset)}" : HostRules.Number(offset));
            message = reasons.Count == 0 ? shift : Entities.Localization.Text.T("{0} : {1}", shift, message);
        }

        var servers = string.Join(", ", s.NtpServers);
        return NodeSshRules.NtpArgument(otherZone ? timezone : null, s.NtpServers) is { } argument
            ? Fix(Clock, label, message, otherZone ? F(Messages.Onboard_ClockChangeZone, servers, timezone) : F(Messages.Onboard_ClockChange, servers),
                NodeSshCommand.Ntp, argument)
            : Later(Clock, label, message);
    }

    // ------------------------------------------------------------------ DNS

    /// <summary>"domain,server[,server[,server]]" of the setting: the argument of "dns" and the text shown; null if empty or refused by the script.</summary>
    internal static (string Argument, string Display)? DefaultDnsOf(string? setting)
    {
        var parts = (setting ?? "").Split([',', ' ', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return parts.Length >= 2 && NodeSshRules.DnsArgument(parts[0], parts[1..]) is { } argument ? (argument, string.Join(", ", parts[1..])) : null;
    }

    private static OnboardingCheck DnsCheck(OnboardingSurvey s)
    {
        var label = Messages.Onboard_Check_Dns;
        if (s.HostDns is not { } dns)
            return Later(Dns, label, Messages.Onboard_Unread);
        var reference = s.MemberDns.Values.GroupBy(HostRules.DnsKey, StringComparer.Ordinal).OrderByDescending(g => g.Count())
            .ThenBy(g => g.Key, StringComparer.Ordinal).Select(g => (JsonElement?)g.First()).FirstOrDefault();
        // Neither this host nor the others have a DNS server: nothing to copy, the value from the Settings serves as the reference.
        if (HostRules.DnsServers(dns).Count == 0 && (reference is not { } known || HostRules.DnsServers(known).Count == 0)
            && DefaultDnsOf(s.DefaultDns) is { } fallback)
            return Fix(Dns, label, Messages.Onboard_DnsNone, F(Messages.Onboard_DnsChange, fallback.Display), NodeSshCommand.Dns, fallback.Argument);
        if (reference is not { } wanted || HostRules.DnsKey(wanted) == HostRules.DnsKey(dns))
            return Ok(Dns, label, F(Messages.Onboard_DnsOk, HostRules.DnsServers(dns) is { Count: > 0 } servers ? string.Join(", ", servers) : "—"));
        var message = F(Messages.Onboard_DnsDiffer, HostRules.DnsKey(dns));
        return NodeSshRules.DnsArgument(NodeParsers.Text(wanted, "search")?.Trim(), HostRules.DnsServers(wanted).ToList()) is { } argument
            ? Fix(Dns, label, message, F(Messages.Onboard_DnsChange, HostRules.DnsKey(wanted)), NodeSshCommand.Dns, argument)
            : Later(Dns, label, message);
    }

    // ------------------------------------------------------------------ network cards

    /// <summary>
    ///     Cards to rename: the cards of the new host that carry none of the card names of the other hosts, in order, take the names
    ///     it lacks (<paramref name="missing" />: cards serving as a port of a bridge or bond), in order.
    /// </summary>
    private static IReadOnlyList<(string Old, string New)> NicRenames(IReadOnlyList<HostInterface> host, HashSet<string> memberCards, List<string> missing)
    {
        var free = host.Where(i => i.Type == "eth" && !memberCards.Contains(i.Name)).Select(i => i.Name).Order(StringComparer.Ordinal).ToList();
        return free.Count < missing.Count ? [] : missing.Select((name, i) => (free[i], name)).ToList();
    }

    private static OnboardingCheck NicCheck(OnboardingSurvey s)
    {
        var label = Messages.Onboard_Check_Nics;
        if (s.HostInterfaces is not { } host)
            return Later(Nics, label, Messages.Onboard_Unread);
        var memberCards = s.MemberInterfaces.Values.SelectMany(l => l.Where(i => i.Type == "eth").Select(i => i.Name)).ToHashSet(StringComparer.Ordinal);
        var all = new Dictionary<string, IReadOnlyList<HostInterface>>(s.MemberInterfaces, StringComparer.Ordinal) { [s.Node] = host };
        var missing = HostRules.InterfaceGaps(all).FirstOrDefault(g => g.Node == s.Node)?.Missing.Where(memberCards.Contains).ToList() ?? [];
        if (missing.Count == 0)
            return Ok(Nics, label, Messages.Onboard_NicsOk);
        var renames = NicRenames(host, memberCards, missing);
        if (NodeSshRules.NicNamesArgument(renames) is not { } argument)
            return Later(Nics, label, F(Messages.Onboard_NicsMissing, ObjectList.Block(missing)));
        return Fix(Nics, label, F(Messages.Onboard_NicsDiffer, renames[0].Old, renames[0].New),
            F(Messages.Onboard_NicsChange, ObjectList.Block(renames.Select(r => $"{r.Old} → {r.New}"))), NodeSshCommand.NicNames, argument, reboots: true);
    }

    // ------------------------------------------------------------------ MTU

    private static OnboardingCheck MtuCheck(OnboardingSurvey s)
    {
        var label = Messages.Onboard_Check_Mtu;
        if (s.HostInterfaces is not { } host)
            return Later(Mtu, label, Messages.Onboard_Unread);
        var jumbo = s.MemberInterfaces.Values.SelectMany(l => l).Where(i => i.Type is "bridge" or "OVSBridge" && i.Mtu > HostRules.DefaultMtu)
            .GroupBy(i => i.Name, StringComparer.Ordinal).Select(g => (Bridge: g.Key, Mtu: g.Max(i => i.Mtu))).OrderBy(b => b.Bridge, StringComparer.Ordinal).ToList();
        var byName = host.GroupBy(i => i.Name, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var tooSmall = jumbo.Where(b => !byName.TryGetValue(b.Bridge, out var mine) || mine.Mtu < b.Mtu).ToList();
        if (tooSmall.Count > 0 || HostRules.PortMtuGaps(host).Count > 0)
            return Later(Mtu, label, F(Messages.Onboard_MtuLater, HostRules.Number(tooSmall.Count > 0 ? tooSmall[0].Mtu : jumbo.Count > 0 ? jumbo[0].Mtu : HostRules.DefaultMtu)));
        return jumbo.Count == 0
            ? Ok(Mtu, label, F(Messages.Onboard_MtuDefault, HostRules.Number(HostRules.DefaultMtu)))
            : Ok(Mtu, label, F(Messages.Onboard_MtuOk, HostRules.Number(jumbo[0].Mtu), jumbo[0].Bridge));
    }

    // ------------------------------------------------------------------ Corosync

    private static OnboardingCheck CorosyncCheck(OnboardingSurvey s)
    {
        var label = Messages.Onboard_Check_Corosync;
        if (s.Corosync.Count == 0)
            return Ok(Corosync, label, Messages.Onboard_CorosyncNone);
        var unreachable = s.Corosync.Where(t => s.Pings.GetValueOrDefault(t.Address) is null).OrderBy(t => t.Link).ThenBy(t => t.Member, StringComparer.Ordinal).ToList();
        if (unreachable.Count > 0)
            return Later(Corosync, label, F(Messages.Onboard_CorosyncLater, unreachable[0].Member, unreachable[0].Link, unreachable[0].Address));
        var links = s.Corosync.Select(t => t.Link).Distinct().Count();
        var latency = s.Corosync.Max(t => s.Pings[t.Address]!.Value);
        return Ok(Corosync, label, F(links == 1 ? Messages.Onboard_CorosyncOkOne : Messages.Onboard_CorosyncOk, links, latency.ToString("0.0", CultureInfo.CurrentCulture)));
    }

    // ------------------------------------------------------------------ PBS

    private static OnboardingCheck PbsCheck(OnboardingSurvey s)
    {
        var label = Messages.Onboard_Check_Pbs;
        if (s.PbsServers.Count == 0)
            return Ok(Pbs, label, Messages.Onboard_PbsNone);
        var down = s.PbsServers.Where(p => !s.PbsReach.GetValueOrDefault(p)).ToList();
        return down.Count == 0
            ? Ok(Pbs, label, F(Messages.Onboard_PbsOk, ObjectList.Block(s.PbsServers)))
            : Later(Pbs, label, F(Messages.Onboard_PbsLater, ObjectList.Block(down)));
    }

    // ------------------------------------------------------------------ 2FA

    private static OnboardingCheck TwoFactorCheck(OnboardingSurvey s) => s.RootTwoFactor switch
    {
        true => Ok(TwoFactor, Messages.Onboard_Check_TwoFactor, Messages.Onboard_TwoFactorOk),
        false => Later(TwoFactor, Messages.Onboard_Check_TwoFactor, Messages.Onboard_TwoFactorLater),
        null => Later(TwoFactor, Messages.Onboard_Check_TwoFactor, Messages.Onboard_TwoFactorUnread)
    };

    /// <summary>root@pam has an active second factor (GET /access/tfa: TOTP, WebAuthn, Yubico, U2F; recovery codes alone do not count).</summary>
    public static bool RootHasTwoFactor(JsonElement tfa) =>
        PveJson.Objects(tfa).Any(u => NodeParsers.Text(u, "userid") == "root@pam" && HostRules.HasActiveFactor(u));
}
