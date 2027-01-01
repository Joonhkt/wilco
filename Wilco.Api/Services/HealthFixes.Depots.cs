using System.Text.Json;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>
///     Node repositories: host-repo-enterprise, host-repo-test, host-repo-none and host-repos-differ. The target state is
///     decided node by node from its subscription (<see cref="RepositoryTargetRules" />), never from the majority. The action is a job,
///     one node at a time: "repos" through the SSH key (arming, audit), then apt update through the API (veto); apt update failed: the node's
///     repositories are restored as before and the job stops. "Retry" only takes up the nodes still to be set. Never done on its own.
/// </summary>
internal sealed class RepositoriesFix(IInventoryService inventory, IProxmoxClientFactory clients, NodeSshService ssh, IJobRunner jobs,
    ITaskTracker tracker) : IHealthFix
{
    public IReadOnlyCollection<string> Checks { get; } =
        [HealthCheckIds.HostRepositoryEnterprise, HealthCheckIds.HostRepositoryTest, HealthCheckIds.HostRepositoryNone, HealthCheckIds.HostRepositoriesDiffer];

    public bool IsSafeAuto => false;
    public bool IsDeletion => false;

    private sealed record Row(string Node, IReadOnlySet<string> Current, IReadOnlySet<string>? Target, bool? Subscription);

    private async Task<(DatacenterRecord Datacenter, IReadOnlyList<Row> Rows, IReadOnlyList<string> Unread)> ReadAsync(string targetId, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(targetId, ct);
        var reader = clients.CreateReader(datacenter);
        var rows = new List<Row>();
        var unread = new List<string>();
        foreach (var node in (await inventory.GetNodesAsync(datacenter, ct)).Where(n => n.Online).Select(n => n.Name).Order(StringComparer.Ordinal))
        {
            var path = $"nodes/{Uri.EscapeDataString(node)}";
            IReadOnlySet<string>? enabled;
            bool? active;
            try
            {
                enabled = HostRules.EnabledRepositories(await reader.GetAsync<JsonElement>($"{path}/apt/repositories", ct: ct));
            }
            catch (ApiException)
            {
                enabled = null;
            }

            try
            {
                active = NodeParsers.Subscription(await reader.GetAsync<JsonElement>($"{path}/subscription", ct: ct)).Status == "active";
            }
            catch (ApiException)
            {
                active = null;
            }

            if (enabled is null)
                unread.Add(node);
            else
                rows.Add(new Row(node, enabled, RepositoryTargetRules.Target(enabled, active), active));
        }

        return (datacenter, rows, unread);
    }

    private static IEnumerable<Row> Changing(IEnumerable<Row> rows) => rows.Where(r => RepositoryTargetRules.Changes(r.Current, r.Target));

    private static string Shown(IEnumerable<Row> rows) => RepositoryTargetRules.Shown(Changing(rows).Select(r => (r.Node, r.Current, r.Target!)));

    public async Task<HealthFixDiagnosis> DiagnoseAsync(HealthFixContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        var (_, rows, unread) = await ReadAsync(context.TargetId, ct);
        var changing = Changing(rows).ToList();
        var dto = rows.Select(r => new HealthFixRepoRowDto(r.Node, RepositoryTargetRules.Format(r.Current),
            r.Target is null ? null : RepositoryTargetRules.Changes(r.Current, r.Target) ? RepositoryTargetRules.Format(r.Target) : "",
            r.Subscription, r.Target is null ? [] : RepositoryTargetRules.Diff(r.Current, r.Target))).ToList();
        // A node whose repositories cannot be read is named: it is neither set nor right.
        var missing = unread.Count == 0 ? null : F(Messages.Sante_Fix_Storage_Unread, ObjectList.Lines(unread));
        var cause = changing.Count == 0 ? Messages.Sante_Fix_Repos_None : F(Words.Of(changing.Count, Messages.Sante_Fix_Repos_CauseOne, Messages.Sante_Fix_Repos_Cause), changing.Count, rows.Count);
        return new HealthFixDiagnosis(missing is null ? cause : $"{cause} {missing}", Messages.Sante_Fix_Repos_Gesture, "bi-box-seam", F(Words.Of(changing.Count, Messages.Sante_Fix_Repos_TargetOne, Messages.Sante_Fix_Repos_Target), changing.Count),
            changing.Count == 0 ? missing ?? Messages.Sante_Fix_Repos_None : null, Shown: Shown(rows), Repos: dto);
    }

    public async Task<OperationResult> ApplyAsync(HealthFixContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        var (datacenter, rows, _) = await ReadAsync(context.TargetId, ct);
        var changing = Changing(rows).ToList();
        if (changing.Count == 0)
            throw ApiException.InvalidState(Messages.Sante_Fix_Repos_None);
        // A repository or subscription changed since the dialog was opened: nothing is written without having been shown.
        if (!string.Equals(context.Shown, Shown(rows), StringComparison.Ordinal))
            throw ApiException.Conflict(Messages.Sante_Fix_Changed);
        await clients.EnsureArmedAsync(datacenter, context.User, OperationCodes.ForTool(ToolIds.RepositoriesSafe), ct);
        var steps = changing.Select(row => new JobStep(F(Messages.Sante_Fix_Repos_Step, row.Node),
            async (_, token) => await NodeAsync(datacenter, row, context.User, token)) { Guard = true }).ToList();
        var job = await jobs.StartAsync(ToolIds.RepositoriesSafe, F(Messages.Sante_Fix_Repos_Job, changing.Count), datacenter, context.User, steps, 1, "/health");
        return new OperationResult { Job = job, OperationNumber = job.OperationNumber };
    }

    /// <summary>One node: repositories set, apt update; apt update failed: repositories restored as before, the job stops at this node.</summary>
    private async Task<string?> NodeAsync(DatacenterRecord datacenter, Row row, AppUser user, CancellationToken ct)
    {
        var target = NodeSshRules.ReposArgument([.. row.Target!.Order(StringComparer.Ordinal)])
                     ?? throw ApiException.InvalidState(F(Messages.Sante_Fix_Repos_Refused, row.Node));
        await HealthFixScript.RunAsync(ssh, datacenter, row.Node, NodeSshCommand.Repos, user, ct, target);
        string? error;
        try
        {
            var upid = await clients.CreateWriter(datacenter, user).PostAsync($"nodes/{Uri.EscapeDataString(row.Node)}/apt/update", ct: ct);
            TaskDto? task = null;
            if (upid is not null)
            {
                await tracker.TrackAsync(datacenter, upid, F(Messages.Sante_Fix_Repos_Step, row.Node), user);
                task = await tracker.WaitAsync(upid, ct);
            }

            // Ended with warnings: the packages were read, the repositories stay.
            error = task is null || TaskExitRules.Succeeded(task.State, task.ExitStatus) ? null : task.ExitStatus ?? task.State.ToString();
        }
        catch (ApiException ex)
        {
            error = ex.Message;
        }

        if (error is null)
            return null;
        if (NodeSshRules.ReposArgument([.. row.Current.Order(StringComparer.Ordinal)]) is { } before)
            await HealthFixScript.RunAsync(ssh, datacenter, row.Node, NodeSshCommand.Repos, user, ct, before);
        throw ApiException.InvalidState(F(Messages.Sante_Fix_Repos_UpdateFailed, row.Node, error));
    }
}
