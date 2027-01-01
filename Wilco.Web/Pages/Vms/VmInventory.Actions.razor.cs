using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.JSInterop;
using Wilco.Pages.Tools;
using Wilco.Services;
using static Entities.Localization.Text;
using static Entities.Services.InventoryBulkRules;

namespace Wilco.Pages.Vms;

/// <summary>VM inventory: row actions and bulk actions (power, backup, migration, protection, HA).</summary>
public sealed partial class VmInventory
{
    private async Task TogglePanel(BulkPanel panel)
    {
        _Panel = _Panel == panel ? BulkPanel.None : panel;
        // HA: "Put under HA" offered when no ticked VM is in it, a removal from HA otherwise.
        if (_Panel == BulkPanel.Ha)
        {
            var anyHa = SelectedGuests.Any(g => g.HaState is not null);
            if (!anyHa)
                _HaAction = BulkHaAction.Add;
            else if (_HaAction == BulkHaAction.Add)
                _HaAction = BulkHaAction.Remove;
        }

        if (_Panel == BulkPanel.Backup)
            await LoadBackupDefaultsAsync(SelectionDatacenter);
    }

    /// <summary>
    ///     Datacenter default backup of the ticked VMs: storage chosen by the API for each VM, preselected mode; several
    ///     datacenters (null): the default of each one, snapshot mode.
    /// </summary>
    private async Task LoadBackupDefaultsAsync(string? datacenterId)
    {
        _BackupDefaultsFor = datacenterId;
        _BackupStorage = "";
        var defaults = datacenterId is not null ? (await _Api.GetDatacenterAsync(datacenterId)).Data?.BackupDefaults : null;
        // Selection moved to another datacenter during the reading: the next reading, its own, prevails.
        if (_BackupDefaultsFor != datacenterId)
            return;
        _BackupDefaults = defaults;
        _BackupMode = _BackupDefaults?.Mode ?? BackupMode.Snapshot;
    }

    /// <summary>Back up panel open and ticked VMs of another datacenter: its defaults read again (storage, mode), never those of the previous one.</summary>
    private async Task FollowBackupDefaultsAsync()
    {
        if (_Panel != BulkPanel.Backup || SelectionDatacenter == _BackupDefaultsFor)
            return;
        await LoadBackupDefaultsAsync(SelectionDatacenter);
        StateHasChanged();
    }

    /// <summary>Why the squares of the bulk panels are greyed out in "view as", null otherwise.</summary>
    private string? LockedReason => _Access.IsViewingAs ? Messages.ToolHint_ViewingAsReason : null;

    /// <summary>Hint of a backup storage: type, shared, free space (the smallest among the nodes of the ticked VMs).</summary>
    private string BackupStorageHint(string storage)
    {
        var nodes = SelectedGuests.Select(g => g.Node).ToHashSet(StringComparer.Ordinal);
        IReadOnlyList<StorageSummary> storages = SelectionDatacenter is { } datacenterId ? OverviewOf(datacenterId)?.Storages ?? [] : [];
        return ToolChoiceHints.Target([.. storages.Where(s => s.Storage == storage && nodes.Contains(s.Node))]);
    }

    private void Open(GuestSummary guest) => Open(guest, fromRow: true);

    private void Open(GuestSummary guest, bool fromRow)
    {
        if (!OpensInPage)
        {
            _Navigation.NavigateTo(GuestUrl(guest));
            return;
        }

        _Opened = (guest.DatacenterId, guest.VmId);
        _RowOpened = fromRow;
    }

    /// <summary>Console of the VM in a separate window (like the Proxmox console); window blocked by the browser: the page opens here.</summary>
    private async Task OpenConsoleAsync(GuestSummary guest)
    {
        var url = $"/vm-console/{Uri.EscapeDataString(guest.DatacenterId)}/{guest.VmId.ToString(CultureInfo.InvariantCulture)}";
        var name = $"console-{guest.DatacenterId}-{guest.VmId.ToString(CultureInfo.InvariantCulture)}";
        if (!await _Js.InvokeAsync<bool>("consoleWindow.open", url, name))
            _Navigation.NavigateTo(url);
    }

    /// <summary>Power action of a row ("…" round button): same confirmation and arming as in the VM page.</summary>
    private async Task RowPowerAsync(GuestSummary guest, PowerAction action)
    {
        if (HealthOf(guest) is not { } health)
            return;
        OperationResult? result;
        _Busy = true;
        try
        {
            result = await VmDetail.RunPowerAsync(_Runner, _Api, health.Datacenter, guest, action);
        }
        finally
        {
            _Busy = false;
        }

        if (result is not null)
            await LoadAsync();
    }

    /// <summary>
    ///     Targets of the confirmation, always under the text: each targeted datacenter with its VMs and its arming, in the same window.
    ///     Production VMs require retyping their number (a click is not enough, even armed). Null if a datacenter is no longer
    ///     found: nothing is offered. The API handles each VM under the lock of its datacenter.
    /// </summary>
    private ConfirmDialogRequest? Targeted(ConfirmDialogRequest request, IReadOnlyList<GuestSummary> guests, bool armingRequired = true,
        Func<IReadOnlyList<GuestSummary>, PasskeyPlan>? passkey = null)
    {
        var targets = new List<OperationTarget>();
        // Name and node of each VM ("web-01 · pve-node-02"), the first three then "+N".
        foreach (var group in InventoryBulkRules.Groups(guests, g => g.DatacenterId, g => $"{g.Name} · {g.Node}", DatacenterOrder, shown: 3))
        {
            if (_Datacenters.FirstOrDefault(d => d.Datacenter.Id == group.DatacenterId) is not { } health)
                return null;
            targets.Add(new OperationTarget(health.Datacenter, string.Format(CultureInfo.CurrentCulture, Messages.Ui_Bulk_Scope, group.Count),
                ArmingRequired: armingRequired, Detail: group.Names,
                Passkey: passkey?.Invoke([.. guests.Where(g => g.DatacenterId == group.DatacenterId)])));
        }

        if (targets.Count == 0)
            return null;
        // Targeted VMs the list no longer shows (search, filter): the window names them.
        if (InventoryBulkRules.HiddenTargets([.. HiddenOf(guests).Select(g => g.Name)]) is { } hidden)
            request = request with { Message = string.IsNullOrEmpty(request.Message) ? hidden : $"{request.Message}\n\n{hidden}" };
        // Production: the card already says it, only the typing of the number is added.
        return request with { Targets = targets };
    }

    /// <summary>Ticked VMs the displayed list does not show (search, filter).</summary>
    private IReadOnlyList<GuestSummary> HiddenOf(IEnumerable<GuestSummary> guests)
    {
        var shown = Filtered.Select(Key).ToHashSet();
        return InventoryBulkRules.Hidden(guests, g => shown.Contains(Key(g)));
    }

    private static string Names(IReadOnlyList<GuestSummary> guests) => InventoryBulkRules.Names([.. guests.Select(g => g.Name)]);

    private string NameOf(BulkPowerItemResult item) =>
        _Guests.FirstOrDefault(g => g.DatacenterId == item.DatacenterId && g.VmId == item.VmId)?.Name ?? item.VmId.ToString(CultureInfo.InvariantCulture);

    private static List<GuestTarget> Targets(IEnumerable<GuestSummary> guests) =>
        guests.Select(g => new GuestTarget { DatacenterId = g.DatacenterId, VmId = g.VmId, Name = g.Name }).ToList();

    private async Task BulkPowerAsync(PowerAction action)
    {
        if (DockerPowerOf(SelectedDocker) is { Count: > 0 } docker)
        {
            await MixedPowerAsync(action, docker);
            return;
        }

        // Only the VMs that lend themselves to it go: a template, a VM already in the targeted state or busy are set aside, and the confirmation says so.
        var (free, locked) = SplitLocked(SelectedGuests);
        var guests = InventoryBulkRules.Runnable(action, free);
        var templates = free.Count(g => g.IsTemplate);
        var already = free.Where(g => !g.IsTemplate && !guests.Contains(g)).ToList();
        if (guests.Count == 0)
        {
            _Toasts.ShowWarning(free.Count == 0 && locked.Count > 0 ? LockedLeftOut(locked)
                : templates > 0 && templates == free.Count ? Messages.Ui_Bulk_OnlyTemplates : Messages.Ui_Bulk_NothingToDo);
            return;
        }

        // Button labels (PowerButtons): the bar and the window say the same thing.
        var label = ActionWords.Of(action);
        var notes = GroupWarnings(action);
        if (templates > 0)
            notes.Add(string.Format(CultureInfo.CurrentCulture, Messages.Ui_Bulk_TemplatesLeftOut, templates));
        if (already.Count > 0)
            notes.Add(string.Format(CultureInfo.CurrentCulture, Messages.Ui_Bulk_AlreadyLeftOut, already.Count, ObjectList.Block(Names(already))));
        if (locked.Count > 0)
            notes.Add(LockedLeftOut(locked));

        // A single VM: its name as the title, no "bulk action".
        var title = string.Format(CultureInfo.CurrentCulture, Messages.Ui_Power_Title, label,
            guests.Count == 1 ? guests[0].Name : string.Format(CultureInfo.CurrentCulture, Messages.Ui_Bulk_Scope, guests.Count));
        await RunJobsAsync(Targeted(new ConfirmDialogRequest(title, string.Join("\n\n", notes), label, Danger: ActionWords.Danger(action, group: true),
                Icon: ActionWords.Icon(action), Tone: ActionTones.Of(action), ShutdownChoice: action == PowerAction.Shutdown), guests,
                passkey: group => PasskeyPlan.ForGuestsTool(ToolIds.BulkPower, group.Select(g => (g.Type, g.VmId)))), guests,
            targets => _Api.BulkPowerJobAsync(new BulkPowerRequest
            {
                Action = action, Targets = targets, TimeoutSeconds = _Runner.ChosenShutdown?.TimeoutSeconds, ForceStop = _Runner.ChosenShutdown?.ForceStop ?? false
            }), label);
    }

    /// <summary>
    ///     Mixed selection (VMs and Docker containers): a single window, the cards of the datacenters of the VMs then one per Docker host, each
    ///     with its arming; then the bulk action of the VMs (inventory path) and one job per Docker host (DockerActionRunner), a single
    ///     summary toast.
    /// </summary>
    private async Task MixedPowerAsync(PowerAction action, IReadOnlyList<DockerRow> docker)
    {
        var (free, locked) = SplitLocked(SelectedGuests);
        var guests = InventoryBulkRules.Runnable(action, free);
        var plan = InventoryDockerRules.DockerActionOf(action) is { } dockerAction ? _Docker.Plan(docker, dockerAction, IsDockerShown) : null;
        if (guests.Count == 0 && plan is null)
        {
            _Toasts.ShowWarning(Messages.Ui_Bulk_NothingToDo);
            return;
        }

        var label = ActionWords.Of(action);
        var templates = free.Count(g => g.IsTemplate);
        var already = free.Where(g => !g.IsTemplate && !guests.Contains(g)).ToList();
        var notes = guests.Count == 0 ? [] : GroupWarnings(action);
        if (templates > 0)
            notes.Add(string.Format(CultureInfo.CurrentCulture, Messages.Ui_Bulk_TemplatesLeftOut, templates));
        if (already.Count > 0)
            notes.Add(string.Format(CultureInfo.CurrentCulture, Messages.Ui_Bulk_AlreadyLeftOut, already.Count, ObjectList.Block(Names(already))));
        if (locked.Count > 0)
            notes.Add(LockedLeftOut(locked));
        notes.AddRange(plan?.Notes ?? []);

        var containers = plan?.Rows.Count ?? 0;
        // The OS timeout and the forced stop only apply to VMs; Docker receives "docker stop" (its own stop timeout).
        if (action == PowerAction.Shutdown && guests.Count > 0 && containers > 0)
            notes.Add(Messages.Ui_Bulk_ShutdownVmsOnly);
        var scope = guests.Count + containers == 1 ? guests.Count == 1 ? guests[0].Name : plan!.Scope : InventoryDockerRules.Scope(guests.Count, containers);
        var request = new ConfirmDialogRequest(string.Format(CultureInfo.CurrentCulture, Messages.Ui_Power_Title, label, scope), string.Join("\n\n", notes), label,
            Danger: ActionWords.Danger(action, group: true), Icon: ActionWords.Icon(action), Tone: ActionTones.Of(action),
            ShutdownChoice: action == PowerAction.Shutdown && guests.Count > 0);
        ConfirmDialogRequest? confirm = guests.Count > 0
            ? Targeted(request, guests, passkey: group => PasskeyPlan.ForBulkPower([.. group.Select(g => (g.Type, g.VmId))], asJob: false))
            : request;
        if (confirm is null)
        {
            _Toasts.ShowWarning(Messages.Ui_Bulk_NoDatacenter);
            return;
        }

        confirm = confirm with { Targets = [.. confirm.Targets ?? [], .. plan?.Targets ?? []] };
        (int Succeeded, int Failed)? result;
        _Busy = true;
        try
        {
            result = await _Runner.RunMixedAsync(confirm,
                guests.Count > 0 ? () => _Api.BulkPowerAsync(new BulkPowerRequest
                {
                    Action = action, Targets = Targets(guests), TimeoutSeconds = _Runner.ChosenShutdown?.TimeoutSeconds, ForceStop = _Runner.ChosenShutdown?.ForceStop ?? false
                }) : null,
                guests.Count, NameOf, plan?.Calls ?? [], label);
        }
        finally
        {
            _Busy = false;
        }

        // Nothing started: the selection stays, to correct and run again.
        if (result is not { Succeeded: > 0 })
            return;

        _Selected.Clear();
        _SelectedDocker.Clear();
        _Panel = BulkPanel.None;
        await LoadAsync();
    }

    /// <summary>Opens the "Migrate…" window on the ticked VMs (plan read again at each opening).</summary>
    /// <summary>"Delete…": VMs of one datacenter (button greyed out otherwise), a window that reads what will go.</summary>
    /// <summary>"Schedule an action": the planner page opens with the datacenter and the ticked VMs.</summary>
    private Task OpenPlannerAsync(IReadOnlyList<GuestSummary> guests)
    {
        _Navigation.NavigateTo(AppLinks.ActionPlannerNew(guests[0].DatacenterId, guests.Select(g => g.VmId)));
        return Task.CompletedTask;
    }

    private FirewallProfileApplyDialog? _FirewallProfilesDialog;

    /// <summary>"Firewall": profiles applied to the ticked VMs (one preview line per VM, the arming of each datacenter).</summary>
    private async Task OpenFirewallProfilesAsync(IReadOnlyList<GuestSummary> guests)
    {
        _Panel = BulkPanel.None;
        var items = guests
            .Select(g => (Guest: g, Datacenter: _Datacenters.FirstOrDefault(d => d.Datacenter.Id == g.DatacenterId)?.Datacenter))
            .Where(x => x.Datacenter is not null)
            .Select(x => new FirewallProfileTargetItem(new FirewallProfileTarget { Kind = FirewallTargetKind.Guest, DatacenterId = x.Guest.DatacenterId, VmId = x.Guest.VmId, GuestName = x.Guest.Name },
                x.Guest.Name, x.Datacenter!))
            .ToList();
        if (items.Count > 0 && _FirewallProfilesDialog is not null)
            await _FirewallProfilesDialog.ShowAsync(items);
    }

    /// <summary>
    ///     Action of a row: the function on THIS VM (mixed roles: actions on one, read-only on another); unreadable rights: the API
    ///     decides. Not <c>CanOnGuest</c>: false in "view as", where the buttons stay shown greyed out.
    /// </summary>
    private bool CanOnRow(string capability, GuestSummary guest) =>
        _Access.Current is null || AccessRules.AllowsGuest(_Access.Current.Grants, capability, guest.DatacenterId, guest.VmId, guest.Pool);

    /// <summary>"Delete" offered for this row: not for a template member of an object group, open to cloning only (same rule as the page).</summary>
    private bool CanDeleteRow(GuestSummary guest) => _Access.Current is null || _Access.CanDeleteGuest(guest.DatacenterId, guest.VmId, guest.Pool);

    private async Task OpenDeleteAsync(IReadOnlyList<GuestSummary> guests)
    {
        _Panel = BulkPanel.None;
        if (guests.Count == 0 || _Datacenters.FirstOrDefault(d => d.Datacenter.Id == guests[0].DatacenterId) is not { } health || _DeleteDialog is null)
            return;
        await _DeleteDialog.ShowAsync(health.Datacenter, [.. guests.Select(g => new GuestTarget { DatacenterId = g.DatacenterId, VmId = g.VmId })]);
    }

    /// <summary>Deletion launched: the ticked VMs are forgotten; the list is read again at the end of the job (<see cref="OnJobUpdated" />).</summary>
    private Task OnDeleteLaunchedAsync(JobDto job)
    {
        ClearSelection();
        return Task.CompletedTask;
    }

    private Task OpenMigrationAsync() => OpenMigrationAsync(SelectedGuests);

    /// <summary>Migration window of the ticked VMs, or of a single one ("Migrate" button of its row).</summary>
    private async Task OpenMigrationAsync(List<GuestSummary> guests)
    {
        _Panel = BulkPanel.None;
        // VMs busy with a task (backup, migration…): set aside, the window only carries the others. A template migrates, stopped (offline).
        var (free, locked) = SplitLocked(guests);
        if (locked.Count > 0)
            _Toasts.ShowWarning(LockedLeftOut(locked));
        // A migration targets a single datacenter (button greyed out otherwise); the window is that of the VMs' datacenter, rendered before being opened.
        if (free.Count == 0 || InventoryViewRules.SingleDatacenter(free.Select(g => g.DatacenterId)) is null)
            return;
        _MigrationGuests = free;
        StateHasChanged();
        await Task.Yield();
        if (_MigrationDialog is not null)
            await _MigrationDialog.ShowAsync();
    }

    private Task OpenRelocationAsync() => OpenRelocationAsync(SelectedGuests);

    /// <summary>
    ///     "Update the packages" of the ticked VMs: a window, the busy VMs left aside; those
    ///     that do not lend themselves to it (Windows, stopped, agent missing) are shown set aside, with their reason.
    /// </summary>
    /// <summary>"Upgrade the release" of the ticked VMs: the window reads each VM, those that do not lend themselves to it are set aside.</summary>
    private async Task OpenDistUpgradeAsync(List<GuestSummary> guests)
    {
        _Panel = BulkPanel.None;
        var (free, locked) = SplitLocked(guests);
        if (locked.Count > 0)
            _Toasts.ShowWarning(LockedLeftOut(locked));
        if (free.Count == 0 || _DistDialog is null)
            return;
        await _DistDialog.OpenAsync([.. free.Select(g => new GuestTarget { DatacenterId = g.DatacenterId, VmId = g.VmId })]);
    }

    private async Task OpenPackagesAsync(List<GuestSummary> guests)
    {
        _Panel = BulkPanel.None;
        var (free, locked) = SplitLocked(guests);
        if (locked.Count > 0)
            _Toasts.ShowWarning(LockedLeftOut(locked));
        if (free.Count == 0 || _PackagesDialog is null)
            return;
        await _PackagesDialog.OpenAsync([.. free.Select(g => new GuestTarget { DatacenterId = g.DatacenterId, VmId = g.VmId })]);
    }

    /// <summary>
    ///     "Snapshot" of the ticked VMs: a window, one group per datacenter; templates and busy VMs left aside, the window says
    ///     so.
    /// </summary>
    private async Task OpenSnapshotAsync(List<GuestSummary> guests)
    {
        _Panel = BulkPanel.None;
        var eligible = BulkSnapshotRules.Eligible(guests);
        var (free, locked) = SplitLocked(eligible);
        var notes = new List<string>();
        if (guests.Count - eligible.Count is > 0 and var templates)
            notes.Add(T("Modèles cochés écartés ({0}) : un modèle ne prend pas de snapshot.", templates));
        if (locked.Count > 0)
            notes.Add(LockedLeftOut(locked));
        var groups = new List<(DatacenterRef, IReadOnlyList<GuestSummary>)>();
        foreach (var group in free.GroupBy(g => g.DatacenterId, StringComparer.Ordinal))
        {
            if (_Datacenters.FirstOrDefault(d => d.Datacenter.Id == group.Key) is not { } health)
            {
                _Toasts.ShowWarning(Messages.Ui_Bulk_NoDatacenter);
                return;
            }

            groups.Add((health.Datacenter, [.. group]));
        }

        if (groups.Count == 0)
        {
            if (notes.Count > 0)
                _Toasts.ShowWarning(string.Join("\n", notes));
            return;
        }

        if (_SnapshotDialog is not null)
            await _SnapshotDialog.OpenAsync(groups, notes.Count == 0 ? null : string.Join(" ", notes));
    }

    /// <summary>
    ///     ▾ menu of Snapshot, bulk bar: "Roll back to each one's latest snapshot", "… and delete it", "Delete each one's latest
    ///     snapshot" on the ticked VMs of a datacenter; templates and busy VMs left aside, the window lists those without a snapshot.
    /// </summary>
    private async Task OpenSnapshotLastAsync(List<GuestSummary> guests, SnapshotLastAction action)
    {
        _Panel = BulkPanel.None;
        var (free, locked) = SplitLocked(BulkSnapshotRules.Eligible(guests));
        if (locked.Count > 0)
            _Toasts.ShowWarning(LockedLeftOut(locked));
        if (free.Count == 0)
            return;
        if (free.Select(g => g.DatacenterId).Distinct(StringComparer.Ordinal).Count() > 1
            || _Datacenters.FirstOrDefault(d => d.Datacenter.Id == free[0].DatacenterId) is not { } health)
        {
            _Toasts.ShowWarning(T("Un seul datacenter à la fois"));
            return;
        }

        if (_SnapshotLastDialog is not null)
            await _SnapshotLastDialog.ShowAsync(health.Datacenter, [.. free.Select(g => new GuestTarget { DatacenterId = g.DatacenterId, VmId = g.VmId })], action);
    }

    /// <summary>"Relocate" window of the ticked VMs (a single datacenter, busy VMs set aside), rendered before being opened.</summary>
    private async Task OpenRelocationAsync(List<GuestSummary> guests)
    {
        _Panel = BulkPanel.None;
        var (free, locked) = SplitLocked(guests);
        if (locked.Count > 0)
            _Toasts.ShowWarning(LockedLeftOut(locked));
        if (free.Count == 0 || InventoryViewRules.SingleDatacenter(free.Select(g => g.DatacenterId)) is null)
            return;
        _RelocationGuests = free;
        StateHasChanged();
        await Task.Yield();
        if (_RelocationDialog is not null)
            await _RelocationDialog.ShowAsync();
    }

    /// <summary>Relocation launched, then each VM arrived: selection cleared, inventory and kept VMs read again.</summary>
    private async Task OnRelocationChangedAsync()
    {
        _Selected.Clear();
        _RefreshKey++;
        await LoadAsync();
    }

    /// <summary>VMs kept stopped after a relocation ("relocated to …" badge), read after the list.</summary>
    private async Task LoadRelocatedAsync()
    {
        var response = await _Api.GetKeptRelocationsAsync();
        if (!response.Success || response.Data is null)
            return;
        _Relocated = response.Data.GroupBy(r => (r.KeptDatacenterId, r.KeptVmId)).ToDictionary(g => g.Key, g => g.Last());
        StateHasChanged();
    }

    /// <summary>Bulk migration launched (a job): the selection is cleared, the inventory read again.</summary>
    private async Task OnMigrationLaunchedAsync()
    {
        _Selected.Clear();
        _RefreshKey++;
        await LoadAsync();
    }

    private async Task BulkBackupAsync()
    {
        var (guests, locked) = SplitLocked(SelectedGuests);
        if (guests.Count == 0 && locked.Count > 0)
            _Toasts.ShowWarning(LockedLeftOut(locked));
        if (guests.Count == 0)
            return;

        var chosen = BackupStorage;
        var storage = chosen.Length > 0 ? chosen : DefaultStorageLabel;
        var message = string.Format(CultureInfo.CurrentCulture, Messages.Ui_BulkBackup_Message, storage, _BackupMode.ToString().ToLowerInvariant());
        if (locked.Count > 0)
            message += "\n\n" + LockedLeftOut(locked);
        if (_BackupMode == BackupMode.Stop)
            message += "\n\n" + Messages.Ui_BulkBackup_StopWarning;
        var title = string.Format(CultureInfo.CurrentCulture, Messages.Ui_BulkBackup_Title, guests.Count);
        var request = new BulkBackupRequest { Backup = new BackupRequest { Storage = chosen, Mode = _BackupMode }, Targets = Targets(guests) };

        await RunAsync(Targeted(new ConfirmDialogRequest(title, message, Messages.Ui_Backup_Confirm, Danger: _BackupMode == BackupMode.Stop,
                Icon: CommandIcons.Backup), guests, armingRequired: _BackupMode == BackupMode.Stop,
                passkey: group => PasskeyPlan.ForTool(ToolIds.BulkPower) with { Count = group.Count }),
            () => _Api.BulkBackupAsync(request), title);
    }

    // "protection" is only in the config of each VM (not in cluster/resources): read for the ticked VMs only, after a selection
    // pause, to grey out "Remove protection" (or "Protect") when there is nothing to do. Not read: button enabled.
    private string _ProtectionFor = "";
    private HashSet<(string DatacenterId, int VmId)> _ProtectionRead = [];
    private HashSet<(string DatacenterId, int VmId)> _ProtectionOn = [];
    private readonly CtsSlot _ProtectionPending = new();

    private void QueueProtectionRead()
    {
        var keys = SelectedGuests.Where(g => !g.IsTemplate).Select(Key).Order().ToList();
        var signature = string.Join(',', keys.Select(k => $"{k.DatacenterId}/{k.VmId}"));
        if (signature == _ProtectionFor)
            return;
        _ProtectionFor = signature;
        // The slot cancels and releases the old reading only once (otherwise a released source would stay in place and Dispose would cancel it).
        _ProtectionPending.Cancel();
        (_ProtectionRead, _ProtectionOn) = ([], []);
        if (keys.Count == 0)
            return;
        _ = ReadProtectionAsync(keys, _ProtectionPending.Renew());
    }

    private async Task ReadProtectionAsync(List<(string DatacenterId, int VmId)> keys, CancellationToken token)
    {
        try
        {
            await Task.Delay(_ProtectionPause, token);
            var response = await _Api.GetProtectedGuestsAsync([.. keys.Select(k => new GuestTarget { DatacenterId = k.DatacenterId, VmId = k.VmId })], token);
            if (token.IsCancellationRequested || !response.Success || response.Data is null)
                return;
            // A VM absent from the response (unreadable, out of scope) is not "read": the button stays enabled for it.
            _ProtectionOn = [.. response.Data.Select(t => (t.DatacenterId, t.VmId))];
            _ProtectionRead = [.. keys];
            await InvokeAsync(StateHasChanged);
        }
        catch (OperationCanceledException)
        {
            // Selection changed: the next reading replaces this one.
        }
    }

    private static readonly TimeSpan _ProtectionPause = TimeSpan.FromMilliseconds(400);

    /// <summary>Nothing left to do for this action on the ticked VMs (all read, already in the wanted state).</summary>
    private bool ProtectionNothingToDo(IEnumerable<GuestSummary> selected, bool protect) =>
        BulkProtectionRules.NothingToDo(
            [.. selected.Where(g => !g.IsTemplate).Select(g => _ProtectionRead.Contains(Key(g)) ? (bool?)_ProtectionOn.Contains(Key(g)) : null)], protect);

    /// <summary>
    ///     Protect, or remove the protection of the ticked VMs: a window (datacenters and arming), one job per datacenter; templates and
    ///     busy VMs left aside, the window says so.
    /// </summary>
    private async Task BulkProtectionAsync(bool on)
    {
        _Panel = BulkPanel.None;
        // The protections are going to change: buttons enabled until the next selection, which will read them again.
        (_ProtectionRead, _ProtectionOn) = ([], []);
        var (free, locked) = SplitLocked(SelectedGuests);
        var guests = free.Where(g => !g.IsTemplate).ToList();
        if (guests.Count == 0)
        {
            _Toasts.ShowWarning(locked.Count > 0 ? LockedLeftOut(locked) : Messages.Ui_Bulk_OnlyTemplates);
            return;
        }

        var label = on ? T("Protéger") : T("Retirer la protection");
        var scope = guests.Count == 1 ? guests[0].Name : string.Format(CultureInfo.CurrentCulture, Messages.Ui_Bulk_Scope, guests.Count);
        List<string> notes = [on ? T("Proxmox refusera de les supprimer et de les restaurer par-dessus, jusqu'au retrait de la protection.")
            : T("Elles pourront de nouveau être supprimées ou restaurées par-dessus.")];
        if (free.Count - guests.Count is > 0 and var templates)
            notes.Add(string.Format(CultureInfo.CurrentCulture, Messages.Ui_Bulk_TemplatesLeftOut, templates));
        if (locked.Count > 0)
            notes.Add(LockedLeftOut(locked));
        await RunJobsAsync(Targeted(new ConfirmDialogRequest(on ? T("Protéger {0}", scope) : T("Retirer la protection de {0}", scope), string.Join("\n\n", notes), label,
                Icon: on ? CommandIcons.Protect : CommandIcons.Unprotect, Tone: ActionTone.Neutral), guests,
                passkey: group => PasskeyPlan.ForGuestsTool(ToolIds.BulkProtection, group.Select(g => (g.Type, g.VmId)))), guests,
            targets => _Api.BulkProtectionJobAsync(new BulkProtectionRequest { Protected = on, Targets = targets }), label);
    }

    private async Task BulkHaAsync()
    {
        var adding = _HaAction == BulkHaAction.Add;
        var (free, locked) = SplitLocked(SelectedGuests);
        var guests = free.Where(g => HaEligible(g, adding)).ToList();
        if (guests.Count == 0 && locked.Count > 0)
            _Toasts.ShowWarning(LockedLeftOut(locked));
        if (guests.Count == 0)
            return;

        var (_, label, hint) = HaActions.First(a => a.Action == _HaAction);
        var message = hint;
        var skipped = SelectedGuests.Where(g => !HaEligible(g, adding) && !(adding && g.IsTemplate)).ToList();
        if (skipped.Count > 0)
            message += "\n\n" + string.Format(CultureInfo.CurrentCulture, adding ? Messages.Ui_BulkHa_AlreadySkipped : Messages.Ui_BulkHa_Skipped,
                skipped.Count, ObjectList.Block(Names(skipped)));
        if (adding && SelectedGuests.Count(g => g.IsTemplate) is > 0 and var templates)
            message += "\n\n" + string.Format(CultureInfo.CurrentCulture, Messages.Ui_BulkHa_TemplatesLeftOut, templates);
        if (locked.Count > 0)
            message += "\n\n" + LockedLeftOut(locked);
        var title = string.Format(CultureInfo.CurrentCulture, Messages.Ui_BulkHa_Title, guests.Count, label);

        var action = _HaAction;
        await RunJobsAsync(Targeted(new ConfirmDialogRequest(title, message, label, Danger: action == BulkHaAction.Disabled,
                Icon: adding ? CommandIcons.HaApply : CommandIcons.HaRemove), guests,
                passkey: group => PasskeyPlan.ForGuestsTool(ToolIds.BulkHa, group.Select(g => (g.Type, g.VmId)))), guests,
            targets => _Api.BulkHaJobAsync(new BulkHaRequest { Action = action, Targets = targets }), title);
    }

    /// <summary>
    ///     Bulk action as a job: a single confirmation (datacenter cards, arming), then one job per datacenter of the VMs, one step per
    ///     VM (one line per job in the task banner), and a single summary toast.
    /// </summary>
    private async Task RunJobsAsync(ConfirmDialogRequest? confirm, IReadOnlyList<GuestSummary> guests,
        Func<List<GuestTarget>, Task<ApiResponse<JobDto>>> call, string label)
    {
        if (confirm is null)
        {
            _Toasts.ShowWarning(Messages.Ui_Bulk_NoDatacenter);
            return;
        }

        var calls = guests.GroupBy(g => g.DatacenterId, StringComparer.Ordinal)
            .Select(g => (Name: _Datacenters.FirstOrDefault(d => d.Datacenter.Id == g.Key)?.Datacenter.Name ?? g.Key, Count: g.Count(),
                Call: (Func<Task<ApiResponse<JobDto>>>)(() => call(Targets(g)))))
            .ToList();
        (int Succeeded, int Failed)? result;
        _Busy = true;
        try
        {
            result = await _Runner.RunJobsAsync(confirm, calls, label);
        }
        finally
        {
            _Busy = false;
        }

        // Nothing started: the selection stays, to correct and run again.
        if (result is not { Succeeded: > 0 })
            return;

        _Selected.Clear();
        _SelectedDocker.Clear();
        _Panel = BulkPanel.None;
        await LoadAsync();
    }

    private async Task RunAsync(ConfirmDialogRequest? confirm, Func<Task<ApiResponse<BulkPowerResult>>> call, string label)
    {
        if (confirm is null)
        {
            _Toasts.ShowWarning(Messages.Ui_Bulk_NoDatacenter);
            return;
        }

        BulkPowerResult? result;
        _Busy = true;
        try
        {
            result = await _Runner.RunBulkAsync(confirm, call, label, NameOf);
        }
        finally
        {
            _Busy = false;
        }

        // Nothing started: the selection stays, to correct and run again.
        if (result is null || result.Succeeded == 0)
            return;

        _Selected.Clear();
        _SelectedDocker.Clear();
        _Panel = BulkPanel.None;
        await LoadAsync();
    }

    private void OnInventoryChanged(string datacenterId)
    {
        if (datacenterId != _DatacenterId && !IsAll)
            return;
        var token = _Debounce.Renew();
        _ = _Settings.DebounceAsync(token).ContinueWith(t =>
        {
            if (!t.IsCanceled)
                _ = InvokeAsync(LoadAsync);
        }, TaskScheduler.Default);
    }
}
