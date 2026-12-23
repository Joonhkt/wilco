using Wilco.Connecteur.Bmc;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>Last screen capture of a step: the image (PNG or JPEG), its type and its time.</summary>
public sealed record JobStepScreen(byte[] Image, string ContentType, DateTimeOffset At);

/// <summary>
///     Last screen capture of each step, in memory (the next one overwrites it); kept as long as its job is in memory, forgotten afterwards.
///     Served by the API only to whoever sees the job (same rule as its output).
/// </summary>
public sealed class JobStepScreens(IJobRunner jobs)
{
    private readonly ConcurrentDictionary<(string JobId, int Index), JobStepScreen> _Screens = new();

    public void Put(string jobId, int index, JobStepScreen screen)
    {
        _Screens[(jobId, index)] = screen;
        foreach (var key in _Screens.Keys.Where(k => k.JobId != jobId && jobs.Get(k.JobId) is null))
            _Screens.TryRemove(key, out _);
    }

    public JobStepScreen? Get(string jobId, int index) =>
        _Screens.TryGetValue((jobId, index), out var screen) && jobs.Get(jobId) is not null ? screen : null;
}

/// <summary>
///     Server screen during a maintenance wait (shutdown, return): captured by its management card every
///     "maintenance.ecran.intervalle" seconds, iDRAC (Dell) only, through <see cref="IRedfishClient.PostAsync" /> (arming veto, in the name
///     of the job launcher). A refusal or a silent card never fails the wait: a line says so in the step output. Audited
///     once per step (first capture, or first refusal), like the other card actions.
/// </summary>
internal sealed class NodeScreenCapture(
    NodeFirmwareSteps firmwares,
    IRedfishClient redfish,
    IAuditService audit,
    JobStepScreens screens,
    ISettingsService settings,
    TimeProvider time,
    ILogger<NodeScreenCapture> logger)
{
    /// <summary>Captures until cancellation (end of the step); never throws.</summary>
    public async Task RunAsync(DatacenterRecord datacenter, string node, AppUser user, JobStepContext context, CancellationToken ct)
    {
        try
        {
            await LoopAsync(datacenter, node, user, context, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // End of the step.
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Capture de l'écran de {Node} arrêtée", node);
        }
    }

    private async Task LoopAsync(DatacenterRecord datacenter, string node, AppUser user, JobStepContext context, CancellationToken ct)
    {
        var row = await firmwares.CardAsync(datacenter.Id, node, ct);
        if (row is null || !NodeReturnRules.ShowsScreen(row.Kind))
        {
            await context.AppendOutputAsync([Messages.Maintenance_Screen_Unavailable]);
            return;
        }

        RedfishTarget target;
        try
        {
            target = firmwares.Target(datacenter, row);
        }
        catch (ApiException ex)
        {
            await context.AppendOutputAsync([F(Messages.Maintenance_Screen_Failed, ex.Message)]);
            return;
        }

        var path = NodeReturnRules.DellScreenPath;
        var audited = false;
        string? shown = null;
        while (true)
        {
            var stopwatch = Stopwatch.StartNew();
            var auditContext = new AuditContext { EntityName = node, Datacenter = datacenter };
            string? problem = null;
            try
            {
                RedfishReply reply;
                try
                {
                    reply = await CaptureAsync(target, path, user, ct);
                }
                catch (RedfishException ex) when (ex.Status == HttpStatusCode.NotFound && path == NodeReturnRules.DellScreenPath)
                {
                    // Recent firmware: the action is under Managers/…/Oem.
                    path = NodeReturnRules.DellScreenOemPath;
                    reply = await CaptureAsync(target, path, user, ct);
                }

                var image = NodeReturnRules.Screenshot(reply.Body) ?? throw new RedfishException(F(Messages.Hardware_Unreadable, node, path));
                var first = screens.Get(context.JobId, context.StepIndex) is null;
                screens.Put(context.JobId, context.StepIndex, new JobStepScreen(image, NodeReturnRules.ImageType(image)!, time.GetUtcNow()));
                if (first)
                    await context.AppendOutputAsync([F(Messages.Maintenance_Screen_Started, Interval().TotalSeconds)]);
                if (!audited)
                {
                    audited = true;
                    await audit.LogAsync(user, AuditActions.NodeScreen, AuditEntityTypes.Node, node, auditContext with
                    {
                        Duration = stopwatch.Elapsed, Detail = AuditDetail.Of(nameof(Messages.AuditText_Hw_Screen), NodeHardwareRules.KindName(row.Kind), row.Address)
                    });
                }
            }
            catch (Exception ex) when (ex is RedfishException or ApiException)
            {
                // Arming expired (veto), account refused, card unreachable: no image, the wait continues.
                problem = ex.Message;
                if (!audited)
                {
                    audited = true;
                    await audit.LogAsync(user, AuditActions.NodeScreen, AuditEntityTypes.Node, node, auditContext.Failed(ex.Message, stopwatch.Elapsed));
                }
            }

            if (problem is not null && problem != shown)
                await context.AppendOutputAsync([F(Messages.Maintenance_Screen_Failed, problem)]);
            shown = problem;
            await Task.Delay(Interval(), time, ct);
        }
    }

    private Task<RedfishReply> CaptureAsync(RedfishTarget target, string path, AppUser user, CancellationToken ct) =>
        redfish.PostAsync(target, path, new Dictionary<string, string> { ["FileType"] = "ServerScreenShot" }, user, ct);

    private TimeSpan Interval() => TimeSpan.FromSeconds(Math.Max(5, settings.GetInteger(MaintenanceSettings.ScreenSeconds)));
}
