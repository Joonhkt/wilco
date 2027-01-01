using Entities.Models;
using Entities.Resources;
using Entities.Settings;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Services;

/// <summary>
///     Move: one or more VMs from one datacenter to another. Direct link (remote_migrate, live,
///     arrival token set in Datacenters) or, without it, a common PBS (backup, restore, announced outage). A VLAN missing on
///     arrival is replaced by a chosen network, with the new address of each VM (set by cloud-init, otherwise reported as to be changed).
///     The original stays stopped at the departure, recalled (notification, email) after the set delay, never deleted on its own.
/// </summary>
public interface IRelocationService
{
    /// <summary>Plan (read-only): destinations and their path, nodes, storages, networks of the arrival and fate of each network card.</summary>
    Task<RelocationPlanDto> PlanAsync(IReadOnlyList<GuestTarget> targets, string? destinationId, string? node, CancellationToken ct);

    /// <summary>
    ///     Verdict on the new addresses (free, taken, outside the network) and on the number of each VM (free, taken, offered: derived from the IP,
    ///     the same or the
    ///     first free one) on the arrival datacenter.
    /// </summary>
    Task<RelocationCheckDto> CheckAsync(IReadOnlyList<GuestTarget> targets, RelocationIpCheckRequest request, CancellationToken ct);

    /// <summary>Checks everything again then launches the job (one step per VM, a few at a time).</summary>
    Task<JobDto> StartAsync(RelocateRequest request, AppUser user, CancellationToken ct);

    /// <summary>Moves of a job ("Move" dialog: tracking, end): those of the caller, or of a datacenter they read.</summary>
    Task<IReadOnlyList<RelocationDto>> ByJobAsync(string jobId, AppUser user, CancellationToken ct);

    /// <summary>Kept stopped VMs that the caller sees (inventory: "moved to …").</summary>
    Task<IReadOnlyList<RelocationDto>> KeptAsync(CancellationToken ct);

    /// <summary>Reminders due for the caller (header bell): kept VMs stopped for the set delay.</summary>
    Task<IReadOnlyList<RelocationDto>> RemindersAsync(AppUser user, CancellationToken ct);

    /// <summary>"Keep N more days": the reminder starts again from today (audited).</summary>
    Task<IReadOnlyList<RelocationDto>> KeepAsync(IReadOnlyList<long> ids, AppUser user, CancellationToken ct);

    /// <summary>Deletes the kept VMs (original unlocked if needed), one step per VM; the copy must be running elsewhere.</summary>
    Task<JobDto> DeleteKeptAsync(IReadOnlyList<long> ids, AppUser user, CancellationToken ct);

    /// <summary>Return: the copy stops on arrival, the original restarts at the departure; the copy becomes the kept VM.</summary>
    Task<JobDto> ReturnAsync(IReadOnlyList<long> ids, AppUser user, CancellationToken ct);

    /// <summary>
    ///     Answer to a VM stopped on an error: "Resume" (it starts again from where it stopped) or "Leave" (it stays where it
    ///     is, the rest continues). The launcher of the job, or whoever has "VM migration" on the whole departure datacenter.
    /// </summary>
    Task<JobDto> AnswerAsync(string jobId, int stepIndex, bool resume, AppUser user, CancellationToken ct);

    /// <summary>Reminder email for the kept VMs that reached their date, to whoever moved them (in their language); returns the number of emails.</summary>
    Task<int> SendRemindersAsync(CancellationToken ct);

    /// <summary>
    ///     Moves that nothing runs any more (job cancelled, cut by a restart): each one gets its end and says what to look at. The copy may go on in
    ///     Proxmox, or be half made: such a move never keeps its original, nothing is offered to be deleted.
    /// </summary>
    Task SettleAsync(CancellationToken ct);
}

internal sealed partial class RelocationService(
    IInventoryService inventory,
    IGuestOperationsService guests,
    IGuestLockWaiter locks,
    IProxmoxClientFactory clients,
    INetworkService network,
    IDatacenterRepository datacenters,
    IJobRunner jobs,
    ITaskTracker tracker,
    IArmingService arming,
    IAccessContext access,
    IRelocationStore store,
    IGuestStopStore stops,
    ISettingsService settings,
    IAuditService audit,
    INotificationService notifications,
    TimeProvider time,
    BackupListCache backupLists,
    MaintenanceRegistry maintenances,
    ILogger<RelocationService> logger) : IRelocationService
{
    /// <summary>One launch at a time: between the check "this VM is not moving" and the job known by its row, no other move may start.</summary>
    private static readonly SemaphoreSlim _Launch = new(1, 1);

    // ============================================================================ outils

    private static string SingleDatacenter(IReadOnlyList<GuestTarget> targets)
    {
        var ids = targets.Select(t => t.DatacenterId).Distinct(StringComparer.Ordinal).ToList();
        return ids.Count == 1 ? ids[0] : throw ApiException.Validation(Messages.Error_BulkMigration_OneDatacenter);
    }

    /// <summary>Starts, restores... of a VM that the nodes <paramref name="Nodes" /> remembered at <paramref name="At" /> (UPIDs).</summary>
    private sealed record Runs(DateTimeOffset At, IReadOnlySet<string> Nodes, IReadOnlySet<string> Tasks);

    /// <param name="Context">VM and its place.</param>
    /// <param name="Raw">Configuration of its next start.</param>
    /// <param name="Moved">Configuration that Proxmox copies.</param>
    private sealed record GuestPlan(GuestContext Context, IReadOnlyDictionary<string, string> Raw, IReadOnlyDictionary<string, string> Moved);

    private sealed record Route(DatacenterRecord Record, (string Source, string Target)? Pbs, RelocationDestinationDto Destination);

    private sealed record PlanContext(
        DatacenterRecord Source,
        DatacenterRecord? Destination,
        RelocationMode? Mode,
        (string Source, string Target)? Pbs,
        IReadOnlyList<NetworkVnetNetwork> Networks,
        IReadOnlyList<GuestPlan> Guests,
        RelocationPlanDto Plan);

    /// <summary>A network card on arrival: wanted bridge and tag, new address and its network, or the address it keeps.</summary>
    private sealed record NicPlan(string Key, string SourceBridge, string TargetBridge, int? TargetTag, string? NewIp, string? Network, string? Gateway,
        string? KeptIp = null);

    /// <summary>The move of a VM in progress: how far it is, to resume after an error.</summary>
    private sealed class Attempt(
        long rowId,
        DatacenterRecord source,
        DatacenterRecord destination,
        RelocationGuestDto guest,
        int targetVmId,
        RelocationMode mode,
        string? node,
        string storage,
        IReadOnlyList<NicPlan> nics,
        (string Source, string Target)? pbs,
        AppUser user)
    {
        public long RowId { get; } = rowId;
        public DatacenterRecord Source { get; } = source;
        public DatacenterRecord Destination { get; } = destination;
        public RelocationGuestDto Guest { get; } = guest;

        /// <summary>Number of the VM on arrival.</summary>
        public int TargetVmId { get; } = targetVmId;
        public RelocationMode Mode { get; } = mode;

        /// <summary>Step that follows the move, also once it is resumed.</summary>
        public JobStepContext? Followed { get; set; }
        public string? Node { get; set; } = node;
        public string Storage { get; } = storage;
        public IReadOnlyList<NicPlan> Nics { get; } = nics;
        public (string Source, string Target)? Pbs { get; } = pbs;
        public AppUser User { get; } = user;
        public bool WasRunning { get; set; }
        public bool Copied { get; set; }

        /// <summary>Last copy sent (UPID): its outcome is asked before sending another one.</summary>
        public string? CopyTask { get; set; }

        /// <summary>This move shut the original down, and did not start it again since.</summary>
        public bool Stopped { get; set; }

        /// <summary>The original as read at the start of the move: it alone is started again.</summary>
        public GuestIdentity? Original { get; set; }

        /// <summary>Why the original was left stopped: nothing proved that its number is still its own.</summary>
        public string? Unproven { get; set; }

        /// <summary>Backup of the original sent and not seen ended (UPID): the original stays stopped until its end.</summary>
        public string? BackupTask { get; set; }

        /// <summary>A copy was asked, and nothing proves that it left nothing: the VM that has its number on arrival may be that copy.</summary>
        public bool Ordered { get; set; }

        /// <summary>The answer to the copy was lost: it may be running.</summary>
        public bool CopyLost { get; set; }

        /// <summary>The copy was seen whole on arrival (same machine, every disk), original stopped: a later failure keeps the original.</summary>
        public bool Whole { get; set; }

        /// <summary>When the copy was last seen whole, the original not started since that copy: a later start of the original counts from there.</summary>
        public DateTimeOffset? ComparedAt { get; set; }

        /// <summary>What the original had already run when its copy was taken.</summary>
        public Runs? Before { get; set; }
        public bool Failed { get; set; }
    }
}

/// <summary>Reminders of kept stopped VMs: looked for at the set interval, one email per move that reached its date.</summary>
internal sealed class RelocationReminderScheduler(IRelocationService relocations, ISettingsService settings, TimeProvider time,
    ILogger<RelocationReminderScheduler> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(TimeSpan.FromMinutes(Math.Max(1, settings.GetInteger(OperationsSettings.RelocationReminderPollMinutes))), time, stoppingToken);
                await relocations.SettleAsync(stoppingToken);
                var sent = await relocations.SendRemindersAsync(stoppingToken);
                if (sent > 0)
                    logger.LogInformation("Déménager : {Count} rappel(s) envoyé(s)", sent);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Déménager : rappels non lus, nouvel essai à la prochaine passe");
            }
        }
    }
}
