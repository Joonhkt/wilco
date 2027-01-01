using System.Globalization;
using System.Text.Json;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>Steps of the job of a ready-to-use template: each one an action, through the arming veto, audited, "Retry" resumes at it.</summary>
internal sealed partial class ReadyTemplateService
{
    /// <summary>Machine the job works on: confirmed at launch (the VM itself) or at the first step that follows its creation (copy, new VM).</summary>
    private sealed class Machine
    {
        public GuestIdentity? Identity { get; set; }
    }

    // Steps that name no machine yet (image, ISOs, creation), or that only touch a file.
    private static bool ActsOnMachine(ReadyStepKind kind) => kind is not (ReadyStepKind.Reuse or ReadyStepKind.Download or ReadyStepKind.Create or ReadyStepKind.Clone
        or ReadyStepKind.Virtio or ReadyStepKind.Answer or ReadyStepKind.CreateWindows or ReadyStepKind.AnswerCleanup);

    /// <summary>Right before an action: still the machine of the job under this number (another one: refused; gone: not found).</summary>
    private async Task EnsureMachineAsync(Machine machine, DatacenterRecord dc, int vmId, CancellationToken ct)
    {
        machine.Identity ??= await guests.CaptureIdentityAsync(dc.Id, vmId, ct);
        if (await guests.EnsureSameGuestAsync(machine.Identity, ct) == GuestIdentityMatch.Gone)
            throw ApiException.NotFound(F(Messages.Error_Guest_NotFound, vmId, dc.Name));
    }

    private JobStep Step(ReadyStepKind kind, Target target, ReadyTemplateRequest request, AppUser user, Machine machine)
    {
        var label = target.Review.Steps[target.Plan.ToList().IndexOf(kind)].Label;
        var dc = target.Datacenter;
        var vmId = target.Review.VmId;
        var name = target.Review.Name;
        // Each step is a precondition: a failure stops the job (never a template made from an uncleaned copy); "Retry" resumes at it.
        var step = kind switch
        {
            ReadyStepKind.Reuse => new JobStep(label, _ => Task.FromResult<string?>(null)),
            ReadyStepKind.Download => new JobStep(label, token => DownloadImageAsync(target, request.Node, user, token)) { Guard = true },
            ReadyStepKind.Create => new JobStep(label, async token => (await guests.CreateVmAsync(dc.Id, request.Node, ImageValues(target, request), user, token)).Upid)
            {
                Guard = true
            },
            ReadyStepKind.Clone => new JobStep(label, async token => (await guests.CloneAsync(dc.Id, target.Source!.Guest.VmId,
                new CloneRequest { Name = name, VmId = vmId, Storage = request.Storage is { Length: > 0 } s ? s : null }, user, token)).Upid,
                // Copy marked from its creation: only a VM carrying the mark can be deleted by "Undo".
                async token => await guests.ConfigureAsync(dc.Id, vmId,
                    new Dictionary<string, string?> { ["description"] = ReadyTemplateRules.CopyMark(target.Source!.Guest.VmId) }, AuditActions.CloudInit,
                    ReadyTemplateRules.CopyMark(target.Source!.Guest.VmId), user, token)) { Guard = true },
            ReadyStepKind.Drives => new JobStep(label, token => DrivesAsync(target, request, user, token)) { Guard = true },
            ReadyStepKind.User => new JobStep(label, async token => (await guests.ConfigureAsync(dc.Id, vmId, UserValues(target.Review.User, request.SshKey),
                AuditActions.CloudInit, $"ciuser={target.Review.User}" + (string.IsNullOrWhiteSpace(request.SshKey) ? "" : ", sshkeys : 1 clé"), user, token)).Upid),
            ReadyStepKind.Snippet => new JobStep(label, (context, token) => SnippetAsync(dc, request.Node, vmId, user, context, token)),
            ReadyStepKind.Clean => new JobStep(label, (context, token) => CleanAsync(target, vmId, name, user, context, token)),
            ReadyStepKind.Stop or ReadyStepKind.Start => new JobStep(label, async token =>
                (await guests.PowerAsync(dc.Id, vmId, kind == ReadyStepKind.Stop ? PowerAction.Shutdown : PowerAction.Start, user, token)).Upid),
            ReadyStepKind.Manual => JobStep.ManualAction(label,
                new JobManualAction(F(Messages.Ready_Manual_Cloudbase, name), settings.GetText(ModelesSettings.CloudbaseUrl), CanSkip: false)
                {
                    // Another machine under the number is never "the VM, now stopped".
                    Detect = async token => !(await guests.LiveStateAsync(dc.Id, vmId, token)).Running
                                            && await guests.EnsureSameGuestAsync(machine.Identity, token) == GuestIdentityMatch.Same
                }),
            ReadyStepKind.Virtio => new JobStep(label, token => WriteAsync(dc, user, AuditActions.IsoUpload, target.Drivers!.FileName,
                $"{IsoRules.ForAudit(target.Drivers.Url)} → {target.Drivers.Storage} ({request.Node})", label,
                writer => writer.PostAsync($"nodes/{Uri.EscapeDataString(request.Node)}/storage/{Uri.EscapeDataString(target.Drivers.Storage)}/download-url",
                    [new("content", "iso"), new("filename", target.Drivers.FileName), new("url", target.Drivers.Url)], token))) { Guard = true },
            ReadyStepKind.Answer => new JobStep(label, token => AnswerAsync(target, request, user, label, token)) { Guard = true },
            ReadyStepKind.CreateWindows => new JobStep(label, async token =>
                (await guests.CreateVmAsync(dc.Id, request.Node, await WindowsValuesAsync(target, request, token), user, token)).Upid) { Guard = true },
            ReadyStepKind.Install => new JobStep(label, (context, token) => InstallAsync(dc, request.Node, vmId, name, ReadyTemplateRules.BootKeyTimes(request.WindowsIso), user, context, token))
            {
                MaxDuration = TimeSpan.FromMinutes(settings.GetInteger(ModelesSettings.ReadyWindowsMinutes) + 10),
                // Estimated end based on the setting, not on the duration of the short steps already done (2 min announced for 1 h).
                ExpectedDuration = TimeSpan.FromMinutes(settings.GetInteger(ModelesSettings.ReadyWindowsMinutes))
            },
            ReadyStepKind.Eject => new JobStep(label, token => EjectAsync(target, request, user, token)),
            // Administrator password on the ISO: deleted whatever happens (failure, timeout, stop, VM deleted), last.
            ReadyStepKind.AnswerCleanup => new JobStep(label, (context, token) => DeleteAnswerAsync(target, request.Node, user, label, context, token))
            {
                Closing = true, Always = true
            },
            ReadyStepKind.Convert => new JobStep(label, async token => (await guests.ConvertToTemplateAsync(dc.Id, vmId, user, token)).Upid) { Guard = true },
            _ => new JobStep(label, token => TagAsync(target, request, user, token))
        };
        var (run, execute) = (step.Run, step.Execute);
        if (ActsOnMachine(kind))
            step = step with
            {
                Run = async (context, token) =>
                {
                    await EnsureMachineAsync(machine, dc, vmId, token);
                    return run is null ? await execute(token) : await run(context, token);
                }
            };
        return step with { Guard = true };
    }

    // Image downloaded by the node (download-url, "import" content) with the checksum of the official file: the node refuses a different image.
    private async Task<string?> DownloadImageAsync(Target target, string node, AppUser user, CancellationToken ct)
    {
        var image = target.Image!;
        var sums = await index.ChecksumsAsync(image, ct);
        var (algorithm, hash) = ReadyTemplateRules.FindChecksum(sums, image.FileName)
                                ?? throw ApiException.InvalidState(F(Messages.Ready_Error_NoChecksum, image.FileName, image.ChecksumUrl));
        return await WriteAsync(target.Datacenter, user, AuditActions.CloudImageDownload, target.ImportFile!,
            $"{image.ImageUrl} → {target.ImportStorage} ({node}), {algorithm} {hash}", F(Messages.Task_CloudImageDownload, image.Label, target.ImportStorage!),
            writer => writer.PostAsync($"nodes/{Uri.EscapeDataString(node)}/storage/{Uri.EscapeDataString(target.ImportStorage!)}/download-url",
            [
                new("content", "import"), new("filename", target.ImportFile), new("url", image.ImageUrl), new("checksum", hash),
                new("checksum-algorithm", algorithm)
            ], ct));
    }

    // Creation from the image: imported disk, agent; drive, console and account in the following steps.
    private Dictionary<string, string?> ImageValues(Target target, ReadyTemplateRequest request)
    {
        var values = CloudImages.CreateValues(target.Review.VmId, target.Review.Name, request.Storage, $"{target.ImportStorage}:import/{target.ImportFile}", "l26",
            (int)settings.GetInteger(NouvelleVmSettings.Cores), (int)settings.GetInteger(NouvelleVmSettings.MemoryGb) * 1024, target.Review.User,
            DiskOptions.Default(settings.GetBoolean(NouvelleVmSettings.DiskWriteBack)));
        foreach (var key in new[] { "ide2", "serial0", "vga", "ciuser" })
            values.Remove(key);
        return values;
    }

    // Cloud-init drive (and serial console on Linux); a copy has its network cards unplugged until the tag.
    private async Task<string?> DrivesAsync(Target target, ReadyTemplateRequest request, AppUser user, CancellationToken ct)
    {
        var dc = target.Datacenter;
        var vmId = target.Review.VmId;
        var raw = await ConfigAsync(dc, vmId, ct);
        var storage = target.Source is null ? request.Storage : DiskStorage(raw) ?? request.Storage;
        var values = new Dictionary<string, string?>(StringComparer.Ordinal);
        if (!GuestConfigParser.Parse(GuestType.Qemu, raw).Disks.Any(d => d.IsCloudInit) && CloudImages.FreeIde(raw) is { } ide)
            values[ide] = $"{storage}:cloudinit";
        if (target.Review.Windows)
            values["ciuser"] = target.Review.User;
        else if (!CloudImages.SerialConsole(raw))
        {
            values["serial0"] = "socket";
            values["vga"] = "serial0";
        }

        if (target.Source is null && request.Source == ReadyTemplateSource.CloudImage)
            await GrowAsync(dc, vmId, raw, user, ct);
        if (target.Source is not null && request.Copy)
            foreach (var (key, value) in ReadyTemplateRules.Nics(raw))
                values[key] = ReadyTemplateRules.LinkDown(value, true);
        if (values.Count == 0)
            return null;
        return (await guests.ConfigureAsync(dc.Id, vmId, values, AuditActions.CloudInit, string.Join("; ", values.Select(kv => $"{kv.Key}={kv.Value}")), user, ct)).Upid;
    }

    // Imported disk grown to the "disk of a Linux template" setting (clones start at this size).
    private async Task GrowAsync(DatacenterRecord dc, int vmId, IReadOnlyDictionary<string, string> raw, AppUser user, CancellationToken ct)
    {
        var disk = GuestConfigParser.Parse(GuestType.Qemu, raw).Disks.FirstOrDefault(d => d is { IsCdrom: false, IsCloudInit: false, IsEfiOrTpm: false, IsUnused: false });
        if (disk?.SizeBytes is not { } size || ReadyTemplateRules.GrowGb(size, (int)settings.GetInteger(ModelesSettings.ReadyLinuxDiskGb)) is not { } add)
            return;
        await guests.UpdateConfigAsync(dc.Id, vmId, new GuestConfigUpdateRequest { DiskResizes = [new DiskResize { Disk = disk.Key, AddGb = add, FromBytes = size }] }, user, ct);
    }

    // Default account and, on Linux, the chosen public key (never a private key: the line is read back as a public key).
    private static Dictionary<string, string?> UserValues(string user, string? sshKey)
    {
        var values = new Dictionary<string, string?>(StringComparer.Ordinal) { ["ciuser"] = user };
        if (CloudInitRules.ParseKey(sshKey) is { } key)
            values["sshkeys"] = CloudInitRules.EncodeKeys([key.Line]);
        return values;
    }

    // Agent snippet put on the node through the SSH key, then "cicustom: vendor="; a failure stops the step ("Retry").
    private async Task<string?> SnippetAsync(DatacenterRecord dc, string node, int vmId, AppUser user, JobStepContext context, CancellationToken ct)
    {
        var storage = SnippetStorage() ?? throw ApiException.InvalidState(F(Messages.Ready_Agent_NoSnippet, "", node));
        var run = await ssh.RunAsync(dc, node, NodeSshCommand.SnippetAgent, user, context.AppendOutputAsync, ct, storage);
        if (!run.Success)
            throw ApiException.InvalidState(F(Messages.NewVm_AgentSnippet_NotPlaced, run.Error ?? ""));
        var raw = await ConfigAsync(dc, vmId, ct);
        if (AgentSnippetRules.Cicustom(raw.GetValueOrDefault("cicustom"), storage) is not { } cicustom)
            return null;
        return (await guests.ConfigureAsync(dc.Id, vmId, new Dictionary<string, string?> { ["cicustom"] = cicustom }, AuditActions.CloudInit, $"cicustom={cicustom}",
            user, ct)).Upid;
    }

    // Cleanup by the agent: the VM (or the copy, network unplugged) started if needed, the agent awaited, then the cleanup command.
    private async Task<string?> CleanAsync(Target target, int vmId, string name, AppUser user, JobStepContext context, CancellationToken ct)
    {
        var dc = target.Datacenter;
        if (!(await guests.LiveStateAsync(dc.Id, vmId, ct)).Running)
            await guests.PowerAsync(dc.Id, vmId, PowerAction.Start, user, ct);
        var wait = TimeSpan.FromSeconds(settings.GetInteger(ModelesSettings.ReadyAgentWaitSeconds));
        var context2 = await inventory.FindGuestAsync(dc.Id, vmId, ct);
        var reader = clients.CreateReader(dc);
        var until = time.GetUtcNow() + wait;
        while (await OsInfoAsync(reader, context2.Path, ct) is null)
        {
            if (time.GetUtcNow() > until)
                throw ApiException.InvalidState(F(Messages.Ready_Error_AgentSilent, name, (int)wait.TotalSeconds));
            await Task.Delay(_Poll, time, ct);
        }

        GuestCommandResultDto result;
        try
        {
            result = await commands.RunAsync(dc.Id, vmId, new GuestCommandRequest { Command = ReadyTemplateRules.CleanCommand }, user, ct);
        }
        catch (ApiException ex) when (ex.Code is ApiErrorCodes.DatacenterLocked or ApiErrorCodes.InvalidState)
        {
            throw Failed(ex.Message);
        }

        await context.AppendOutputAsync(result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries));
        if (ReadyTemplateRules.CleanRefusal(result.TimedOut ? null : result.ExitCode, result.Output, name) is { } refusal)
            throw Failed(refusal);
        return null;

        // Under a passkey, the signature let this command through and no other.
        ApiException Failed(string reason) => ApiException.InvalidState(
            target.Source is { } source && dc.Protection == DatacenterProtection.Production && settings.GetBoolean(ZoneSettings.ProductionPasskey)
                ? ReadyTemplateRules.CleanedOnce(reason, vmId, name, source.Guest.VmId)
                : reason);
    }

    // Answer ISO (autounattend.xml, wilco-setup.ps1) written in memory and sent to the ISO storage: the password is neither kept nor logged.
    private async Task<string?> AnswerAsync(Target target, ReadyTemplateRequest request, AppUser user, string label, CancellationToken ct)
    {
        var options = new WindowsUnattendOptions(request.AdminPassword!, target.Locale!, request.WindowsEdition,
            WindowsKmsKeys.Effective(request.WindowsIso ?? "", request.WindowsEdition, request.ProductKey),
            WindowsUnattend.DriverFolder(request.WindowsIso ?? ""), settings.GetText(ModelesSettings.CloudbaseUrl), settings.GetText(ModelesSettings.CloudbaseSha256),
            IsWindows11(request));
        var bytes = IsoImageWriter.Build("WILCO_ANSWER", WindowsUnattend.AnswerFiles(options), time.GetUtcNow());
        var file = AnswerFile(target.Review.VmId);
        var kms = string.IsNullOrWhiteSpace(request.ProductKey) && options.ProductKey is not null ? Messages.Ready_Audit_Kms : "";
        return await WriteAsync(target.Datacenter, user, AuditActions.IsoUpload, file, $"{file} → {target.IsoStorage} ({request.Node}){kms}", label, async writer =>
        {
            await using var stream = new MemoryStream(bytes, writable: false);
            return await writer.UploadAsync($"nodes/{Uri.EscapeDataString(request.Node)}/storage/{Uri.EscapeDataString(target.IsoStorage!)}/upload", [new("content", "iso")],
                "filename", file, stream, bytes.Length, TimeSpan.FromMinutes(2), ct);
        });
    }

    private static string AnswerFile(int vmId) => string.Create(CultureInfo.InvariantCulture, $"wilco-answer-{vmId}.iso");

    // Windows 11 client ISO: UEFI, q35, EFI disk and TPM (NewVmRules.Windows11Values), answer in GPT.
    private static bool IsWindows11(ReadyTemplateRequest request) => NewVmRules.IsWindows11ClientIso(NewVmRules.IsoName(request.WindowsIso ?? ""));

    // Windows VM: BIOS (no "press a key" wait from a CD in UEFI), except Windows 11 client which requires UEFI and TPM; empty VirtIO SCSI
    // disk first then the ISO, drivers and answer on IDE.
    private async Task<Dictionary<string, string?>> WindowsValuesAsync(Target target, ReadyTemplateRequest request, CancellationToken ct)
    {
        var bridge = await BridgeAsync(target.Datacenter, request.Node, ct);
        var disk = settings.GetInteger(ModelesSettings.ReadyWindowsDiskGb).ToString(CultureInfo.InvariantCulture);
        var values = new Dictionary<string, string?>
        {
            ["vmid"] = target.Review.VmId.ToString(CultureInfo.InvariantCulture),
            ["name"] = target.Review.Name,
            ["ostype"] = "win11",
            ["cores"] = Math.Max(2, settings.GetInteger(NouvelleVmSettings.Cores)).ToString(CultureInfo.InvariantCulture),
            ["memory"] = Math.Max(4096, settings.GetInteger(NouvelleVmSettings.MemoryGb) * 1024).ToString(CultureInfo.InvariantCulture),
            ["cpu"] = NewVmRules.CpuType,
            ["scsihw"] = DiskAddRules.SingleScsiController,
            ["scsi0"] = $"{request.Storage}:{disk}" + DiskAddRules.Options("scsi0", DiskAddRules.SingleScsiController,
                DiskOptions.Default(settings.GetBoolean(NouvelleVmSettings.DiskWriteBack))),
            ["ide2"] = $"{request.WindowsIso},media=cdrom",
            ["ide0"] = $"{target.DriversVolume},media=cdrom",
            ["ide1"] = $"{target.IsoStorage}:iso/{AnswerFile(target.Review.VmId)},media=cdrom",
            ["net0"] = $"virtio,bridge={bridge}",
            ["agent"] = "enabled=1",
            ["boot"] = "order=scsi0;ide2"
        };
        if (IsWindows11(request))
        {
            foreach (var (key, value) in NewVmRules.Windows11Values(request.Storage))
                values[key] = value;
        }

        return values;
    }

    private async Task<string> BridgeAsync(DatacenterRecord dc, string node, CancellationToken ct)
    {
        List<JsonElement> list;
        try
        {
            list = await clients.CreateReader(dc).GetAsync<List<JsonElement>>($"nodes/{Uri.EscapeDataString(node)}/network",
                new Dictionary<string, string?> { ["type"] = "bridge" }, ct);
        }
        catch (ApiException ex)
        {
            logger.LogInformation("Ponts de {Node} illisibles, vmbr0 pris : {Message}", node, ex.Message);
            return "vmbr0";
        }

        var names = list.Select(e => e.TryGetProperty("iface", out var i) ? i.GetString() : null).OfType<string>().Order(StringComparer.Ordinal).ToList();
        return names.Contains("vmbr0") ? "vmbr0" : names.FirstOrDefault() ?? "vmbr0";
    }

    // Start, then wait for the shutdown done by sysprep; Windows no longer writing to its disk (Setup error screen) or beyond the set
    // duration, failure with the console and the log to look at, and an email to the person who launched it. "Stop" ends the wait at once
    // (nothing is being written during a wait).
    private async Task<string?> InstallAsync(DatacenterRecord dc, string node, int vmId, string name, IReadOnlyList<TimeSpan> bootKeys, AppUser user,
        JobStepContext context, CancellationToken stepToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(stepToken, context.Interrupted);
        var ct = linked.Token;
        // "Retry" during the installation: the VM is still running, it is neither restarted nor relaunched from the CD.
        if (await guests.LiveStateAsync(dc.Id, vmId, ct) is not { Running: true })
        {
            await guests.PowerAsync(dc.Id, vmId, PowerAction.Start, user, ct);
            if (bootKeys.Count > 0)
                await BootFromCdAsync(dc, node, vmId, name, bootKeys, user, ct);
        }

        var minutes = (int)settings.GetInteger(ModelesSettings.ReadyWindowsMinutes);
        var until = time.GetUtcNow() + TimeSpan.FromMinutes(minutes);
        var idleMinutes = (int)settings.GetInteger(ModelesSettings.ReadyWindowsIdleMinutes);
        var watch = new WindowsInstallWatch(TimeSpan.FromMinutes(idleMinutes), settings.GetInteger(ModelesSettings.ReadyWindowsIdleMb) * 1024 * 1024);
        await Task.Delay(_Poll * 3, time, ct);
        while (await LiveStateUntilAsync(dc.Id, vmId, until, ct) is { Running: true } state)
        {
            var message = time.GetUtcNow() > until ? F(Messages.Ready_Error_InstallTimeout, minutes, name, WindowsUnattend.SetupLog)
                : watch.Observe(time.GetUtcNow(), state.DiskWrite) ? F(Messages.Ready_Error_InstallIdle, idleMinutes, name)
                : null;
            if (message is not null)
            {
                await NotifyTimeoutAsync(context.JobId, name, message, user);
                throw ApiException.InvalidState(message);
            }

            await Task.Delay(_Poll * 3, time, ct);
        }

        await context.ReportAsync(Messages.Ready_Detail_Manual);
        return null;
    }

    // A failed read during the installation (busy node, failover) does not stop the wait: read again until the end of the set duration.
    private async Task<GuestLiveState> LiveStateUntilAsync(string datacenterId, int vmId, DateTimeOffset until, CancellationToken ct)
    {
        while (true)
        {
            try
            {
                return await guests.LiveStateAsync(datacenterId, vmId, ct);
            }
            catch (ApiException ex) when (!ct.IsCancellationRequested && time.GetUtcNow() <= until)
            {
                logger.LogDebug("État de la VM {VmId} illisible pendant l'installation : {Message}", vmId, ex.Message);
                await Task.Delay(_Poll * 3, time, ct);
            }
        }
    }

    // Windows 11 (UEFI): Enter key sent through the arming veto (writer, never exempted) to boot from the CD, a single audit for the series.
    private async Task BootFromCdAsync(DatacenterRecord dc, string node, int vmId, string name, IReadOnlyList<TimeSpan> times, AppUser user, CancellationToken ct)
    {
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        var writer = clients.CreateWriter(dc, user);
        var path = $"nodes/{Uri.EscapeDataString(node)}/qemu/{vmId.ToString(CultureInfo.InvariantCulture)}/sendkey";
        var context = new AuditContext { EntityName = name, Datacenter = dc };
        var entity = vmId.ToString(CultureInfo.InvariantCulture);
        var pressed = 0;
        Task SentAsync(int sent) => audit.LogAsync(user, AuditActions.Console, AuditEntityTypes.VirtualMachine, entity,
            context with { Detail = $"sendkey ret ×{sent}/{times.Count} (démarrage sur le CD Windows 11)", Duration = stopwatch.Elapsed });
        try
        {
            await SentAsync(await SendBootKeysAsync(times, time, async token =>
            {
                await writer.PutAsync(path, [new("key", "ret")], token);
                pressed++;
            }, logger, ct));
        }
        catch (OperationCanceledException) when (pressed > 0)
        {
            // Stopped in the middle: the keys already sent are audited too.
            await SentAsync(pressed);
            throw;
        }
        catch (ApiException ex)
        {
            await audit.LogAsync(user, AuditActions.Console, AuditEntityTypes.VirtualMachine, entity, context.Failed(ex.Message, stopwatch.Elapsed));
            throw;
        }
    }

    /// <summary>
    ///     Sends a key at each instant of <paramref name="times" /> (counted from the call); a refusal is logged and does not stop the
    ///     following ones (VM not ready yet); all refused: the last refusal is passed up. Returns the number of keys accepted.
    /// </summary>
    internal static async Task<int> SendBootKeysAsync(IReadOnlyList<TimeSpan> times, TimeProvider time, Func<CancellationToken, Task> send, ILogger logger,
        CancellationToken ct)
    {
        var start = time.GetTimestamp();
        var sent = 0;
        ApiException? last = null;
        foreach (var at in times)
        {
            var wait = at - time.GetElapsedTime(start);
            if (wait > TimeSpan.Zero)
                await Task.Delay(wait, time, ct);
            try
            {
                await send(ct);
                sent++;
            }
            catch (ApiException ex)
            {
                last = ex;
                logger.LogInformation("Touche Entrée refusée au démarrage sur le CD : {Message}", ex.Message);
            }
        }

        return sent == 0 && last is not null ? throw last : sent;
    }

    // Email to the person who launched the job (valid address only): a stuck installation does not stay without an alert.
    private async Task NotifyTimeoutAsync(string jobId, string name, string message, AppUser user)
    {
        try
        {
            await notifications.SendToUserAsync(JobRules.RequesterMail(user.Email), () => new NotificationText(F(Messages.Ready_Notify_TimeoutSubject, name), message),
                new NotificationLink(AuditEntityTypes.Job, jobId, JobRules.PagePath(jobId)), AppUser.System);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Modèle Windows {Name} : alerte de délai non envoyée", name);
        }
    }

    // ISOs removed, cloud-init drive on ide2 and cloudbase-init account (the answer ISO is deleted by the last step, always).
    private async Task<string?> EjectAsync(Target target, ReadyTemplateRequest request, AppUser user, CancellationToken ct)
    {
        var values = new Dictionary<string, string?>
        {
            ["delete"] = "ide0,ide1", ["ide2"] = $"{request.Storage}:cloudinit", ["ciuser"] = target.Review.User
        };
        return (await guests.ConfigureAsync(target.Datacenter.Id, target.Review.VmId, values, AuditActions.CloudInit, "delete=ide0,ide1; ide2=cloudinit", user,
            ct)).Upid;
    }

    // Answer ISO deleted if it is on the storage (job stopped before it was sent: nothing to do), through the veto, audited.
    private async Task<string?> DeleteAnswerAsync(Target target, string node, AppUser user, string label, JobStepContext context, CancellationToken ct)
    {
        var volume = $"{target.IsoStorage}:iso/{AnswerFile(target.Review.VmId)}";
        // Unreadable storage: the step fails. "Gone" would leave the Administrator password there without a word.
        if (!(await ReadContentAsync(target.Datacenter, node, target.IsoStorage!, "iso", ct)).Contains(volume, StringComparer.Ordinal))
        {
            await context.ReportAsync(Messages.Ready_Detail_AnswerGone);
            return null;
        }

        return await DeleteIsoAsync(target.Datacenter, node, volume, user, label, ct);
    }

    private Task<string?> DeleteIsoAsync(DatacenterRecord dc, string node, string volume, AppUser user, string label, CancellationToken ct) =>
        WriteAsync(dc, user, AuditActions.IsoDelete, volume[(volume.LastIndexOf('/') + 1)..], volume, label,
            writer => writer.DeleteAsync($"nodes/{Uri.EscapeDataString(node)}/storage/{Uri.EscapeDataString(volume[..volume.IndexOf(':', StringComparison.Ordinal)])}/content/{Uri.EscapeDataString(volume)}",
                ct: ct));

    public async Task<int> PurgeAnswerIsosAsync(CancellationToken ct)
    {
        var maxAge = TimeSpan.FromMinutes(settings.GetInteger(ModelesSettings.ReadyWindowsMinutes) + 60);
        var purged = 0;
        foreach (var dc in await datacenters.GetAutomaticAsync(ct))
        {
            IReadOnlyList<StorageSummary> storages;
            try
            {
                storages = await inventory.GetStoragesAsync(dc, ct);
            }
            catch (ApiException ex)
            {
                logger.LogInformation("ISO de réponse : stockages de {Datacenter} illisibles : {Message}", dc.Name, ex.Message);
                continue;
            }

            foreach (var storage in storages.Where(s => s.Active && s.Accepts("iso")).GroupBy(s => s.Shared ? s.Storage : $"{s.Node}/{s.Storage}").Select(g => g.First()))
            {
                List<PveStorageContent> content;
                try
                {
                    content = await clients.CreateReader(dc).GetAsync<List<PveStorageContent>>(
                        $"nodes/{Uri.EscapeDataString(storage.Node)}/storage/{Uri.EscapeDataString(storage.Storage)}/content",
                        new Dictionary<string, string?> { ["content"] = "iso" }, ct);
                }
                catch (ApiException)
                {
                    continue;
                }

                foreach (var volume in ReadyTemplateRules.StaleAnswerIsos(content.Select(c => (c.VolId, c.CTime)), time.GetUtcNow(), maxAge))
                {
                    var key = $"{dc.Id}|{volume}";
                    // Refused for lack of arming: tried again (and audited) only once the datacenter is armed.
                    if (_PurgeRefused.ContainsKey(key))
                    {
                        if (!await IsArmedAsync(dc, ct))
                            continue;
                        _PurgeRefused.TryRemove(key, out _);
                    }

                    try
                    {
                        await DeleteIsoAsync(dc, storage.Node, volume, AppUser.System, Messages.Ready_Step_Purge, ct);
                        _PurgeFailed.TryRemove(key, out _);
                        purged++;
                    }
                    catch (ApiException ex)
                    {
                        if (ReadyTemplateRules.RemembersPurgeRefusal(ex.Code))
                            _PurgeRefused.TryAdd(key, 0);
                        if (_PurgeFailed.AddOrUpdate(key, 1, (_, count) => count + 1) == 1)
                            logger.LogWarning("ISO de réponse {Volume} ({Datacenter}) restée : {Message}", volume, dc.Name, ex.Message);
                        else
                            logger.LogDebug("ISO de réponse {Volume} ({Datacenter}) toujours là : {Message}", volume, dc.Name, ex.Message);
                    }
                }
            }
        }

        return purged;
    }

    private async Task<bool> IsArmedAsync(DatacenterRecord dc, CancellationToken ct)
    {
        try
        {
            await clients.EnsureArmedAsync(dc, AppUser.System, OperationCodes.ForTool(ToolIds.ReadyTemplate), ct);
            return true;
        }
        catch (ApiException)
        {
            return false;
        }
    }

    // pret-a-l-emploi tag, mark in the description, network cards plugged back.
    private async Task<string?> TagAsync(Target target, ReadyTemplateRequest request, AppUser user, CancellationToken ct)
    {
        var dc = target.Datacenter;
        var raw = await ConfigAsync(dc, target.Review.VmId, ct);
        var source = request.Source switch
        {
            ReadyTemplateSource.CloudImage => target.Image!.Id,
            ReadyTemplateSource.Vm => $"vm-{target.Source!.Guest.VmId.ToString(CultureInfo.InvariantCulture)}",
            _ => "windows-iso"
        };
        var values = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["tags"] = string.Join(';', ReadyTemplateRules.Tags(raw.GetValueOrDefault("tags"))),
            ["description"] = ReadyTemplateRules.Describe(raw.GetValueOrDefault("description"),
                ReadyTemplateRules.Mark(source, DateOnly.FromDateTime(time.GetLocalNow().DateTime)))
        };
        foreach (var key in ReadyTemplateRules.NicsToReplug(raw, target.SourceConfig, target.Source is not null, request.Copy))
            values[key] = ReadyTemplateRules.LinkDown(raw[key], false);
        return (await guests.ConfigureAsync(dc.Id, target.Review.VmId, values, AuditActions.CloudInit, $"tags={values["tags"]}", user, ct)).Upid;
    }

    private async Task<IReadOnlyDictionary<string, string>> ConfigAsync(DatacenterRecord dc, int vmId, CancellationToken ct)
    {
        var context = await inventory.FindGuestAsync(dc.Id, vmId, ct);
        return PveJson.TextMap(await clients.CreateReader(dc).GetAsync<JsonElement>($"{context.Path}/config", ct: ct));
    }

    private static string? DiskStorage(IReadOnlyDictionary<string, string> raw) =>
        GuestConfigParser.Parse(GuestType.Qemu, raw).Disks.FirstOrDefault(d => d is { IsCdrom: false, IsCloudInit: false, IsEfiOrTpm: false, IsUnused: false })?.Storage;
}
