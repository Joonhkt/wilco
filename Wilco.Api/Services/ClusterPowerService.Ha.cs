using System.Text.Json;
using Entities.Models;
using Entities.Resources;
using Entities.Settings;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>
///     HA disarmed during the full shutdown (no. 30, PVE 9.1: disarm-ha in "freeze" mode, then arm-ha). Invariants: disarmed only if the
///     quorum is not at risk (quorate, all nodes online), otherwise refusal stated and the usual wait for the HA agents; the intent is noted in
///     the database BEFORE the write, so that the restart or forgetting always re-arms it; re-armed only when quorate; audited (success and
///     failure).
/// </summary>
internal sealed partial class ClusterPowerService
{
    /// <summary>HA state ("fencing" item); null: PVE before 9.1 or unreadable.</summary>
    private async Task<string?> ArmedStateAsync(DatacenterRecord datacenter, CancellationToken ct) =>
        await HaStatusAsync(datacenter, ct) is { } status ? HaFencingRules.ArmedState(status) : null;

    private async Task<JsonElement?> HaStatusAsync(DatacenterRecord datacenter, CancellationToken ct)
    {
        try
        {
            return await clients.CreateReader(datacenter).GetAsync<JsonElement>("cluster/ha/status/current", ct: ct);
        }
        catch (ApiException)
        {
            return null;
        }
    }

    /// <summary>Disarming is offered: HA armed (PVE 9.1+) with at least one resource.</summary>
    private async Task<bool> HaOfferedAsync(DatacenterRecord datacenter, CancellationToken ct) =>
        await HaStatusAsync(datacenter, ct) is { } status && HaFencingRules.Offered(status);

    /// <summary>Quorum not at risk (quorate, all nodes online), read again just now.</summary>
    private async Task<bool> QuorumSafeAsync(DatacenterRecord datacenter, CancellationToken ct)
    {
        try
        {
            var status = await clients.CreateReader(datacenter).GetAsync<List<PveClusterStatusItem>>("cluster/status", ct: ct);
            var nodes = status.Where(s => s.Type == "node").ToList();
            var quorate = status.FirstOrDefault(s => s.Type == "cluster")?.Quorate is { } q ? q == 1 : (bool?)null;
            return HaFencingRules.MayDisarm(quorate, nodes.Count(n => n.Online == 1), nodes.Count);
        }
        catch (ApiException)
        {
            return false;
        }
    }

    /// <summary>
    ///     Disarms HA: refused (step skipped, reason stated) if the quorum is at any risk; otherwise intent noted, disarm-ha in "freeze",
    ///     then "disarmed" state awaited.
    /// </summary>
    private async Task<string?> DisarmHaAsync(PowerRun run, JobStepContext context, CancellationToken ct)
    {
        if (!await QuorumSafeAsync(run.Datacenter, ct))
            throw new JobStepSkippedException(Messages.ClusterPower_HaDisarmRefused);
        if (await ArmedStateAsync(run.Datacenter, ct) == HaFencingRules.Disarmed)
        {
            await SaveHaDisarmedAsync(run.Datacenter.Id, true, ct);
            run.HaDisarmed = true;
            await context.ReportAsync(Messages.ClusterPower_HaAlreadyDisarmed);
            return null;
        }

        await SaveHaDisarmedAsync(run.Datacenter.Id, true, ct);
        await HaWriteAsync(run, "cluster/ha/status/disarm-ha", [new("resource-mode", "freeze")], AuditActions.HaDisarm, Messages.ClusterPower_HaDisarmAudit, ct);
        run.HaDisarmed = true;
        var limit = TimeSpan.FromMinutes(settings.GetInteger(MaintenanceSettings.SshHaMinutes));
        await waiter.WaitAsync(context, limit, F(Messages.ClusterPower_HaTimeout, (int)limit.TotalMinutes),
            async t => (await ArmedStateAsync(run.Datacenter, t) == HaFencingRules.Disarmed, Messages.ClusterPower_HaDisarmWaiting), ct);
        await context.ReportAsync(Messages.ClusterPower_HaDisarmed);
        return null;
    }

    /// <summary>Restart: HA disarmed by the shutdown is re-armed (quorum regained first, previous step), "armed" state awaited.</summary>
    private async Task<string?> ArmHaAsync(PowerRun run, JobStepContext context, CancellationToken ct)
    {
        await ArmNowAsync(run, ct);
        var limit = TimeSpan.FromMinutes(settings.GetInteger(MaintenanceSettings.SshHaMinutes));
        await waiter.WaitAsync(context, limit, F(Messages.ClusterPower_HaTimeout, (int)limit.TotalMinutes),
            async t => (HaFencingRules.BackArmed(await ArmedStateAsync(run.Datacenter, t)), Messages.ClusterPower_HaArmWaiting), ct);
        await context.ReportAsync(Messages.ClusterPower_HaArmed);
        return null;
    }

    /// <summary>arm-ha if HA is still disarmed (only when quorate); the intent is erased once re-armed.</summary>
    private async Task ArmNowAsync(PowerRun run, CancellationToken ct)
    {
        // Unreadable state (new reading failed just after the quorum returned): refusal stated, the intent stays noted for resuming or forgetting.
        var needed = HaFencingRules.ArmNeeded(await ArmedStateAsync(run.Datacenter, ct))
                     ?? throw ApiException.InvalidState(Messages.ClusterPower_HaUnreadable);
        if (needed)
        {
            var quorate = (await clients.CreateReader(run.Datacenter).GetAsync<List<PveClusterStatusItem>>("cluster/status", ct: ct))
                .FirstOrDefault(s => s.Type == "cluster")?.Quorate == 1;
            if (!quorate)
                throw ApiException.InvalidState(Messages.ClusterPower_HaArmNoQuorum);
            await HaWriteAsync(run, "cluster/ha/status/arm-ha", [], AuditActions.HaArm, Messages.ClusterPower_HaArmAudit, ct);
        }
        await SaveHaDisarmedAsync(run.Datacenter.Id, false, ct);
    }

    private async Task HaWriteAsync(PowerRun run, string path, IReadOnlyList<KeyValuePair<string, string?>> form, string action, string details, CancellationToken ct)
    {
        var context = new AuditContext { EntityName = F(Messages.ClusterPower_AuditEntity, run.Datacenter.Name), Datacenter = run.Datacenter, Details = details };
        try
        {
            var upid = await clients.CreateWriter(run.Datacenter, run.User).PostAsync(path, form, ct);
            await audit.LogAsync(run.User, action, AuditEntityTypes.Datacenter, run.Datacenter.Id, context with { Upid = upid });
        }
        catch (ApiException ex)
        {
            await audit.LogAsync(run.User, action, AuditEntityTypes.Datacenter, run.Datacenter.Id, context.Failed(ex.Message));
            throw;
        }
    }

    private async Task SaveHaDisarmedAsync(string datacenterId, bool disarmed, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        if (await db.ClusterPowerOffs.FirstOrDefaultAsync(r => r.DatacenterId == datacenterId, ct) is not { } row)
            return;
        row.HaDisarmed = disarmed;
        await db.SaveChangesAsync(ct);
    }
}
