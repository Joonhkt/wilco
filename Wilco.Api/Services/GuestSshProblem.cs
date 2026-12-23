using Entities.Resources;
using Entities.Services;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>What prevents a command inside a guest from going through the SSH key of its node (packages, free command, Defender).</summary>
internal static class GuestSshProblem
{
    /// <summary>
    ///     SSH key missing, node not reached, script to paste again (older than <paramref name="since" /> does not update itself): the reason;
    ///     null if the command can go.
    /// </summary>
    public static async Task<string?> GuestProblemAsync(this NodeSshService ssh, GuestContext context, int since, CancellationToken ct)
    {
        if (!await ssh.IsReadyAsync(ct))
            return Messages.NodeSsh_NoKey;
        var joined = await ssh.JoinedAsync(context.Datacenter.Id, ct);
        if (!joined.TryGetValue(context.Guest.Node, out var version))
            return F(Messages.NodeSsh_NotJoined, context.Guest.Node);
        return version is { } v && NodeSshRules.ScriptState(v) == NodeSshScriptState.Reinstall
            ? F(Messages.Packages_Blocked_Script, context.Guest.Node, v, since)
            : null;
    }
}
