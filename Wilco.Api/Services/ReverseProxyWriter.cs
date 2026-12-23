using Entities.Resources;
using Entities.Models;
using Entities.Services;
using Entities.Validation;

namespace Wilco.Api.Services;

/// <summary>
///     What the write of a site is going to do: the file, its content before (null: absent) and after (null: removed), the directory read on Traefik,
///     HAProxy's file.
/// </summary>
internal sealed record ReverseProxyWritePlan(ReverseProxyKind Kind, string Site, string File, string? Before, string? After, string? Directory);

/// <summary>State of the router of a site after the write (Traefik): taken, absent, or in error (reason).</summary>
internal sealed record ReverseProxyRouterState(bool Found, string? Error);

/// <summary>Outcome of a write: applied, or undone (reason), or failed to undo (the proxy still has to be checked).</summary>
internal sealed record ReverseProxyWriteOutcome(bool Applied, bool RolledBack, bool RollbackFailed, string? Reason);

/// <summary>The proxy answered a catalogue command with an error.</summary>
internal sealed class ReverseProxyCommandException(ReverseProxyVerb verb, string message) : Exception(message)
{
    public ReverseProxyVerb Verb { get; } = verb;
}

/// <summary>
///     Write of a site on a proxy through the catalogue commands only (<see cref="ReverseProxyEditRules" />), without arming or audit
///     (the service takes care of it). Invariants: only the file of a wilco site is written (Traefik) or haproxy.cfg and its two copies
///     (HAProxy, by the root script); HAProxy is only reloaded after a successful "haproxy -c" on the new version; any refusal puts the old file back.
/// </summary>
/// <remarks>
///     <paramref name="tag" />: tag of the instance (<see cref="ReverseProxyAgentRules.InstanceTag" />); every read and write,
///     Traefik as well as HAProxy (<paramref name="haproxy" />), goes through the instance's root script, the only command of its sudo rule
///     (without it, the write of a site is refused).
/// </remarks>
internal sealed class ReverseProxyWriter(IReverseProxyShell shell, ReverseProxyShellTarget target, TimeSpan timeout, string? tag, bool haproxy = false)
{
    private readonly List<ReverseProxyCommand> _Sent = [];

    /// <summary>Commands sent, in order (tests).</summary>
    public IReadOnlyList<ReverseProxyCommand> Sent => _Sent;

    /// <summary>Host fingerprint seen on the last command.</summary>
    public string HostKey { get; private set; } = "";

    /// <summary>Content of a file, null if it does not exist (HAProxy: haproxy.cfg fixed in the root script, <paramref name="path" /> ignored).</summary>
    public async Task<string?> ReadAsync(string path, CancellationToken ct)
    {
        var run = await RunAsync(haproxy ? ReverseProxyEditRules.HaproxyRead(target.User, Tag()) : ReverseProxyEditRules.TraefikRead(target.User, Tag(), path), ct);
        if (run.Exit == ReverseProxyEditRules.MissingExit)
            return null;
        return run.Exit == 0 ? run.Output : throw Failed(ReverseProxyVerb.Read, run);
    }

    /// <summary>
    ///     Traefik: writes the site's file (temporary then renamed) or removes it, then awaits its router (<paramref name="router" />,
    ///     every second up to <paramref name="wait" />); router in error or absent: the old file is put back (or the new one removed).
    ///     <paramref name="ct" /> only stops what comes before: once the file is touched, the wait and the rollback go to completion (page closed
    ///     or request cut: otherwise the file stayed without check), bounded by the timeout of each command and <paramref name="wait" />.
    /// </summary>
    public async Task<ReverseProxyWriteOutcome> TraefikAsync(ReverseProxyWritePlan plan, Func<CancellationToken, Task<ReverseProxyRouterState>> router, TimeSpan wait,
        TimeProvider time, CancellationToken ct)
    {
        var directory = plan.Directory ?? throw new ArgumentException("Dossier de Traefik manquant", nameof(plan));
        Guard(ReverseProxyEditRules.IsTraefikWritable(directory, plan.File));
        ct.ThrowIfCancellationRequested();
        var started = CancellationToken.None;
        if (plan.After is null)
        {
            await MustAsync(ReverseProxyEditRules.TraefikRemove(target.User, Tag(), plan.Site), started);
            return new ReverseProxyWriteOutcome(true, false, false, null);
        }

        await PutAsync(directory, plan, plan.After, started);
        var deadline = time.GetUtcNow() + wait;
        string reason;
        while (true)
        {
            var state = await router(started);
            if (state is { Found: true, Error: null })
                return new ReverseProxyWriteOutcome(true, false, false, null);
            if (state.Error is { } error)
            {
                reason = error;
                break;
            }

            if (time.GetUtcNow() >= deadline)
            {
                reason = "";
                break;
            }

            await Task.Delay(TimeSpan.FromSeconds(1), time, started);
        }

        try
        {
            if (plan.Before is null)
                await MustAsync(ReverseProxyEditRules.TraefikRemove(target.User, Tag(), plan.Site), started);
            else
                await PutAsync(directory, plan, plan.Before, started);
            return new ReverseProxyWriteOutcome(false, true, false, reason);
        }
        catch (Exception ex) when (IsShellFailure(ex))
        {
            // SSH cut or refused during the rollback: the refused file stays in place, "check the file" (not "write
            // impossible", which suggested nothing had changed).
            return new ReverseProxyWriteOutcome(false, false, true, reason);
        }
    }

    /// <summary>
    ///     HAProxy: a single command, the instance's root script (<see cref="ReverseProxyEditRules.HaproxyPut" />): new version
    ///     written alongside (owner and permissions of haproxy.cfg kept), "haproxy -c" on it (refused: removed, nothing is reloaded), old one
    ///     kept as .wilco-prev, new one in place, reload; reload refused: the old one is put back and reloaded. Like Traefik,
    ///     <paramref name="ct" /> only stops what comes before. SSH cut during the command: the proxy has to be checked.
    /// </summary>
    public async Task<ReverseProxyWriteOutcome> HaproxyAsync(ReverseProxyWritePlan plan, CancellationToken ct)
    {
        Guard(ReverseProxyValidator.IsHaproxyConfigPath(plan.File));
        var after = plan.After ?? throw new ArgumentException("Contenu manquant", nameof(plan));
        // Same filter as the root script, before any sending: wilco only adds or removes the lines of its sites.
        if (ReverseProxyEditRules.HaproxyForeignLine(plan.Before, after) is { } foreign)
            return new ReverseProxyWriteOutcome(false, true, false, $"{Messages.ProxyAgent_LineRefused} : {foreign.Trim()}");
        ct.ThrowIfCancellationRequested();
        ReverseProxyRun run;
        try
        {
            // Fingerprint of the file read checked again by the script under the lock (another instance wrote in the meantime: refused, nothing written);
            // waiting for the lock within the command timeout (otherwise wilco cuts and the script would still write afterwards).
            run = await RunAsync(ReverseProxyEditRules.HaproxyPut(target.User, Tag(), after, plan.Before, ReverseProxyEditRules.HaproxyLockWait(timeout)),
                CancellationToken.None);
        }
        catch (Wilco.Connecteur.Ssh.NodeShellUnreachableException ex)
        {
            return new ReverseProxyWriteOutcome(false, false, true, FirstLines(ex.Message));
        }

        var reason = FirstLines(run.Error + run.Output);
        return run.Exit switch
        {
            0 => new ReverseProxyWriteOutcome(true, false, false, null),
            ReverseProxyEditRules.CheckExit or ReverseProxyEditRules.RestoredExit or ReverseProxyEditRules.ForeignLineExit
                or ReverseProxyEditRules.ChangedExit or ReverseProxyAgentRules.TooLargeExit => new ReverseProxyWriteOutcome(false, true, false, reason),
            ReverseProxyEditRules.RestoreFailedExit => new ReverseProxyWriteOutcome(false, false, true, reason),
            _ => throw Failed(ReverseProxyVerb.Write, run)
        };
    }

    /// <summary>Command refused, SSH cut, key or fingerprint refused.</summary>
    private static bool IsShellFailure(Exception ex) =>
        ex is ReverseProxyCommandException or ReverseProxyAccessDeniedException or Wilco.Connecteur.Ssh.NodeShellUnreachableException
            or Wilco.Connecteur.Ssh.NodeShellHostKeyException;

    private async Task PutAsync(string directory, ReverseProxyWritePlan plan, string content, CancellationToken ct)
    {
        Guard(ReverseProxyEditRules.IsTraefikWritable(directory, ReverseProxyEditRules.TraefikTemp(directory, plan.Site)));
        await MustAsync(ReverseProxyEditRules.TraefikPut(target.User, Tag(), plan.Site, content), ct);
    }

    private string Tag() => tag ?? throw new InvalidOperationException("Étiquette de l'instance manquante");

    private async Task MustAsync(ReverseProxyCommand command, CancellationToken ct)
    {
        var run = await RunAsync(command, ct);
        if (run.Exit != 0)
            throw Failed(command.Verb, run);
    }

    private async Task<ReverseProxyRun> RunAsync(ReverseProxyCommand command, CancellationToken ct)
    {
        _Sent.Add(command);
        var run = await shell.RunAsync(target, command, timeout, ct);
        HostKey = run.HostKey;
        return run;
    }

    private static ReverseProxyCommandException Failed(ReverseProxyVerb verb, ReverseProxyRun run) => new(verb, FirstLines(run.Error + run.Output));

    private static void Guard(bool writable)
    {
        if (!writable)
            throw new InvalidOperationException("Fichier hors du catalogue d'écriture");
    }

    /// <summary>Readable reason: the first three non-empty lines, 400 characters at most, secrets masked (output of "cat", "haproxy -c").</summary>
    internal static string FirstLines(string text)
    {
        var lines = ReverseProxyEditRules.MaskSecrets(text).Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).Take(3);
        var joined = string.Join(" · ", lines);
        return joined.Length > 400 ? joined[..400] : joined;
    }
}
