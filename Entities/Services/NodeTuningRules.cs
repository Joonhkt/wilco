using System.Globalization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     Node optimizations through the maintenance SSH key (pure core, tested): reading of the script's response to "facts", wanted
///     CPU governor and drift, labels of the subscription banner.
/// </summary>
public static class NodeTuningRules
{
    /// <summary>Governor advised for a VM host: maximum frequency at all times, lowest latency.</summary>
    public const string Performance = "performance";

    /// <summary>Governors known to the Linux kernel, in the order offered when the node provides them all.</summary>
    public static IReadOnlyList<string> KnownGovernors { get; } = [Performance, "schedutil", "ondemand", "conservative", "powersave", "userspace"];

    /// <summary>
    ///     Response of the script to "facts" ("key=value" lines); null if it is not one (no readable "version=" line: script too old,
    ///     other program). An empty value (governor of a machine without cpufreq) gives null; an unknown line is ignored.
    /// </summary>
    public static NodeFacts? ParseFacts(string output)
    {
        ArgumentNullException.ThrowIfNull(output);
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in output.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var equal = line.IndexOf('=', StringComparison.Ordinal);
            if (equal > 0)
                values.TryAdd(line[..equal], line[(equal + 1)..].Trim());
        }

        // Old integer or wilco version; unreadable: older than everything, never "newer".
        if (!values.TryGetValue("version", out var text) || NodeScriptVersion.Parse(text) is not { } version)
            return null;
        string? Value(string key) => values.TryGetValue(key, out var value) && value.Length > 0 ? value : null;
        return new NodeFacts
        {
            Version = version,
            Node = Value("node") ?? "",
            Product = Value("product") ?? "",
            Governor = Value("governor"),
            Governors = (Value("governors") ?? "").Split(' ', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries),
            BootGovernor = Value("governor-boot"),
            Nag = Value("nag") switch
            {
                "removed" => SubscriptionNagState.Removed,
                "present" => SubscriptionNagState.Present,
                _ => SubscriptionNagState.Unknown
            },
            NetworkReturn = Value("net-back")?.Split(' ') switch
            {
                ["held", .., "timer"] => NodeNetworkReturn.Waiting,
                ["held", .., "alone"] => NodeNetworkReturn.Alone,
                ["held", .., "trying"] => NodeNetworkReturn.Trying,
                ["held", .., "stuck"] => NodeNetworkReturn.Stuck,
                ["back", ..] => NodeNetworkReturn.Back,
                _ => NodeNetworkReturn.None
            },
            ReposPending = Value("repos") == "pending"
        };
    }

    /// <summary>Governor wanted for a node: the one chosen for it, otherwise that of the parameter (performance by default).</summary>
    public static string Wanted(string? chosen, string? fallback) =>
        !string.IsNullOrWhiteSpace(chosen) ? chosen : string.IsNullOrWhiteSpace(fallback) ? Performance : fallback;

    /// <summary>The node exposes an adjustable governor (cpufreq present, at least one governor offered).</summary>
    public static bool Tunable(NodeFacts? facts) => facts is { Governor.Length: > 0, Governors.Count: > 0 };

    /// <summary>
    ///     The governor in place is not the one wanted for the node. A node without cpufreq, or that does not offer the wanted governor
    ///     (intel_pstate driver without "schedutil", for example), has no drift: nothing could be applied to it.
    /// </summary>
    public static bool Deviates(NodeFacts? facts, string wanted) =>
        Tunable(facts) && facts!.Governors.Contains(wanted, StringComparer.Ordinal) && !string.Equals(facts.Governor, wanted, StringComparison.Ordinal);

    /// <summary>
    ///     Why a node has drifted, read from the state of the service the script installs ("governor-boot"): script behind (it cannot
    ///     keep everything), no service, service of another profile, or correct service but not applied (node rebooted, or set by hand
    ///     since).
    /// </summary>
    public static GovernorCause CauseOf(NodeFacts facts, string wanted)
    {
        ArgumentNullException.ThrowIfNull(facts);
        if (NodeSshScriptRules.Late(NodeSshRules.ScriptState(facts.Version)))
            return GovernorCause.OldScript;
        if (string.IsNullOrEmpty(facts.BootGovernor))
            return GovernorCause.NoService;
        return string.Equals(facts.BootGovernor, wanted, StringComparison.Ordinal) ? GovernorCause.NotApplied : GovernorCause.OtherProfile;
    }

    /// <summary>Governors to offer for a node, in the known order (performance first), then those only the kernel knows.</summary>
    public static IReadOnlyList<string> Choices(NodeFacts? facts) =>
        facts is null
            ? []
            : KnownGovernors.Where(g => facts.Governors.Contains(g, StringComparer.Ordinal))
                .Concat(facts.Governors.Where(g => !KnownGovernors.Contains(g, StringComparer.Ordinal)))
                .ToList();

    /// <summary>Why this governor cannot be set on this node, null if it can.</summary>
    public static string? Refusal(NodeFacts? facts, string governor, string node)
    {
        if (!Tunable(facts))
            return string.Format(CultureInfo.CurrentCulture, Messages.NodeTuning_NotTunable, node);
        return facts!.Governors.Contains(governor, StringComparer.Ordinal)
            ? null
            : string.Format(CultureInfo.CurrentCulture, Messages.NodeTuning_GovernorUnavailable, governor, node, string.Join(", ", facts.Governors));
    }

    /// <summary>What a governor does (hint under its name), empty for an unknown governor.</summary>
    public static string GovernorHint(string governor) => governor switch
    {
        Performance => Messages.NodeTuning_Hint_Performance,
        "schedutil" => Messages.NodeTuning_Hint_Schedutil,
        "ondemand" => Messages.NodeTuning_Hint_Ondemand,
        "conservative" => Messages.NodeTuning_Hint_Conservative,
        "powersave" => Messages.NodeTuning_Hint_Powersave,
        "userspace" => Messages.NodeTuning_Hint_Userspace,
        _ => ""
    };

    /// <summary>State of the banner in words: "removed", "present", "unknown".</summary>
    public static string NagLabel(SubscriptionNagState state) => state switch
    {
        SubscriptionNagState.Removed => Messages.NodeTuning_Nag_Removed,
        SubscriptionNagState.Present => Messages.NodeTuning_Nag_Present,
        _ => Messages.NodeTuning_Nag_Unknown
    };

    /// <summary>State of the script in words, for the list of reached nodes.</summary>
    public static string ScriptLabel(NodeSshScriptState state, int? version) => state switch
    {
        NodeSshScriptState.Current => string.Format(CultureInfo.CurrentCulture, Messages.NodeTuning_Script_Current, NodeScriptVersion.Text(version)),
        NodeSshScriptState.SelfUpdate => string.Format(CultureInfo.CurrentCulture, Messages.NodeTuning_Script_SelfUpdate, NodeScriptVersion.Text(version), NodeSshRules.ScriptVersionText),
        NodeSshScriptState.Reinstall => string.Format(CultureInfo.CurrentCulture, Messages.NodeTuning_Script_Reinstall, NodeScriptVersion.Text(version), NodeSshRules.ScriptVersionText),
        NodeSshScriptState.Newer => string.Format(CultureInfo.CurrentCulture, Messages.NodeTuning_Script_Newer, NodeScriptVersion.Text(version)),
        _ => Messages.NodeTuning_Script_Unknown
    };
}

/// <summary>Why a node's governor is not the wanted one (<see cref="NodeTuningRules.CauseOf" />).</summary>
public enum GovernorCause
{
    /// <summary>Non lue.</summary>
    Unknown,

    /// <summary>SSH key script older than the application's.</summary>
    OldScript,

    /// <summary>No service keeps the governor at reboot.</summary>
    NoService,

    /// <summary>The service keeps a governor other than the wanted one.</summary>
    OtherProfile,

    /// <summary>The service keeps the right governor, but the node does not apply it (rebooted, or set by hand since).</summary>
    NotApplied
}
