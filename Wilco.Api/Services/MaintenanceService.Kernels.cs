using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Exceptions;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>
///     "Kernels and /boot" step just before apt ("otherwise /boot/efi fills up and the installation of the new one
///     fails"): update through the SSH key only (wilco does not hold root with Semaphore, the console or by hand). If a location lacks
///     space, the old kernels are purged ("kernel-purge": never the running one, the most recent or the pinned one). The step never blocks: apt
///     decides.
/// </summary>
internal sealed partial class MaintenanceService
{
    /// <summary>
    ///     The step, or null if the update does not go through the SSH key, installs no kernel (chosen packages alone) or if the setting
    ///     maintenance.noyaux.purger is off.
    /// </summary>
    private JobStep? KernelsStep(MaintenanceRun run) =>
        run.UpdateMode == MaintenanceUpdateMode.Ssh && (run.Request.Packages.Count == 0 || run.Request.Packages.Any(PackageListRules.IsKernel)) && settings.GetBoolean(BootSettings.PurgeBeforeUpdate)
            ? new JobStep(F(Messages.Maintenance_Step_Kernels, run.Node), (context, token) => KernelsAsync(run, context, token))
            : null;

    private async Task<string?> KernelsAsync(MaintenanceRun run, JobStepContext context, CancellationToken ct)
    {
        var minMb = settings.GetInteger(BootSettings.MinFreeMb);
        var (facts, error) = await NodeBootService.ReadAsync(ssh, run.Datacenter, run.Node, ct);
        // Script from before "boot-facts" (first maintenance after its update): apt would replace it just after (modifying command); it
        // is replaced here first (armed, audited), otherwise the purge would never happen at the maintenance that installs the new kernel.
        // Under a passkey, the signature does not cover a new script: the step only says so.
        if (facts is null && !ssh.ArmedByPasskey(run.Datacenter)
            && await HealthFixScript.OutdatedAsync(ssh, run.Datacenter.Id, [run.Node], NodeSshRules.MinVersion(NodeSshCommand.BootFacts), ct) is { Count: > 0 } outdated)
        {
            try
            {
                await HealthFixScript.UpdateAsync(ssh, run.Datacenter.Id, outdated, run.User, ct);
                (facts, error) = await NodeBootService.ReadAsync(ssh, run.Datacenter, run.Node, ct);
            }
            catch (ApiException ex)
            {
                error = (LocalText)ex.Message;
            }
        }

        if (facts is null)
        {
            context.Warn(F(Messages.Maintenance_Kernels_Unread, run.Node, error?.ToString().TrimEnd('.', ' ')));
            return null;
        }

        if (NodeBootRules.Short(facts, minMb).Count == 0)
        {
            await context.ReportAsync(F(Messages.Maintenance_Kernels_Fine, InventoryFigures.Size((facts.BootFreeKb ?? 0) * 1024), NodeBootRules.KernelCount(facts)));
            return null;
        }

        if (NodeBootRules.Purgeable(facts).Count > 0)
        {
            NodeSshRun purge;
            try
            {
                purge = await ssh.RunAsync(run.Datacenter, run.Node, NodeSshCommand.KernelPurge, run.User, lines => context.AppendOutputAsync(lines), ct);
            }
            catch (ApiException ex)
            {
                // Arming dropped in the meantime: the update is attempted anyway, apt will say if space is lacking.
                purge = new NodeSshRun(false, ex.Message, null);
            }

            if (!purge.Success)
            {
                context.Warn(F(Messages.Maintenance_Kernels_Failed, run.Node, purge.Error?.TrimEnd('.', ' ')));
                return null;
            }

            await context.ReportAsync(F(Messages.Maintenance_Kernels_Purged, NodeSshRules.OutputNumber(purge.Output, "purged") ?? 0, run.Node));
            (facts, _) = await NodeBootService.ReadAsync(ssh, run.Datacenter, run.Node, ct);
            if (facts is null || NodeBootRules.Short(facts, minMb).Count == 0)
                return null;
        }

        var still = NodeBootRules.Short(facts, minMb)[0];
        context.Warn(F(Messages.Maintenance_Kernels_StillShort, run.Node, InventoryFigures.Size((still.FreeKb ?? 0) * 1024), still.Name,
            InventoryFigures.Size(NodeBootRules.NeededKb(facts, minMb) * 1024)));
        return null;
    }
}
