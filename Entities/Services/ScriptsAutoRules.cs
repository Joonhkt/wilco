using System.Globalization;

namespace Entities.Services;

/// <summary>What the automatic update of the scripts does with a server (node or PBS) at startup.</summary>
public enum ScriptsAutoVerdict
{
    /// <summary>Script already up to date, newer or of unknown version: nothing to do, not counted.</summary>
    Nothing,

    /// <summary>Older script that can update itself: updated through the "Update the script" path.</summary>
    Update,

    /// <summary>Skipped, with its reason (<see cref="ScriptsAutoSkip" />): counted as "skipped".</summary>
    Skip
}

/// <summary>Reason for a server skipped by the automatic update of the scripts.</summary>
public enum ScriptsAutoSkip
{
    None,

    /// <summary>Key never accepted on this server (no fingerprint retained).</summary>
    NoKey,

    /// <summary>Script too old to update itself through the key: the installation command must be pasted again.</summary>
    Reinstall,

    /// <summary>Server offline.</summary>
    Offline,

    /// <summary>Node in maintenance (wilco's or Proxmox HA's).</summary>
    Maintenance,

    /// <summary>wilco job running on its datacenter or its PBS.</summary>
    Job
}

/// <summary>A server seen at startup: key accepted, retained script version, online, maintenance, running job.</summary>
/// <param name="Endpoint">Name of the datacenter or the PBS.</param>
/// <param name="Node">Node ("localhost" for a PBS).</param>
/// <param name="Joined">Key accepted (fingerprint retained).</param>
/// <param name="Version">Rank of the retained script version (<see cref="NodeScriptVersion" />), null if never read.</param>
/// <param name="Online">Online.</param>
/// <param name="Maintenance">In maintenance (wilco or HA).</param>
/// <param name="Job">wilco job running on its datacenter or its PBS.</param>
public sealed record ScriptsAutoNode(string Endpoint, string Node, bool Joined, int? Version, bool Online, bool Maintenance, bool Job);

/// <summary>Outcome of a processed server: updated, or failed with the reason.</summary>
public sealed record ScriptsAutoOutcome(string Endpoint, string Node, bool Success, string? Error);

/// <summary>
///     Automatic update of the server scripts at startup (automatic task checked at
///     deployment, on demand, set in the docker compose). Pure core: decision per server, then summary line of the log.
/// </summary>
public static class ScriptsAutoRules
{
    /// <summary>Start of the summary line in the API log (read by the deployment script).</summary>
    public const string LogPrefix = "SCRIPTS-AUTO:";

    /// <summary>
    ///     Decision for a server: nothing if the script is up to date, newer or of unknown version; otherwise skipped (key not accepted, script to
    ///     paste again, offline, in maintenance, job running, in this order); otherwise updated.
    /// </summary>
    public static (ScriptsAutoVerdict Verdict, ScriptsAutoSkip Reason) Decide(ScriptsAutoNode node, int appVersion)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (!node.Joined)
            return (ScriptsAutoVerdict.Skip, ScriptsAutoSkip.NoKey);
        var state = NodeSshRules.ScriptState(node.Version, appVersion, NodeSshRules.SelfUpdateSince);
        if (state is NodeSshScriptState.Current or NodeSshScriptState.Newer or NodeSshScriptState.Unknown)
            return (ScriptsAutoVerdict.Nothing, ScriptsAutoSkip.None);
        if (state == NodeSshScriptState.Reinstall)
            return (ScriptsAutoVerdict.Skip, ScriptsAutoSkip.Reinstall);
        if (!node.Online)
            return (ScriptsAutoVerdict.Skip, ScriptsAutoSkip.Offline);
        if (node.Maintenance)
            return (ScriptsAutoVerdict.Skip, ScriptsAutoSkip.Maintenance);
        return node.Job ? (ScriptsAutoVerdict.Skip, ScriptsAutoSkip.Job) : (ScriptsAutoVerdict.Update, ScriptsAutoSkip.None);
    }

    /// <summary>
    ///     Summary line of the log: "SCRIPTS-AUTO: updated=2 skipped=1 failed=1 | failed: DC/pve1 (reason) | skipped: DC/pve3 (offline)".
    ///     The "failed" and "skipped" parts appear only if they have servers.
    /// </summary>
    public static string LogLine(IReadOnlyList<ScriptsAutoOutcome> outcomes, IReadOnlyList<(ScriptsAutoNode Node, ScriptsAutoSkip Reason)> skipped)
    {
        ArgumentNullException.ThrowIfNull(outcomes);
        ArgumentNullException.ThrowIfNull(skipped);
        var failed = outcomes.Where(o => !o.Success).ToList();
        var line = string.Create(CultureInfo.InvariantCulture,
            $"{LogPrefix} updated={outcomes.Count - failed.Count} skipped={skipped.Count} failed={failed.Count}");
        if (failed.Count > 0)
            line += " | failed: " + string.Join(", ", failed.Select(f => $"{f.Endpoint}/{f.Node} ({f.Error})"));
        if (skipped.Count > 0)
            line += " | skipped: " + string.Join(", ", skipped.Select(s => $"{s.Node.Endpoint}/{s.Node.Node} ({s.Reason.ToString().ToLowerInvariant()})"));
        return line;
    }
}
