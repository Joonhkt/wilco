using System.Text.Json;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>
///     Steps of a bulk start in the Proxmox order (<see cref="StartupOrderRules" />): node delay, then each group; between
///     two groups, a precondition that waits for the end of the previous group then its "up" pause. A stop during a wait stops
///     there: the following groups are not launched.
/// </summary>
internal static class StartupOrderSteps
{
    /// <summary>
    ///     Flat steps (job without subtasks, or subtask mixing other steps): a plan without order or delay returns only the VM
    ///     steps, as before. <paramref name="tokenWrite" />: action of a VM, carried by the wait preceding it (a token covered for its VMs
    ///     also covers the waits).
    /// </summary>
    public static IReadOnlyList<JobStep> Flat<T>(StartupPlan<T> plan, Func<T, JobStep> step, Func<T, TokenArmingWrite?> tokenWrite, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(step);
        ArgumentNullException.ThrowIfNull(tokenWrite);
        var steps = new List<JobStep>();
        if (plan.InitialDelay > 0 && plan.Groups.Count > 0)
            steps.Add(Wait(NodeDelayLabel(plan.InitialDelay), plan.InitialDelay, tokenWrite(plan.Groups[0].Guests[0]), time));
        for (var i = 0; i < plan.Groups.Count; i++)
        {
            var group = plan.Groups[i];
            if (i > 0)
                steps.Add(Before(group, plan.Groups[i - 1].PauseAfter, tokenWrite(group.Guests[0]), time));
            steps.AddRange(group.Guests.Select(step));
        }

        return steps;
    }

    /// <summary>Wait before a group (precondition): end of the previous group, then its "up" pause (0: none).</summary>
    public static JobStep Before<T>(StartupGroup<T> group, int pause, TokenArmingWrite? tokenWrite, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(group);
        var name = ClusterPowerRules.GroupLabel(group.Order);
        var label = pause > 0
            ? F(Messages.Startup_Step_Pause, pause, name)
            : F(Messages.Startup_Step_Next, name);
        return Wait(label, pause, tokenWrite, time);
    }

    /// <summary>Label of the wait for the node's startup delay.</summary>
    public static string NodeDelayLabel(int seconds) => F(Messages.Startup_Step_NodeDelay, seconds);

    /// <summary>Precondition that waits <paramref name="seconds" /> (application clock); only stopping the job ends it.</summary>
    public static JobStep Wait(string label, int seconds, TokenArmingWrite? tokenWrite, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(time);
        return new JobStep(label, async (context, _) =>
        {
            if (seconds > 0)
                await Task.Delay(TimeSpan.FromSeconds(seconds), time, context.Interrupted);
            return null;
        })
        {
            Guard = true, TokenWrite = tokenWrite, ExpectedDuration = seconds > 0 ? TimeSpan.FromSeconds(seconds) : null
        };
    }

    /// <summary>"startup" of each VM, in the order of the list: one configuration read per VM, with bounded parallelism.</summary>
    public static async Task<GuestStartup[]> ReadAsync(ProxmoxClient reader, IReadOnlyList<GuestSummary> guests, int parallelism, ILogger logger, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(guests);
        var read = new GuestStartup[guests.Count];
        await Parallel.ForEachAsync(Enumerable.Range(0, guests.Count), new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, parallelism), CancellationToken = ct },
            async (i, token) => read[i] = await ReadOneAsync(reader, guests[i], logger, token));
        return read;
    }

    /// <summary>"startup" of the VM; without order if its configuration is unreadable.</summary>
    public static async Task<GuestStartup> ReadOneAsync(ProxmoxClient reader, GuestSummary guest, ILogger logger, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(guest);
        try
        {
            var config = PveJson.TextMap(await reader.GetAsync<JsonElement>($"nodes/{guest.Node}/{InventoryMapper.PathSegment(guest.Type)}/{guest.VmId}/config", ct: ct));
            return StartupRules.Parse(config.GetValueOrDefault("startup"));
        }
        catch (ApiException ex)
        {
            logger.LogDebug("Ordre de démarrage : configuration de {VmId} illisible ({Message})", guest.VmId, ex.Message);
            return GuestStartup.None;
        }
    }

    /// <summary>"startall-onboot-delay" of the node; 0 if its configuration is unreadable.</summary>
    public static async Task<int> NodeDelayAsync(ProxmoxClient reader, string node, ILogger logger, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(reader);
        try
        {
            return StartupOrderRules.NodeDelay(PveJson.TextMap(await reader.GetAsync<JsonElement>($"nodes/{Uri.EscapeDataString(node)}/config", ct: ct)));
        }
        catch (ApiException ex)
        {
            logger.LogDebug("Démarrage en masse : configuration du nœud {Node} illisible ({Message})", node, ex.Message);
            return 0;
        }
    }
}
