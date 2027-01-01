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
internal sealed record ReverseProxyWriteOutcome(bool Applied, bool RolledBack, bool RollbackFailed, string? Reason)
{
    public static ReverseProxyWriteOutcome Done { get; } = new(true, false, false, null);

    public static ReverseProxyWriteOutcome PutBack(string? reason) => new(false, true, false, reason);

    public static ReverseProxyWriteOutcome ToCheck(string? reason) => new(false, false, true, reason);

    /// <summary>Of several files, after a failure: nothing was written there.</summary>
    public static ReverseProxyWriteOutcome NotDone(string reason) => new(false, false, false, reason);
}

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
    /// <summary>What the HAProxy script may last beyond a read: "haproxy -c", the reload and its proof, then the same for the old file.</summary>
    private static readonly TimeSpan _ReloadTime = TimeSpan.FromSeconds(90);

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
    ///     HAProxy: its root script is that of this version (otherwise the message says to run "Connect" again) and, before a write
    ///     (<paramref name="running" />), HAProxy runs: stopped, no reload can prove the new file.
    /// </summary>
    public async Task HaproxyReadyAsync(bool running, CancellationToken ct)
    {
        var run = await RunAsync(ReverseProxyEditRules.HaproxyStatus(target.User, Tag()), ct);
        if (run.Exit != 0 && (running || run.Exit != ReverseProxyEditRules.StoppedExit))
            throw Failed(ReverseProxyVerb.Read, run);
    }

    /// <summary>Is the key of the account limited to the orders of wilco (<see cref="ReverseProxyEditRules.KeyProbe" />)?</summary>
    public async Task<bool> IsKeyLimitedAsync(bool write, CancellationToken ct)
    {
        var run = await RunAsync(ReverseProxyEditRules.KeyProbe, ct);
        return ReverseProxyEditRules.IsKeyLimited(write, run.Exit, run.Output);
    }

    /// <summary>
    ///     Traefik: writes the site's file (temporary then renamed) or removes it, then awaits its router, or its end (<paramref name="router" />,
    ///     every second up to <paramref name="wait" />); router in error, absent, or still served after a removal: the old file is put back (or
    ///     the new one removed).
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
            try
            {
                await MustAsync(ReverseProxyEditRules.TraefikRemove(target.User, Tag(), plan.Site), started);
            }
            catch (Wilco.Connecteur.Ssh.NodeShellUnreachableException ex)
            {
                // Answer lost: file gone all the same, still there, or unreadable (to be checked by hand).
                if (await FileAsync(plan, started) is not { } read)
                    return new ReverseProxyWriteOutcome(false, false, true, FirstLines(ex.Message));
                if (read.Content is not null)
                    throw;
            }
        }
        else
        {
            try
            {
                await PutAsync(directory, plan, plan.After, started);
            }
            catch (Wilco.Connecteur.Ssh.NodeShellUnreachableException ex)
            {
                // Answer lost: the root script may have put the new file in place, never leave it there without a check.
                if (await FileAsync(plan, started) is { } read && read.Content == plan.Before)
                    throw;
                return await PutBackAsync(directory, plan, FirstLines(ex.Message), started);
            }
        }

        var deadline = time.GetUtcNow() + wait;
        string reason;
        while (true)
        {
            ReverseProxyRouterState state;
            try
            {
                state = await router(started);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // Router that cannot be judged (answer that is not JSON…): counted as refused, the file never stays in place unchecked.
                reason = FirstLines(ex.Message);
                break;
            }

            if (state.Error is null && state.Found == plan.After is not null)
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

        return await PutBackAsync(directory, plan, reason, started);
    }

    /// <summary>File read again after a write without an answer (null content: absent); null: unreadable.</summary>
    private async Task<SiteFile?> FileAsync(ReverseProxyWritePlan plan, CancellationToken ct)
    {
        try
        {
            return new SiteFile(await ReadAsync(plan.File, ct));
        }
        catch (Exception ex) when (IsShellFailure(ex))
        {
            return null;
        }
    }

    private sealed record SiteFile(string? Content);

    /// <summary>Old file of the site put back (or the new one removed): undone, or to be checked by hand if the proxy does not answer any more.</summary>
    private async Task<ReverseProxyWriteOutcome> PutBackAsync(string directory, ReverseProxyWritePlan plan, string reason, CancellationToken started)
    {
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
    ///     kept as .wilco-prev, new one in place, reload; not loaded by HAProxy: the old one is put back and reloaded. Like Traefik,
    ///     <paramref name="ct" /> only stops what comes before. SSH cut during the command: the proxy has to be checked.
    /// </summary>
    public async Task<ReverseProxyWriteOutcome> HaproxyAsync(ReverseProxyWritePlan plan, CancellationToken ct)
    {
        Guard(ReverseProxyValidator.IsHaproxyConfigPath(plan.File));
        var after = plan.After ?? throw new ArgumentException("Contenu manquant", nameof(plan));
        // Same filter as the root script, before any sending: wilco only adds or removes the lines of its sites.
        if (ReverseProxyEditRules.HaproxyForeignLine(plan.Before, after) is { } foreign)
            return new ReverseProxyWriteOutcome(false, true, false, $"{Messages.ProxyAgent_LineRefused} : {ReverseProxyEditRules.MaskSecrets(foreign.Trim())}");
        ct.ThrowIfCancellationRequested();
        ReverseProxyRun run;
        try
        {
            // Fingerprint of the file read checked again by the script under the lock (another instance wrote in the meantime: refused, nothing written);
            // waiting for the lock within the command timeout (otherwise wilco cuts and the script would still write afterwards).
            run = await RunAsync(ReverseProxyEditRules.HaproxyPut(target.User, Tag(), after, plan.Before, ReverseProxyEditRules.HaproxyLockWait(timeout)),
                CancellationToken.None, timeout + _ReloadTime);
        }
        catch (Wilco.Connecteur.Ssh.NodeShellUnreachableException ex)
        {
            return new ReverseProxyWriteOutcome(false, false, true, FirstLines(ex.Message));
        }

        var reason = FirstLines(run.Error + run.Output);
        // Not loaded: the alert of HAProxy only (the output still holds the "valid" of "haproxy -c").
        var notLoaded = string.Join(" : ", new[] { Messages.ProxyAgent_NotLoaded, FirstLines(run.Error) }.Where(t => t.Length > 0));
        return run.Exit switch
        {
            0 => new ReverseProxyWriteOutcome(true, false, false, null),
            ReverseProxyEditRules.RestoredExit => new ReverseProxyWriteOutcome(false, true, false, notLoaded),
            ReverseProxyEditRules.RestoreFailedExit => new ReverseProxyWriteOutcome(false, false, true, notLoaded),
            ReverseProxyEditRules.LockedExit => new ReverseProxyWriteOutcome(false, true, false, Messages.ProxyAgent_Locked),
            ReverseProxyEditRules.CheckExit or ReverseProxyEditRules.ForeignLineExit
                or ReverseProxyEditRules.ChangedExit or ReverseProxyAgentRules.TooLargeExit => new ReverseProxyWriteOutcome(false, true, false, reason),
            // Script killed midway (no exit code, or a signal): nobody knows which file is in place.
            < 0 or >= 128 => new ReverseProxyWriteOutcome(false, false, true, reason.Length > 0 ? reason : $"code {run.Exit}"),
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

    private async Task<ReverseProxyRun> RunAsync(ReverseProxyCommand command, CancellationToken ct, TimeSpan? longer = null)
    {
        _Sent.Add(command);
        var run = await shell.RunAsync(target, command, longer ?? timeout, ct);
        HostKey = run.HostKey;
        return run;
    }

    private static ReverseProxyCommandException Failed(ReverseProxyVerb verb, ReverseProxyRun run) => new(verb, run.Exit switch
    {
        ReverseProxyEditRules.UnknownOrderExit or ReverseProxyEditRules.GateExit => Messages.ProxyAgent_OldScript,
        ReverseProxyEditRules.StoppedExit => Messages.ProxyAgent_HaproxyStopped,
        _ => FirstLines(run.Error + run.Output)
    });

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
