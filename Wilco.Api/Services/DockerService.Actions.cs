using Wilco.Connecteur.Ssh;
using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Entities.Validation;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

internal sealed partial class DockerService
{
    public async Task<JobDto> RunAsync(string datacenterId, int vmId, DockerActionRequest request, bool power, bool bulk, AppUser user, CancellationToken ct)
    {
        // Grouped action: several containers of the same host, a single read, one job (one step per container); through its route only.
        var names = request.Names is { Count: > 0 } list ? list.Distinct(StringComparer.Ordinal).ToList() : [request.Name];
        if (names.Count > 1 && (request.Kind != DockerTargetKind.Container || !bulk))
            throw ApiException.Validation(Messages.Error_Validation_Data);
        if (names.Select(n => DockerValidator.Name(request.Kind, n)).FirstOrDefault(e => e is not null) is { } invalid)
            throw ApiException.Validation(invalid);
        if (DockerRules.IsPower(request.Action) != power)
            throw ApiException.Validation(Messages.Error_Validation_Data);
        var retype = names.Count == 1 ? names[0] : names.Count.ToString(CultureInfo.InvariantCulture);
        if (request.Action == DockerAction.Remove && !ConfirmNameRules.Matches(request.Confirm, retype))
            throw ApiException.Validation(F(Messages.Docker_ConfirmMismatch, retype));

        var (datacenter, row, vm) = await HostAsync(datacenterId, vmId, ct);
        EnsureWritable(row, vm);
        var (containers, stacks, error) = await ReadHostAsync(row, vm, false, ct, repair: await RepairForAsync(datacenter, row, user, ct));
        if (error is not null)
            throw ApiException.InvalidState(error);
        var commands = new List<(string Name, DockerCommand Command)>();
        foreach (var name in names)
        {
            if (request.Kind == DockerTargetKind.Stack)
            {
                var stack = stacks.FirstOrDefault(s => s.Name == name) ?? throw ApiException.NotFound(F(Messages.Docker_StackUnknown, name));
                if (DockerRules.Refusal(stack, request.Action) is { } refusal)
                    throw ApiException.InvalidState(refusal);
                commands.Add((name, request.Action == DockerAction.Remove && stack.Total == 0
                    ? DockerCommands.RemoveEmptyStack(row.StacksDir, name)
                    : DockerCommands.StackAction(stack, request.Action)));
            }
            else
            {
                var container = containers.FirstOrDefault(c => c.Name == name) ?? throw ApiException.NotFound(F(Messages.Docker_ContainerUnknown, name));
                var stack = stacks.FirstOrDefault(s => s.Name == container.Stack);
                if (DockerRules.Refusal(container, request.Action, stack) is { } refusal)
                    throw ApiException.InvalidState(refusal);
                commands.Add((name, DockerCommands.ContainerAction(container.Name, request.Action, stack, container.Service)));
            }
        }

        var title = names.Count == 1 ? DockerRules.JobTitle(request.Kind, names[0], request.Action, vm) : DockerRules.BulkJobTitle(request.Action, names.Count, vm);
        await EnsureArmedAsync(datacenter, row, vm, title, AuditActions.DockerAction, user, ct);
        var steps = commands.Select(c => Step(datacenter, row, vm, request.Kind, c.Name, request.Action, c.Command, user,
            request.Action == DockerAction.Update ? ImagesOf(containers, request.Kind, c.Name) : null)).ToList();
        // "Update" of a stack first records the images in use, for "Roll back to the previous version".
        if (request.Kind == DockerTargetKind.Stack && request.Action == DockerAction.Update && names.Count == 1)
        {
            var before = new List<DockerPreviousImage>();
            var target = stacks.First(s => s.Name == names[0]);
            steps.Insert(0, SnapshotStep(row, vm, target, before));
            // The compose in place has just been applied: it becomes the reference for "compose changed".
            steps.Add(KeepPreviousStep(row, vm, target, before, user) with { OnSuccess = token => RefreshAppliedAsync(row, vm, target, user.Email, token) });
        }

        // Stack deleted: neither its applied compose nor its previous images serve a stack of the same name created afterwards.
        if (request.Kind == DockerTargetKind.Stack && request.Action == DockerAction.Remove)
            for (var i = 0; i < steps.Count; i++)
            {
                var forgotten = commands[i].Name;
                steps[i] = steps[i] with { OnSuccess = token => ForgetStackAsync(row, forgotten, token) };
            }
        return await jobs.StartAsync(ToolIds.Docker, title, datacenter, user, steps, 1, DockerRules.HostUrl(datacenter.Id, vmId));
    }

    /// <summary>
    ///     Step of an action: the command, bounded by "Docker: action duration", audited on success as on failure (non-zero code,
    ///     SSH cut, timeout, job interrupted).
    /// </summary>
    /// <summary>Images of the containers of a stack or of a container (those an update pulls).</summary>
    private static IReadOnlyList<string> ImagesOf(IEnumerable<DockerContainerDto> containers, DockerTargetKind kind, string name) =>
        [.. containers.Where(c => kind == DockerTargetKind.Stack ? c.Stack == name : c.Name == name).Select(c => c.Image).Distinct(StringComparer.Ordinal)];

    private JobStep Step(DatacenterRecord datacenter, DockerHostRow row, string vm, DockerTargetKind kind, string name, DockerAction action, DockerCommand command,
        AppUser user, IReadOnlyList<string>? updatedImages = null) =>
        new(DockerRules.JobTitle(kind, name, action, vm), async (context, token) =>
        {
            var label = DockerRules.ActionLabel(action);
            string? failure = F(Messages.Docker_Interrupted, label);
            try
            {
                failure = (await BoundedAsync(row, vm, command, label, context.AppendOutputAsync, token)).Failure;
                if (failure is null)
                    await SettleAsync(row, vm, kind, name, action, token);
            }
            finally
            {
                ForgetRead((row.DatacenterId, row.VmId));
                await audit.LogAsync(user, AuditActions.DockerAction, AuditEntityTypes.VirtualMachine, row.VmId.ToString(CultureInfo.InvariantCulture),
                    new AuditContext
                    {
                        EntityName = vm, Datacenter = datacenter, Success = failure is null,
                        Detail = AuditDetail.Of(nameof(Messages.Docker_Audit_Action), label, name, command.Script) + (failure is null ? null : AuditDetail.Of(nameof(Messages.Words_Semicolon)) + failure)
                    });
            }

            if (failure is not null)
                throw ApiException.InvalidState(failure);
            // Successful "Update": the result of "Check for updates" dates from before, the indicator of these images clears.
            if (updatedImages is not null)
                ForgetUpdates((row.DatacenterId, row.VmId), updatedImages);
            await context.ReportAsync(F(Messages.Docker_StepDone, label));
            return null;
        });

    /// <summary>
    ///     End of a successful "Stop": Docker returns before "docker ps" shows the stop; the read made at the end of the job kept
    ///     the stack "2 / 2 running" until the next background read. The host is re-read (without docker stats) until
    ///     the target has no running container left, at most for "Docker: connection timeout"; a failed read does not wait.
    /// </summary>
    private async Task SettleAsync(DockerHostRow row, string vm, DockerTargetKind kind, string name, DockerAction action, CancellationToken ct)
    {
        if (action is not (DockerAction.Stop or DockerAction.Kill))
            return;
        var until = time.GetUtcNow() + TimeSpan.FromSeconds(Math.Max(1, settings.GetInteger(DockerSettings.ConnectSeconds)));
        while (true)
        {
            var (containers, _, error) = await ReadHostAsync(row, vm, false, ct);
            if (error is not null || !DockerRules.StillRunning(containers, kind, name, action) || time.GetUtcNow() >= until)
                return;
            // One re-read per second, not a burst of SSH sessions during the whole delay.
            await Task.Delay(TimeSpan.FromSeconds(1), time, ct);
        }
    }

    /// <summary>
    ///     Command of a job bounded by "Docker: action duration": its output (null if the timeout is exceeded) and the reason of a failure
    ///     (non-zero code, SSH cut, timeout), or null. An interrupted job lets the cancellation through.
    /// </summary>
    private async Task<(DockerRun? Run, string? Failure)> BoundedAsync(DockerHostRow row, string vm, DockerCommand command, string label,
        Func<IReadOnlyList<string>, Task> onLines, CancellationToken token, DockerRepair? repair = null)
    {
        var minutes = Math.Max(1, settings.GetInteger(DockerSettings.ActionMinutes));
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromMinutes(minutes));
        try
        {
            var run = await ExecuteAsync(row, vm, command, null, onLines, limit.Token, repair: repair);
            return (run, run.Error);
        }
        catch (OperationCanceledException) when (limit.IsCancellationRequested && !token.IsCancellationRequested)
        {
            return (null, F(Messages.Docker_Timeout, label, minutes));
        }
    }

    public async Task<DockerStackFilesDto> GetFilesAsync(string datacenterId, int vmId, string stack, CancellationToken ct)
    {
        var (_, row, vm) = await HostAsync(datacenterId, vmId, ct);
        var target = await EditableStackAsync(row, vm, stack, ct);
        var run = await ExecuteAsync(row, vm, DockerCommands.ReadFiles(target), null, null, ct);
        if (run.Error is not null)
            throw ApiException.InvalidState(run.Error);
        var files = DockerOutput.Files(run.Output, target.ComposeFile) ?? throw ApiException.InvalidState(F(Messages.Docker_FilesUnreadable, stack));
        // First read of a stack never applied by the API: the file in place serves as reference for "compose changed".
        await KeepAppliedAsync(row, target, files.Compose, "", ct, onlyIfNew: true);
        return new DockerStackFilesDto { Stack = target.Name, ComposeFile = files.ComposeFile, Compose = files.Compose, Env = files.Env };
    }

    public async Task<DockerStackFilesDto> SaveFilesAsync(string datacenterId, int vmId, string stack, DockerStackFilesRequest request, AppUser user,
        CancellationToken ct)
    {
        if (DockerValidator.Files(request, settings.GetInteger(DockerSettings.FileKilobytes)) is { } invalid)
            throw ApiException.Validation(invalid);
        var (datacenter, row, vm) = await HostAsync(datacenterId, vmId, ct);
        EnsureWritable(row, vm);
        var target = await EditableStackAsync(row, vm, stack, ct, await RepairForAsync(datacenter, row, user, ct));
        await EnsureArmedAsync(datacenter, row, vm, F(Messages.Docker_Audit_Files, target.Name), AuditActions.DockerFiles, user, ct);
        var (compose, env) = (DockerComposeRules.UnixText(request.Compose), DockerComposeRules.UnixText(request.Env ?? ""));
        DockerRun? run = null;
        try
        {
            run = await ExecuteAsync(row, vm, DockerCommands.SaveFiles(target), DockerOutput.FilesInput(compose, env),
                null, ct);
        }
        finally
        {
            // Success as well as failure audited, cut or interrupted request included.
            var failure = run is null ? F(Messages.Docker_Interrupted, target.Name) : run.Exit == 4 ? Messages.Docker_ComposeRefused : run.Error;
            await audit.LogAsync(user, AuditActions.DockerFiles, AuditEntityTypes.VirtualMachine, vmId.ToString(CultureInfo.InvariantCulture),
                new AuditContext
                {
                    EntityName = vm, Datacenter = datacenter, Success = failure is null,
                    Detail = AuditDetail.Of(nameof(Messages.Docker_Audit_Files), target.Name) + (failure is null ? null : AuditDetail.Of(nameof(Messages.Words_Semicolon)) + failure)
                });
        }

        var refused = run.Exit == 4;
        if (refused)
            throw ApiException.BadRequest(Messages.Docker_ComposeRefused, run.Output);
        if (run.Error is not null)
            throw ApiException.InvalidState(run.Error);
        return new DockerStackFilesDto { Stack = target.Name, ComposeFile = target.ComposeFile, Compose = compose, Env = env };
    }

    public async Task<JobDto> CreateStackAsync(string datacenterId, int vmId, NewStackRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var name = (request.Name ?? "").Trim();
        if (DockerValidator.Name(DockerTargetKind.Stack, name) is { } badName)
            throw ApiException.Validation(badName);
        var files = new DockerStackFilesRequest { Compose = request.Compose, Env = request.Env ?? "" };
        if (DockerValidator.Files(files, settings.GetInteger(DockerSettings.FileKilobytes)) is { } invalid)
            throw ApiException.Validation(invalid);
        var (datacenter, row, vm) = await HostAsync(datacenterId, vmId, ct);
        EnsureWritable(row, vm);
        var (_, stacks, error) = await ReadHostAsync(row, vm, false, ct, repair: await RepairForAsync(datacenter, row, user, ct));
        if (error is not null)
            throw ApiException.InvalidState(error);
        if (stacks.Any(s => s.Name == name))
            throw ApiException.Conflict(F(Messages.Docker_StackExists, name, vm));
        var what = F(Messages.Docker_Audit_StackCreate, name);
        await EnsureArmedAsync(datacenter, row, vm, what, AuditActions.DockerStackCreate, user, ct);
        var (compose, env) = (DockerComposeRules.UnixText(request.Compose), DockerComposeRules.UnixText(request.Env ?? ""));

        var step = new JobStep(F(Messages.Docker_Step_StackCreate, name, vm), async (context, token) =>
        {
            DockerRun? run = null;
            // A leftover of a stack with the same name (deleted by an old version) must not show as its applied compose.
            await ForgetStackAsync(row, name, token);
            try
            {
                run = await ExecuteAsync(row, vm, DockerCommands.CreateStack(row.StacksDir, name), DockerOutput.FilesInput(compose, env),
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
            if (run.Error is null)
                await KeepAppliedAsync(row, new DockerStackDto { Name = name, ComposeFile = "compose.yaml" }, compose, user.Email, token);
            if (run.Exit == 4)
                throw ApiException.BadRequest(Messages.Docker_ComposeRefused, run.Output);
            if (run.Error is not null)
                throw ApiException.InvalidState(run.Error);
            return null;
        });
        return await jobs.StartAsync(ToolIds.NewStack, F(Messages.Docker_Job_StackCreate, name, vm), datacenter, user, [step], 1,
            DockerRules.HostUrl(datacenter.Id, vmId));
    }

    public async Task<ComposeUrlDto> FetchComposeAsync(string datacenterId, int vmId, string url, CancellationToken ct)
    {
        // Reserved to a connected Docker host (the file is read for a stack of this host).
        await HostAsync(datacenterId, vmId, ct);
        if (!Uri.TryCreate((url ?? "").Trim(), UriKind.Absolute, out var address) || address.Scheme is not ("https" or "http"))
            throw ApiException.Validation(Messages.Docker_ComposeUrl_Invalid);
        // Never an address that only targets wilco (loopback, link-local), nor the unlisted private network ("Docker: allowed private
        // addresses"): refused outright, and re-read at each connection (redirect, name that changes address) by the "ComposeClient" client.
        if (await RefusalAsync(address.DnsSafeHost, ct) is { } refusal)
            throw ApiException.Validation(refusal);
        var limit = settings.GetInteger(DockerSettings.FileKilobytes) * 1024;
        try
        {
            using var client = http.CreateClient(ComposeClient);
            client.Timeout = TimeSpan.FromSeconds(Math.Max(1, settings.GetInteger(DockerSettings.ConnectSeconds)));
            using var response = await client.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!response.IsSuccessStatusCode)
                throw ApiException.InvalidState(F(Messages.Docker_ComposeUrl_Failed, (int)response.StatusCode));
            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            var buffer = new byte[limit + 1];
            var read = 0;
            int count;
            while (read < buffer.Length && (count = await stream.ReadAsync(buffer.AsMemory(read), ct)) > 0)
                read += count;
            if (read > limit)
                throw ApiException.Validation(F(Messages.Docker_ComposeUrl_TooLarge, limit / 1024));
            return new ComposeUrlDto(System.Text.Encoding.UTF8.GetString(buffer, 0, read));
        }
        catch (HttpRequestException ex) when (Refused(ex) is { } refused)
        {
            throw ApiException.Validation(refused.Message);
        }
        catch (HttpRequestException ex)
        {
            throw ApiException.InvalidState(F(Messages.Docker_ComposeUrl_Unreachable, ex.Message));
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            throw ApiException.InvalidState(F(Messages.Docker_ComposeUrl_Unreachable, Messages.Docker_ComposeUrl_Timeout));
        }
    }

    /// <summary>Failure of a stack creation (new, or copied): interrupted, compose refused (4), name already taken (5), otherwise the command
    /// error; null: successful.</summary>
    private static string? CreationFailure(DockerRun? run, string name, string vm) =>
        run is null ? F(Messages.Docker_Interrupted, name) : run.Exit switch
        {
            0 => null,
            4 => Messages.Docker_ComposeRefused,
            5 => F(Messages.Docker_StackExists, name, vm),
            _ => run.Error
        };

    /// <summary>Refusal of a connection of the "ComposeClient" client (redirect to a refused address), wrapped by the transport.</summary>
    private static ComposeAddressRefusedException? Refused(Exception? ex)
    {
        for (; ex is not null; ex = ex.InnerException)
            if (ex is ComposeAddressRefusedException refused)
                return refused;
        return null;
    }

    /// <summary>Client of the compose.yaml read at an address: each direct connection refuses a local or unlisted private address (<see
    /// cref="ComposeHandler" />).</summary>
    internal const string ComposeClient = "docker-compose-url";

    /// <summary>
    ///     Transport of the compose.yaml read at an address: the name is resolved at each connection and an address that only targets wilco
    ///     (<see cref="DockerRules.IsFetchableAddress" />) or an unlisted private address (<see cref="DockerSettings.ComposeAllowed" />, read at
    ///     each connection) is refused, redirects included; three redirects at most. Through a proxy (system setting), the proxy is the one that
    ///     connects: only the requested address is checked, beforehand.
    /// </summary>
    internal static SocketsHttpHandler ComposeHandler(ISettingsService settings, IComposeNetwork network) => new()
    {
        MaxAutomaticRedirections = 3,
        ConnectCallback = async (context, ct) =>
        {
            var host = context.DnsEndPoint.Host;
            var addresses = await network.ResolveAsync(host, ct);
            var direct = string.Equals(context.InitialRequestMessage.RequestUri?.IdnHost, host, StringComparison.OrdinalIgnoreCase);
            var allowList = settings.GetText(DockerSettings.ComposeAllowed);
            var allowed = direct ? addresses.Where(a => Refusal(host, a, allowList) is null).ToArray() : addresses;
            if (allowed.Length == 0)
                throw new ComposeAddressRefusedException(addresses.Select(a => Refusal(host, a, allowList)).FirstOrDefault(r => r is not null)
                                                         ?? F(Messages.Docker_ComposeUrl_Local, host));
            return await network.ConnectAsync(allowed, context.DnsEndPoint.Port, ct);
        }
    };

    /// <summary>Refusal of the first address of the name that cannot be read, or null; a name not found is left to the connection.</summary>
    private async Task<string?> RefusalAsync(string host, CancellationToken ct)
    {
        try
        {
            var allowList = settings.GetText(DockerSettings.ComposeAllowed);
            return (await composeNetwork.ResolveAsync(host, ct)).Select(a => Refusal(host, a, allowList)).FirstOrDefault(r => r is not null);
        }
        catch (System.Net.Sockets.SocketException)
        {
            return null;
        }
    }

    /// <summary>Refusal of an address of the name <paramref name="host" />: loopback or link-local always, private network if not listed;
    /// null if allowed.</summary>
    private static string? Refusal(string host, System.Net.IPAddress address, string allowList) =>
        !DockerRules.IsFetchableAddress(address) ? F(Messages.Docker_ComposeUrl_Local, address)
        : DockerRules.IsPrivateAddress(address) && !DockerRules.IsAllowedPrivate(host, address, allowList) ? F(Messages.Docker_ComposeUrl_Private, host)
        : null;

    public async Task<DockerSessionDto> OpenSessionAsync(string datacenterId, int vmId, DockerTargetKind kind, string name, bool terminal, AppUser user,
        CancellationToken ct)
    {
        if (DockerValidator.Name(kind, name) is { } invalid || (terminal && kind != DockerTargetKind.Container))
            throw ApiException.Validation(DockerValidator.Name(kind, name) ?? Messages.Error_Validation_Data);
        var (datacenter, row, vm) = await HostAsync(datacenterId, vmId, ct);
        if (terminal)
            EnsureWritable(row, vm);
        var (containers, stacks, error) = await ReadHostAsync(row, vm, false, ct);
        if (error is not null)
            throw ApiException.InvalidState(error);
        DockerStackDto? stack = null;
        if (kind == DockerTargetKind.Stack)
            stack = stacks.FirstOrDefault(s => s.Name == name) ?? throw ApiException.NotFound(F(Messages.Docker_StackUnknown, name));
        else if (containers.FirstOrDefault(c => c.Name == name) is not { } container)
            throw ApiException.NotFound(F(Messages.Docker_ContainerUnknown, name));
        else if (terminal && !container.IsRunning)
            throw ApiException.InvalidState(F(Messages.Docker_NotRunning, name));

        var command = terminal ? DockerCommands.Terminal(name) : DockerCommands.Logs(kind, name, (int)settings.GetInteger(DockerSettings.LogLines), stack);
        var session = sessions.Add(new DockerSession(row.DatacenterId, vmId, user.Id, command, vm));
        if (terminal)
        {
            await audit.LogAsync(user, AuditActions.DockerTerminal, AuditEntityTypes.VirtualMachine, vmId.ToString(CultureInfo.InvariantCulture),
                new AuditContext { EntityName = vm, Datacenter = datacenter, Detail = AuditDetail.Of(nameof(Messages.Docker_Audit_Terminal), name) });
        }
        else
        {
            // Live logs: a read like a console (possible secrets), traced.
            await audit.LogAsync(user, AuditActions.DockerTerminal, AuditEntityTypes.VirtualMachine, vmId.ToString(CultureInfo.InvariantCulture),
                new AuditContext
                {
                    EntityName = vm, Datacenter = datacenter, Code = OperationCodes.DockerHostGestures.Logs(kind == DockerTargetKind.Stack),
                    Detail = AuditDetail.Of(nameof(Messages.Docker_Audit_Logs), name)
                });
        }

        return new DockerSessionDto
        {
            SessionId = session, Title = F(terminal ? Messages.Docker_Session_Terminal : Messages.Docker_Session_Logs, $"{name} · {vm}"), Interactive = terminal
        };
    }

    /// <summary>Logs or terminal session, single use and reserved to the person who opened it.</summary>
    internal DockerSession? TakeSession(string id, string userId) => sessions.Take(id, userId);

    public bool AbandonSession(string datacenterId, int vmId, string sessionId, AppUser user) => sessions.Abandon(sessionId, datacenterId, vmId, user.Id);

    /// <summary>Live logs of a session: lines handed over until cancellation (window closed); null, or the reason of a failure.</summary>
    internal async Task<string?> StreamLogsAsync(DockerSession session, Func<IReadOnlyList<string>, Task> onLines, CancellationToken ct)
    {
        var (_, row, vm) = await HostAsync(session.DatacenterId, session.VmId, ct);
        // Logs: handed over as they arrive, never kept in memory.
        var run = await ExecuteAsync(row, vm, session.Command, null, onLines, ct, keep: false);
        return run.Error;
    }

    /// <summary>Terminal of a session: SSH pseudo-terminal opened in the container; refusal (connection, host key): <see cref="ApiException" />.</summary>
    internal async Task<IDockerTerminal> OpenTerminalAsync(DockerSession session, int columns, int rows, CancellationToken ct)
    {
        var (_, row, vm) = await HostAsync(session.DatacenterId, session.VmId, ct);
        EnsureWritable(row, vm);
        try
        {
            var terminal = await shell.OpenTerminalAsync(await TargetAsync(row, ct), session.Command, columns, rows, ct);
            await PinAsync(row, terminal.HostKey, ct);
            return terminal;
        }
        catch (NodeShellHostKeyException ex)
        {
            throw ApiException.InvalidState(F(Messages.Docker_HostKeyChanged, vm, ex.Seen, row.HostKey));
        }
        catch (NodeShellUnreachableException ex)
        {
            throw ApiException.InvalidState(F(Messages.Docker_Unreachable, vm, row.Address, DockerRules.SshReason(ex.Message, row.User)));
        }
    }

    /// <summary>Stack with a known folder and compose file (host read); otherwise refusal.</summary>
    private async Task<DockerStackDto> EditableStackAsync(DockerHostRow row, string vm, string stack, CancellationToken ct, DockerRepair? repair = null)
    {
        if (DockerValidator.Stack(stack) is { } invalid)
            throw ApiException.Validation(invalid);
        var (_, stacks, error) = await ReadHostAsync(row, vm, false, ct, repair: repair);
        if (error is not null)
            throw ApiException.InvalidState(error);
        var target = stacks.FirstOrDefault(s => s.Name == stack) ?? throw ApiException.NotFound(F(Messages.Docker_StackUnknown, stack));
        return target.Editable ? target : throw ApiException.InvalidState(F(Messages.Docker_StackNoDirectory, Messages.Docker_Action_Update, stack));
    }

    /// <summary>
    ///     Arming of the VM's datacenter, re-read as for a write to Proxmox (<see cref="Proxmox.IProxmoxClientFactory.EnsureArmedAsync" />);
    ///     a refusal is audited then returned (locked).
    /// </summary>
    private async Task EnsureArmedAsync(DatacenterRecord datacenter, DockerHostRow row, string vm, string what, string action, AppUser user, CancellationToken ct)
    {
        try
        {
            await clients.EnsureArmedAsync(datacenter, user, ct);
        }
        catch (ApiException ex)
        {
            await audit.LogAsync(user, action, AuditEntityTypes.VirtualMachine, row.VmId.ToString(CultureInfo.InvariantCulture),
                new AuditContext { EntityName = vm, Datacenter = datacenter, Success = false, Detail = AuditDetail.Failure(what, ex.Message) });
            throw;
        }
    }
}

/// <summary>Logs or terminal waiting for the browser's WebSocket connection: host, person, command, VM name.</summary>
internal sealed record DockerSession(string DatacenterId, int VmId, string UserId, DockerCommand Command, string VmName)
{
    public DateTimeOffset ExpiresAt { get; init; }
}

/// <summary>
///     Pending Docker sessions: random identifier, single use, valid for a short time (setting "securite.console.validite-ouverture",
///     like the console), reserved to the person who opened it. In memory.
/// </summary>
internal sealed class DockerSessionStore(TimeProvider time, ISettingsService settings)
{
    private readonly ConcurrentDictionary<string, DockerSession> _Sessions = new(StringComparer.Ordinal);

    public string Add(DockerSession session)
    {
        var now = time.GetUtcNow();
        foreach (var expired in _Sessions.Where(s => s.Value.ExpiresAt <= now).Select(s => s.Key).ToList())
            _Sessions.TryRemove(expired, out _);
        var id = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        _Sessions[id] = session with { ExpiresAt = now + TimeSpan.FromSeconds(Math.Max(5, settings.GetInteger(SecuritySettings.ConsoleTicketSeconds))) };
        return id;
    }

    /// <summary>
    ///     Session never connected (window closed during opening): removed right away, rather than at expiry; only by
    ///     the person who opened it and for this VM.
    /// </summary>
    public bool Abandon(string id, string datacenterId, int vmId, string userId) =>
        _Sessions.TryGetValue(id, out var session) && session.UserId == userId && session.DatacenterId == datacenterId && session.VmId == vmId
        && _Sessions.TryRemove(new KeyValuePair<string, DockerSession>(id, session));

    public DockerSession? Take(string id, string userId) =>
        // Removed only after checking the person: another person does not make the owner lose the session.
        _Sessions.TryGetValue(id, out var session) && session.UserId == userId && _Sessions.TryRemove(new KeyValuePair<string, DockerSession>(id, session))
        && session.ExpiresAt > time.GetUtcNow() ? session : null;
}
