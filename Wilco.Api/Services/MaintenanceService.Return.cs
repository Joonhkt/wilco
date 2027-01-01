using System.Globalization;
using System.Text.Json;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>
///     Return of a restarted node in three waits, in order (PO), under a single timeout ("maintenance.noeud.delai-retour") counted
///     from the start of the first: it answers ping (TCP 22 fallback if ICMP is impossible here, a refusal counting as an answer), then SSH (banner,
///     then the maintenance key with the recorded host key), then its Proxmox services (pveproxy on 8006, node online in the cluster,
///     quorum). Each check is a sub-line of its step, with its time. Stuck beyond the advice delay of its wait: without ping,
///     power and cables; ping without SSH, the IPMI; SSH without Proxmox, the shell (the wait continues until the timeout, then fails as
///     before). A node already back in the cluster completes the first two (filtered ping, for example). The server screen (iDRAC) is
///     captured during the stop and the return.
/// </summary>
internal sealed partial class MaintenanceService
{
    /// <summary>The three waits of the return; the first two as preconditions (an overrun stops the subtask, as before).</summary>
    private JobStep[] ReturnSteps(MaintenanceRun run)
    {
        var clock = new ReturnClock();
        return
        [
            WithScreen(run, new JobStep(F(Messages.Maintenance_Step_Ping, run.Node), (context, token) => WaitPingAsync(run, clock, context, token)) { Guard = true }),
            WithScreen(run, new JobStep(F(Messages.Maintenance_Step_Ssh, run.Node), (context, token) => WaitSshAsync(run, clock, context, token)) { Guard = true }),
            WithScreen(run, new JobStep(F(Messages.Maintenance_Step_Back, run.Node), (context, token) => WaitBackAsync(run, clock, context, token)))
        ];
    }

    /// <summary>Wait step with the server screen captured beside it (its "Output"), stopped with it.</summary>
    private JobStep WithScreen(MaintenanceRun run, JobStep step)
    {
        var inner = step.Run ?? ((_, token) => step.Execute(token));
        return new JobStep(step.Label, async (context, token) =>
        {
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Interrupted);
            var screen = screens.RunAsync(run.Datacenter, run.Node, run.User, context, stop.Token);
            try
            {
                return await inner(context, token);
            }
            finally
            {
                await stop.CancelAsync();
                await screen;
            }
        }, step.OnSuccess) { Guard = step.Guard, Closing = step.Closing, Always = step.Always, GivesBack = step.GivesBack, WithPrevious = step.WithPrevious, MaxDuration = step.MaxDuration, Verify = step.Verify };
    }

    private async Task<string?> WaitPingAsync(MaintenanceRun run, ReturnClock clock, JobStepContext context, CancellationToken ct)
    {
        var limit = Begin(clock);
        await OfferConsoleAsync(run, context, ct);
        var address = clock.Address ??= await AddressAsync(run, ct);
        await context.AppendOutputAsync([F(Messages.Maintenance_Return_Address, address)]);
        var tcp = false;
        var view = new ReturnView(run.Node, [NodeReturnCheck.Ping]);
        await ProbeAsync(run, clock, context, limit, view, NodeReturnStage.Ping, MaintenanceSettings.ReturnHintPingMinutes,
            F(Messages.Maintenance_Ping_Waiting, run.Node), Messages.Maintenance_Ping_Done, async (timeout, t) =>
            {
                if (!tcp)
                {
                    var ping = await reach.PingAsync(address, timeout, t);
                    if (!ping.Unavailable)
                        return (ping.Reached, ping.Time, ping.Reached ? [NodeReturnCheck.Ping] : []);
                    tcp = true;
                    await view.ReplaceAsync(context, NodeReturnCheck.Ping, NodeReturnCheck.PingTcp);
                    await context.AppendOutputAsync([F(Messages.Maintenance_Return_TcpFallback, NodeReturnRules.SshPort)]);
                }

                var answer = await reach.ConnectAsync(address, NodeReturnRules.SshPort, timeout, t);
                var answers = NodeReturnRules.AnswersTcp(answer.Reached, answer.Refused);
                return (answers, answer.Time, answers ? [NodeReturnCheck.PingTcp] : []);
            }, ct);
        return null;
    }

    /// <summary>
    ///     SSH: port 22 banner, then (maintenance key installed and host key of this node recorded) the script's "check" command through
    ///     this key, read only, host key checked by the connector; without a usable key, the banner is enough (said in the output).
    /// </summary>
    private async Task<string?> WaitSshAsync(MaintenanceRun run, ReturnClock clock, JobStepContext context, CancellationToken ct)
    {
        var limit = Begin(clock);
        var address = clock.Address ??= await AddressAsync(run, ct);
        var state = await SshStateAsync(run, ct);
        var keyUsable = state is { HasKey: true, HostKey.Length: > 0 };
        if (!keyUsable)
            await context.AppendOutputAsync([F(Messages.Maintenance_Ssh_BannerOnly, run.Node)]);
        var view = new ReturnView(run.Node, keyUsable ? [NodeReturnCheck.SshBanner, NodeReturnCheck.SshKey] : [NodeReturnCheck.SshBanner]);
        var refusal = "";
        await ProbeAsync(run, clock, context, limit, view, NodeReturnStage.Ssh, MaintenanceSettings.ReturnHintSshMinutes,
            F(Messages.Maintenance_Ssh_Waiting, run.Node, NodeReturnRules.SshPort), Messages.Maintenance_Ssh_Done, async (timeout, t) =>
            {
                var banner = await reach.BannerAsync(address, NodeReturnRules.SshPort, timeout, t);
                if (!banner.Reached)
                    return (false, null, []);
                var accepted = false;
                if (keyUsable)
                {
                    string? error;
                    try
                    {
                        var check = await ssh.RunAsync(run.Datacenter, run.Node, NodeSshCommand.Check, run.User, _ => Task.CompletedTask, t, address: address);
                        (accepted, error) = (check.Success, check.Error);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        error = ex.Message;
                    }

                    // Key refused (or host key changed): said once in the output, not at each attempt.
                    if (!accepted && error is { Length: > 0 } && error != refusal)
                    {
                        refusal = error;
                        await context.AppendOutputAsync([F(Messages.Maintenance_Ssh_KeyRefused, error)]);
                    }
                }

                var back = NodeReturnRules.SshBack(true, keyUsable, accepted);
                return (back, banner.Time, accepted ? [NodeReturnCheck.SshBanner, NodeReturnCheck.SshKey] : [NodeReturnCheck.SshBanner]);
            }, ct);
        return null;
    }

    /// <summary>
    ///     Proxmox services: pveproxy (8006) answers, node back in the cluster (online, uptime reset), quorum; before the common
    ///     deadline, then the running kernel.
    /// </summary>
    private async Task<string?> WaitBackAsync(MaintenanceRun run, ReturnClock clock, JobStepContext context, CancellationToken stepToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(stepToken, context.Interrupted);
        var ct = linked.Token;
        var limit = Begin(clock);
        var started = clock.Started ?? time.GetUtcNow();
        var stageStart = time.GetUtcNow();
        var address = clock.Address ??= await AddressAsync(run, ct);
        var view = new ReturnView(run.Node, [NodeReturnCheck.ProxmoxApi, NodeReturnCheck.ClusterOnline, NodeReturnCheck.Quorum]);
        await view.PublishAsync(context);
        await context.ReportAsync(F(Messages.Maintenance_WaitReturn_Waiting, run.Node));
        var shown = "";
        while (true)
        {
            var timeout = TimeSpan.FromSeconds(Math.Max(1, settings.GetInteger(MaintenanceSettings.ReturnProbeTimeoutSeconds)));
            var (back, node) = await ReadBackAsync(run, ct);
            // The node's pveproxy: its port 8006 from here, otherwise its own answer to "nodes/<nœud>/status" (relayed by the cluster to its
            // pveproxy), when this server does not reach the node directly (connector, filtered network).
            var api = (await reach.ConnectAsync(address, NodeReturnRules.ProxmoxPort, timeout, ct)).Reached || (back && await NodeAnswersAsync(run, ct));
            var quorate = back ? await QuorateAsync(run, ct) : null;
            var passed = new HashSet<NodeReturnCheck>();
            if (api)
                passed.Add(NodeReturnCheck.ProxmoxApi);
            if (back)
                passed.Add(NodeReturnCheck.ClusterOnline);
            if (back && quorate != false)
                passed.Add(NodeReturnCheck.Quorum);
            await view.MarkAsync(context, passed, time.GetUtcNow());
            if (NodeReturnRules.ProxmoxBack(api, back, quorate))
            {
                await view.HintAsync(context, NodeReturnHint.None);
                await context.ReportAsync(F(Messages.Maintenance_WaitReturn_Done, run.Node, JobRules.Elapsed(started, time.GetUtcNow(), time.GetUtcNow()),
                    DisplayFormat.Uptime(node!.UptimeSeconds)));
                break;
            }

            var hint = await HintAsync(context, view, NodeReturnStage.Proxmox, stageStart, MaintenanceSettings.ReturnHintProxmoxMinutes);
            var waiting = hint is { } text ? text
                : NodeRebootRules.StillRunning(run.StopConfirmed, node?.Online, back) ? F(Messages.Maintenance_WaitDown_StillUp, run.Node, DisplayFormat.Uptime(node!.UptimeSeconds))
                : F(Messages.Maintenance_WaitReturn_Waiting, run.Node);
            if (waiting != shown)
            {
                shown = waiting;
                await context.ReportAsync(waiting);
            }

            if (time.GetUtcNow() >= clock.Deadline)
                throw ApiException.InvalidState(F(Messages.Maintenance_WaitReturn_Timeout, run.Node, (int)limit.TotalMinutes) + $" ({waiting})");
            await Task.Delay(TimeSpan.FromSeconds(Math.Max(1, settings.GetInteger(MaintenanceSettings.ReturnProbeSeconds))), time, ct);
        }

        // Running kernel after the restart (the new one, if a newer kernel was installed).
        try
        {
            var status = await clients.CreateReader(run.Datacenter).GetAsync<JsonElement>($"nodes/{run.Node}/status", ct: ct);
            if (KernelVersions.Running(status) is { } kernel)
                await context.ReportAsync(F(Messages.Maintenance_WaitReturn_Kernel, run.Node, JobRules.Elapsed(started, time.GetUtcNow(), time.GetUtcNow()), kernel));
        }
        catch (ApiException ex)
        {
            logger.LogDebug("Maintenance de {Node} : noyau illisible après le redémarrage ({Message})", run.Node, ex.Message);
        }

        return null;
    }

    /// <summary>The node itself answers the API (nodes/&lt;nœud&gt;/status); error: no.</summary>
    private async Task<bool> NodeAnswersAsync(MaintenanceRun run, CancellationToken ct)
    {
        try
        {
            await clients.CreateReader(run.Datacenter).GetAsync<JsonElement>($"nodes/{run.Node}/status", ct: ct);
            return true;
        }
        catch (ApiException ex)
        {
            logger.LogDebug("Maintenance de {Node} : pveproxy sans réponse ({Message})", run.Node, ex.Message);
            return false;
        }
    }

    /// <summary>Cluster quorum (cluster/status); null: single node (no "cluster" entry) or unreadable state.</summary>
    private async Task<bool?> QuorateAsync(MaintenanceRun run, CancellationToken ct)
    {
        try
        {
            return InventoryMapper.Cluster(await clients.CreateReader(run.Datacenter).GetAsync<List<PveClusterStatusItem>>("cluster/status", ct: ct)).Quorate;
        }
        catch (ApiException ex)
        {
            logger.LogDebug("Maintenance de {Node} : quorum illisible ({Message})", run.Node, ex.Message);
            return null;
        }
    }

    /// <summary>Maintenance key and recorded host key of the node; unreadable: none (the banner is then enough).</summary>
    private async Task<NodeShellSshState?> SshStateAsync(MaintenanceRun run, CancellationToken ct)
    {
        try
        {
            return await ssh.ShellStateAsync(run.Datacenter, run.Node, ct);
        }
        catch (Exception ex) when (ex is ApiException or InvalidOperationException)
        {
            logger.LogDebug("Maintenance de {Node} : clé SSH illisible ({Message})", run.Node, ex.Message);
            return null;
        }
    }

    /// <summary>Advice of the wait stuck since its delay (broadcast when it changes); returns its text, null without advice.</summary>
    private async Task<string?> HintAsync(JobStepContext context, ReturnView view, NodeReturnStage stage, DateTimeOffset stageStart, SettingDefinition delay)
    {
        var hint = NodeReturnRules.Hint(stage, time.GetUtcNow() - stageStart, TimeSpan.FromMinutes(Math.Max(1, settings.GetInteger(delay))));
        await view.HintAsync(context, hint);
        return hint switch
        {
            NodeReturnHint.PowerAndCables => Messages.Maintenance_Hint_PowerAndCables,
            NodeReturnHint.Ipmi => Messages.Maintenance_Hint_Ipmi,
            NodeReturnHint.Shell => Messages.Maintenance_Hint_Shell,
            _ => null
        };
    }

    /// <summary>
    ///     Repeated attempt (ping, SSH) until the answer, or until the node is back in the cluster; one output line per attempt; advice
    ///     beyond the delay of the wait; beyond the common deadline, the step fails (return overrun message); a job
    ///     interruption stops it right away. <paramref name="done" />: success text (node, time).
    /// </summary>
    private async Task ProbeAsync(MaintenanceRun run, ReturnClock clock, JobStepContext context, TimeSpan limit, ReturnView view, NodeReturnStage stage,
        SettingDefinition hintDelay, string waiting, string done,
        Func<TimeSpan, CancellationToken, Task<(bool Reached, TimeSpan? Time, NodeReturnCheck[] Passed)>> probe, CancellationToken stepToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(stepToken, context.Interrupted);
        var ct = linked.Token;
        var stageStart = time.GetUtcNow();
        await view.PublishAsync(context);
        await context.ReportAsync(waiting);
        var misses = 0;
        var shown = waiting;
        while (true)
        {
            var timeout = TimeSpan.FromSeconds(Math.Max(1, settings.GetInteger(MaintenanceSettings.ReturnProbeTimeoutSeconds)));
            var result = await probe(timeout, ct);
            var at = DisplayFormat.TimeSeconds(time.GetUtcNow());
            await context.AppendOutputAsync([result is { Reached: true, Time: { } took }
                ? F(Messages.Maintenance_Return_Reply, at, took.TotalMilliseconds.ToString("0.#", CultureInfo.CurrentCulture))
                : F(Messages.Maintenance_Return_NoReply, at)]);
            misses = NodeRebootRules.NextFailures(result.Reached, misses);
            string? still = null;
            if (result.Reached)
            {
                // An answer only counts after the observed stop: otherwise it is the node still running (PO).
                var (proven, node) = await StopProvenAsync(run, ct);
                if (proven)
                {
                    await view.MarkAsync(context, result.Passed.ToHashSet(), time.GetUtcNow());
                    await view.HintAsync(context, NodeReturnHint.None);
                    await context.ReportAsync(F(done, run.Node, at));
                    return;
                }

                still = node is { Online: true }
                    ? F(Messages.Maintenance_WaitDown_StillUp, run.Node, DisplayFormat.Uptime(node.UptimeSeconds))
                    : F(Messages.Maintenance_WaitDown_Waiting, run.Node);
            }
            else
            {
                if (NodeRebootRules.Unreachable(false, misses, (int)settings.GetInteger(MaintenanceSettings.StopProofFailures)))
                    run.StopConfirmed = true;
                // Check already passed in this attempt (SSH banner without the key): its sub-line is ticked.
                if (run.StopConfirmed && result.Passed.Length > 0)
                    await view.MarkAsync(context, result.Passed.ToHashSet(), time.GetUtcNow());
            }

            if (await BackAsync(run, ct))
            {
                await view.HintAsync(context, NodeReturnHint.None);
                await context.ReportAsync(F(Messages.Maintenance_Return_ClusterFirst, run.Node));
                return;
            }

            // Advice only once the stop is proven (before that, the node may still be shutting down).
            var hint = run.StopConfirmed ? await HintAsync(context, view, stage, stageStart, hintDelay) : null;
            var message = hint ?? still ?? waiting;
            if (message != shown)
            {
                shown = message;
                await context.ReportAsync(message);
            }

            if (time.GetUtcNow() >= clock.Deadline)
                throw ApiException.InvalidState(F(Messages.Maintenance_WaitReturn_Timeout, run.Node, (int)limit.TotalMinutes) + $" ({hint ?? waiting})");
            await Task.Delay(TimeSpan.FromSeconds(Math.Max(1, settings.GetInteger(MaintenanceSettings.ReturnProbeSeconds))), time, ct);
        }
    }

    /// <summary>Sets the common deadline (at the start of the first wait, or again after an overrun); returns the total timeout.</summary>
    private TimeSpan Begin(ReturnClock clock)
    {
        var limit = TimeSpan.FromMinutes(settings.GetInteger(MaintenanceSettings.NodeReturnMinutes));
        var now = time.GetUtcNow();
        var deadline = NodeReturnRules.Deadline(clock.Deadline, now, limit);
        if (deadline != clock.Deadline)
            clock.Started = now;
        clock.Deadline = deadline;
        return limit;
    }

    /// <summary>
    ///     Reference uptime: the one before the request, never more than the time elapsed since then; resume: the time elapsed since the
    ///     sending (a node started since has a shorter uptime). 0: unknown.
    /// </summary>
    private long BeforeUptime(MaintenanceRun run) => run.PowerSentAt is { } sent ? (long)(time.GetUtcNow() - sent).TotalSeconds : run.Watch?.Reference(run.UptimeBefore) ?? run.UptimeBefore;

    /// <summary>Back in the cluster: online, uptime shorter than before (which also proves it stopped).</summary>
    private async Task<bool> BackAsync(MaintenanceRun run, CancellationToken ct) => (await ReadBackAsync(run, ct)).Back;

    private async Task<(bool Back, NodeSummary? Node)> ReadBackAsync(MaintenanceRun run, CancellationToken ct)
    {
        var node = await NodeAsync(run, ct);
        var back = node is not null && NodeReturnRules.IsBack(node.Online, node.UptimeSeconds, BeforeUptime(run));
        if (back)
            run.StopConfirmed = true;
        return (back, node);
    }

    /// <summary>Is the stop proven (already observed, or node re-read with a shorter uptime than before)? Also returns the node read.</summary>
    private async Task<(bool Proven, NodeSummary? Node)> StopProvenAsync(MaintenanceRun run, CancellationToken ct)
    {
        if (run.StopConfirmed)
            return (true, null);
        var node = await NodeAsync(run, ct);
        if (NodeRebootRules.Restarted(BeforeUptime(run), NodeRebootRules.OnlineUptime(node?.Online, node?.UptimeSeconds ?? 0)))
            run.StopConfirmed = true;
        return (run.StopConfirmed, node);
    }

    /// <summary>Node address in the cluster (cluster/status), otherwise its name.</summary>
    private async Task<string> AddressAsync(MaintenanceRun run, CancellationToken ct) =>
        (await NodeAsync(run, ct))?.Ip is { Length: > 0 } ip ? ip : run.Node;

    /// <summary>Checks and advice of a wait (sub-lines of its step), broadcast when they change.</summary>
    private sealed class ReturnView(string node, IReadOnlyList<NodeReturnCheck> checks)
    {
        private NodeReturnDto _State = new() { Node = node, Checks = [.. checks.Select(c => new NodeReturnCheckDto(c, null))] };

        public Task PublishAsync(JobStepContext context) => context.NodeReturnAsync(_State);

        public Task MarkAsync(JobStepContext context, IReadOnlySet<NodeReturnCheck> passed, DateTimeOffset at) =>
            ChangeAsync(context, _State with { Checks = NodeReturnRules.Mark(_State.Checks, passed, at) });

        public Task HintAsync(JobStepContext context, NodeReturnHint hint) => ChangeAsync(context, _State with { Hint = hint });

        /// <summary>TCP fallback of the ping: the "ping" sub-line becomes "TCP".</summary>
        public Task ReplaceAsync(JobStepContext context, NodeReturnCheck from, NodeReturnCheck to) =>
            ChangeAsync(context, _State with { Checks = [.. _State.Checks.Select(c => c.Check == from ? new NodeReturnCheckDto(to, c.ReachedAt) : c)] });

        private Task ChangeAsync(JobStepContext context, NodeReturnDto next)
        {
            if (next.Hint == _State.Hint && next.Checks.SequenceEqual(_State.Checks))
                return Task.CompletedTask;
            _State = next;
            return context.NodeReturnAsync(next);
        }
    }

    /// <summary>Deadline and address shared by the three waits of the same return.</summary>
    private sealed class ReturnClock
    {
        public DateTimeOffset? Started { get; set; }
        public DateTimeOffset? Deadline { get; set; }
        public string? Address { get; set; }
    }
}
