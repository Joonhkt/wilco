using System.Diagnostics;
using System.Globalization;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Entities.Validation;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>Single command and logs of a Docker container for the MCP server: same limits and same audit as the free command of a VM.</summary>
internal sealed partial class DockerService
{
    public async Task<GuestCommandResultDto> ExecAsync(string datacenterId, int vmId, string container, string command, AppUser user, CancellationToken ct)
    {
        var maxCommand = settings.GetInteger(GuestCommandSettings.MaxCommandBytes);
        if ((DockerValidator.Name(DockerTargetKind.Container, container) ?? GuestCommandRules.Problem(command, maxCommand)) is { } invalid)
            throw ApiException.Validation(invalid);
        var (datacenter, row, vm) = await HostAsync(datacenterId, vmId, ct);
        EnsureWritable(row, vm);
        var shown = GuestCommandRules.TruncateUtf8(command, maxCommand);
        // Arming first: refused, nothing is run (the refusal is audited).
        await EnsureArmedAsync(datacenter, row, vm, F(Messages.Docker_Audit_Exec, container, shown), AuditActions.DockerTerminal, user, ct);
        var (containers, _, error) = await ReadHostAsync(row, vm, false, ct, repair: await RepairForAsync(datacenter, row, user, ct));
        if (error is not null)
            throw ApiException.InvalidState(error);
        var found = containers.FirstOrDefault(c => c.Name == container) ?? throw ApiException.NotFound(F(Messages.Docker_ContainerUnknown, container));
        if (!found.IsRunning)
            throw ApiException.InvalidState(F(Messages.Docker_NotRunning, container));

        var seconds = settings.GetInteger(GuestCommandSettings.MaxSeconds);
        var maxOutput = (int)Math.Clamp(settings.GetInteger(GuestCommandSettings.MaxOutputBytes), 1, GuestCommandRules.MaxOutputBytes);
        var started = Stopwatch.GetTimestamp();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        // The timeout in the container stops the command at "seconds" and returns 124 with its output; the API only waits for the extra margin.
        limit.CancelAfter(GuestCommandRules.ApiDeadline(seconds));
        DockerRun? run = null;
        var timedOut = false;
        try
        {
            run = await ExecuteAsync(row, vm, DockerCommands.Exec(container, command, seconds), null, null, limit.Token);
        }
        catch (OperationCanceledException) when (limit.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            timedOut = true;
        }
        finally
        {
            var failure = timedOut ? F(Messages.GuestCommand_NoAnswer, seconds) : run is null ? F(Messages.Docker_Interrupted, shown) : DockerRules.IsTransportFailure(run.Exit, run.Error) ? run.Error : null;
            await audit.LogAsync(user, AuditActions.DockerTerminal, AuditEntityTypes.VirtualMachine, vmId.ToString(CultureInfo.InvariantCulture),
                new AuditContext
                {
                    EntityName = vm, Datacenter = datacenter, Success = failure is null,
                    Detail = AuditDetail.Of(nameof(Messages.Docker_Audit_Exec), container, shown)
                             + (run is null ? "" : AuditDetail.Of(nameof(Messages.Docker_Audit_ExecExit), run.Exit)) + (failure is null ? null : AuditDetail.Of(nameof(Messages.Words_Semicolon)) + failure)
                });
        }

        if (run is { Error: { } runError } && DockerRules.IsTransportFailure(run.Exit, runError))
            throw ApiException.InvalidState(runError);
        var text = run?.Output ?? "";
        // Bound in bytes, cut in bytes (accented or CJK text exceeded the bound without being cut).
        var truncated = System.Text.Encoding.UTF8.GetByteCount(text) > maxOutput;
        if (truncated)
            text = GuestCommandRules.Utf8Head(text, maxOutput);
        return new GuestCommandResultDto
        {
            Target = $"{container} · {vm}", ExitCode = timedOut ? GuestCommandRules.TimeoutExitCode : run?.Exit,
            TimedOut = GuestCommandRules.TimedOut(timedOut, run?.Exit), Output = text, Truncated = truncated,
            Seconds = Math.Round(Stopwatch.GetElapsedTime(started).TotalSeconds, 1)
        };
    }

    public async Task<string> LogsAsync(string datacenterId, int vmId, string container, int? lines, AppUser user, CancellationToken ct, long? sinceSeconds = null)
    {
        if (DockerValidator.Name(DockerTargetKind.Container, container) is { } invalid)
            throw ApiException.Validation(invalid);
        var (datacenter, row, vm) = await HostAsync(datacenterId, vmId, ct);
        var defaultLines = (int)settings.GetInteger(DockerSettings.LogLines);
        var tail = Math.Clamp(lines ?? defaultLines, 1, Math.Max(1, defaultLines) * 10);
        // Logs page: with the time of each line, over the requested period.
        var command = sinceSeconds is { } since ? DockerCommands.LogsSince(container, lines ?? tail, since) : DockerCommands.LogsOnce(container, tail);
        var run = await ExecuteAsync(row, vm, command, null, null, ct);
        // A read like a console (possible secrets): traced, failure included.
        await audit.LogAsync(user, AuditActions.DockerTerminal, AuditEntityTypes.VirtualMachine, vmId.ToString(CultureInfo.InvariantCulture),
            new AuditContext
            {
                EntityName = vm, Datacenter = datacenter, Code = OperationCodes.DockerHostGestures.Logs(false), Success = !DockerRules.IsTransportFailure(run.Exit, run.Error),
                Detail = AuditDetail.Of(nameof(Messages.Docker_Audit_Logs), container)
            });
        if (run.Error is { } error && DockerRules.IsTransportFailure(run.Exit, error))
            throw ApiException.InvalidState(error);
        var maxOutput = (int)Math.Clamp(settings.GetInteger(GuestCommandSettings.MaxOutputBytes), 1, GuestCommandRules.MaxOutputBytes);
        return GuestCommandRules.Utf8Tail(run.Output, maxOutput);
    }
}
