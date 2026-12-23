using Entities.Models;
using Entities.Resources;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>
///     "Run the detection" (Reports › Services › Read): starts right away the reading pass of all VMs, the one the
///     background does every 24 h (<see cref="IGuestServicesService.RefreshAllAsync" />), as a job tracked in Tasks and audited under the person's name.
///     Read-only: neither arming nor write to Proxmox. Refused if a pass is already running.
/// </summary>
public interface IServicesDetectionService
{
    /// <summary>Why the detection cannot start (a read of the VMs is running), otherwise null.</summary>
    string? Blocked { get; }

    /// <summary>Launches the pass in the background; returns the job number. Refused (409) if <see cref="Blocked" />.</summary>
    Task<ServicesDetectStartDto> StartAsync(AppUser user, CancellationToken ct);
}

internal sealed class ServicesDetectionService(
    IGuestServicesService services,
    IJobRunner jobs,
    IAuditService audit,
    IHostApplicationLifetime lifetime,
    ILogger<ServicesDetectionService> logger) : IServicesDetectionService
{
    private int _Starting;

    public string? Blocked =>
        Volatile.Read(ref _Starting) == 1 ? F(Messages.Services_Detect_Running, services.Progress.Done, services.Progress.Total)
        : services.Progress is { Running: true } progress ? F(Messages.Services_Detect_Running, progress.Done, progress.Total)
        : null;

    public async Task<ServicesDetectStartDto> StartAsync(AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(user);
        // First come, only one served: the flag covers the time to launch the job, the pass progress afterwards.
        var reason = Blocked;
        if (reason is not null || Interlocked.CompareExchange(ref _Starting, 1, 0) != 0)
            throw ApiException.Conflict(reason ?? Blocked ?? Messages.Services_Detect_Title);
        var started = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var title = Messages.Services_Detect_Title;
        var step = Messages.ReportRead_ServicesStep;
        _ = Task.Run(async () =>
        {
            try
            {
                // The flag drops as soon as the pass has started (its progress takes over) or if the job could not start.
                await jobs.RunReadAsync(title, user, [(step, token => services.RefreshAllAsync(onlyNew: false, token))], lifetime.ApplicationStopping,
                    throwOnFailure: false, ToolIds.ServicesDetect, job => started.TrySetResult(job.Id));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Services des VM : détection lancée à la main en échec");
                // Job never started: the error goes back to the caller (and the audit records the failure), never a "successful" launch without a job.
                started.TrySetException(ex);
            }
            finally
            {
                started.TrySetResult("");
                Volatile.Write(ref _Starting, 0);
            }
        }, CancellationToken.None);

        string jobId;
        try
        {
            jobId = await started.Task;
        }
        catch (Exception ex)
        {
            await audit.LogAsync(user, AuditActions.ServicesDetect, AuditEntityTypes.Job, "", new AuditContext { EntityName = title, Success = false, Details = ex.Message });
            throw;
        }

        await audit.LogAsync(user, AuditActions.ServicesDetect, AuditEntityTypes.Job, jobId, new AuditContext { EntityName = title });
        return new ServicesDetectStartDto { JobId = jobId };
    }
}
