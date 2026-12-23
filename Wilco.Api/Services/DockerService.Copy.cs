using System.Globalization;
using Entities.Constants;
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

/// <summary>
///     "Copy to another host": the stack recreated on the destination host (folder, files reviewed, volumes
///     created empty at startup), images pulled, started; a job, arming of the destination datacenter. The source stack is not touched.
/// </summary>
internal sealed partial class DockerService
{
    public async Task<JobDto> CopyStackAsync(string datacenterId, int vmId, DockerStackCopyRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var name = (request.Name ?? "").Trim();
        if (DockerValidator.Name(DockerTargetKind.Stack, name) is { } badName)
            throw ApiException.Validation(badName);
        if (DockerValidator.Stack(request.Stack) is { } badStack)
            throw ApiException.Validation(badStack);
        var files = new DockerStackFilesRequest { Compose = request.Compose, Env = request.Env ?? "" };
        if (DockerValidator.Files(files, settings.GetInteger(DockerSettings.FileKilobytes)) is { } invalid)
            throw ApiException.Validation(invalid);
        if (request.FromDatacenterId == datacenterId && request.FromVmId == vmId)
            throw ApiException.Validation(Messages.Docker_Copy_SameHost);

        // Source: a connected host, in the person's scope (Configuration permission), where the stack exists. Out of their view (datacenter
        // or VM from elsewhere): the answer of a host not connected, without its name (no oracle).
        var read = access.Scope(Capabilities.Infrastructure);
        if (!read.TouchesDatacenter(request.FromDatacenterId))
            throw ApiException.NotFound(F(Messages.Docker_HostUnknown, request.FromVmId));
        var source = await inventory.GetDatacenterAsync(request.FromDatacenterId, ct);
        var sourceGuest = (await GuestsAsync(source, ct))?.FirstOrDefault(g => g.VmId == request.FromVmId);
        if (!(sourceGuest is null ? read.CoversDatacenter(source.Id) : read.CoversGuest(source.Id, request.FromVmId, sourceGuest.Pool)))
            throw ApiException.NotFound(F(Messages.Docker_HostUnknown, request.FromVmId));
        var (_, sourceRow, sourceVm) = await HostAsync(source, request.FromVmId, ct);
        var scope = access.Scope(Capabilities.VmConfig);
        if (!(sourceGuest is null ? scope.CoversDatacenter(source.Id) : scope.CoversGuest(source.Id, request.FromVmId, sourceGuest.Pool)))
            throw ApiException.Forbidden(F(Messages.Roles_Error_FunctionDenied, FunctionCatalog.Find(Capabilities.VmConfig)?.Label ?? Capabilities.VmConfig, sourceVm));
        var (_, sourceStacks, sourceError) = await ReadHostAsync(sourceRow, sourceVm, false, ct);
        if (sourceError is not null)
            throw ApiException.InvalidState(sourceError);
        if (sourceStacks.All(s => s.Name != request.Stack))
            throw ApiException.NotFound(F(Messages.Docker_StackUnknown, request.Stack));

        // Destination: the name must be free (otherwise refusal), arming of its datacenter.
        var (datacenter, row, vm) = await HostAsync(datacenterId, vmId, ct);
        EnsureWritable(row, vm);
        var (_, stacks, error) = await ReadHostAsync(row, vm, false, ct, repair: await RepairForAsync(datacenter, row, user, ct));
        if (error is not null)
            throw ApiException.InvalidState(error);
        if (stacks.Any(s => s.Name == name))
            throw ApiException.Conflict(F(Messages.Docker_StackExists, name, vm));
        var what = F(Messages.Docker_Audit_StackCopy, request.Stack, sourceVm, name);
        await EnsureArmedAsync(datacenter, row, vm, what, AuditActions.DockerStackCreate, user, ct);

        var (compose, env) = (DockerComposeRules.UnixText(request.Compose), DockerComposeRules.UnixText(request.Env ?? ""));
        var directory = $"{row.StacksDir.TrimEnd('/')}/{name}";
        var copy = new JobStep(F(Messages.Docker_Step_CopyFiles, directory, vm), async (context, token) =>
        {
            DockerRun? run = null;
            try
            {
                run = await ExecuteAsync(row, vm, DockerCommands.CopyStack(row.StacksDir, name), DockerOutput.FilesInput(compose, env),
                    lines => context.AppendOutputAsync(lines), token);
            }
            finally
            {
                var failure = CreationFailure(run, name, vm);
                await audit.LogAsync(user, AuditActions.DockerStackCreate, AuditEntityTypes.VirtualMachine, vmId.ToString(CultureInfo.InvariantCulture),
                    new AuditContext { EntityName = vm, Datacenter = datacenter, Success = failure is null,
                        Detail = failure is null ? what : AuditDetail.Failure(what, failure) });
            }

            if (run.Exit == 5)
                throw ApiException.Conflict(F(Messages.Docker_StackExists, name, vm));
            if (run.Exit == 4)
                throw ApiException.BadRequest(Messages.Docker_ComposeRefused, run.Output);
            if (run.Error is not null)
                throw ApiException.InvalidState(run.Error);
            return null;
        });

        var target = new DockerStackDto { Name = name, Directory = directory, ComposeFile = "compose.yaml", ConfigFiles = [$"{directory}/compose.yaml"] };
        var (pull, up) = DockerCommands.Apply(target);
        var steps = new List<JobStep>
        {
            copy,
            Step(datacenter, row, vm, DockerTargetKind.Stack, name, DockerAction.Update, pull, user) with { Label = F(Messages.Docker_Step_Pull, name) }
        };
        if (request.Start)
        {
            steps.Add(Step(datacenter, row, vm, DockerTargetKind.Stack, name, DockerAction.Start, up, user) with
            {
                Label = F(Messages.Docker_Step_CopyStart, name), OnSuccess = token => KeepAppliedAsync(row, target, compose, user.Email, token)
            });
        }

        return await jobs.StartAsync(ToolIds.StackCopy, F(Messages.Docker_Job_Copy, request.Stack, sourceVm, name, vm), datacenter, user, steps, 1,
            DockerRules.HostUrl(datacenter.Id, vmId));
    }
}
