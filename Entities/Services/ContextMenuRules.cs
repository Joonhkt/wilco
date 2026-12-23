using Entities.Constants;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>What an item of the right-click menu does.</summary>
public enum ContextMenuKind
{
    /// <summary>Page of the application.</summary>
    Link,

    /// <summary>Proxmox interface, in a new tab.</summary>
    External,

    /// <summary>Start, shut down or reboot the VM (confirmation and arming).</summary>
    Power,

    /// <summary>VM console, in a separate window.</summary>
    Console,

    /// <summary>Action of the page on the ticked VMs (migrate, back up): the page runs it (<see cref="ContextMenuItem.Command" />).</summary>
    Command,

    Separator
}

/// <summary>Item of the right-click menu; <see cref="Disabled" /> says why it is greyed out (null: enabled).</summary>
public sealed record ContextMenuItem(ContextMenuKind Kind, string Label = "", string Icon = "", string? Href = null, PowerAction? Power = null,
    string? Disabled = null, string? Command = null, ActionTone? Tone = null)
{
    public static ContextMenuItem Separator { get; } = new(ContextMenuKind.Separator);

    public bool Enabled => Disabled is null;

    /// <summary>
    ///     Color class of the item: that of its action, like the buttons (green start, red shut down, blue
    ///     reboot); nothing for a link or an item without an action in the table. <see cref="Tone" /> given (Docker actions): its color, in
    ///     all languages (the English label is not in the verb table).
    /// </summary>
    public string? ToneCss => Tone is { } given ? ActionTones.Css(given)
        : Power is { } action ? ActionTones.Css(ActionTones.Of(action))
        : Kind == ContextMenuKind.Command && ActionTones.OfLabel(Label) is { } tone ? ActionTones.Css(tone) : null;
}

/// <summary>Right-click menu: name and icon of the targeted object (header), then its items.</summary>
public sealed record ContextMenu(string Title, string Icon, IReadOnlyList<ContextMenuItem> Items);

/// <summary>
///     Pure core of the right-click menu on a VM, a node, a storage or a datacenter: allowed commands first, then the links.
///     A missing feature hides the item; "view as", a lock or an unsuitable state grey it out. Nothing new: each
///     item reuses an action already offered elsewhere (inventory row, VM page, maintenance wizard).
/// </summary>
public static class ContextMenuRules
{
    /// <summary>Power actions offered, like the "…" circle of an inventory row.</summary>
    private static readonly (PowerAction Action, Func<string> Label, string Icon)[] _Power =
    [
        (PowerAction.Start, () => Messages.Ui_Ctx_Start, CommandIcons.Start),
        (PowerAction.Shutdown, () => Messages.Ui_Ctx_Shutdown, "bi-power"),
        (PowerAction.Reboot, () => Messages.Ui_Ctx_Reboot, CommandIcons.Reboot)
    ];

    private const string ProxmoxIcon = "bi-box-arrow-up-right";

    /// <summary>Menu of a VM or a container.</summary>
    /// <param name="guest">The VM.</param>
    /// <param name="proxmoxUi">Proxmox interface of its datacenter (null: unknown to this person).</param>
    /// <param name="can">The feature on this VM (its datacenter, its pool or its VMID).</param>
    /// <param name="viewingAs">"View as": read-only.</param>
    /// <param name="migrateInPlace">The page opens the migration dialog in place (inventory): "Migrate" is an action, no longer a link to the VM page.</param>
    public static ContextMenu Guest(GuestSummary guest, string? proxmoxUi, Func<string, bool> can, bool viewingAs, bool migrateInPlace = false)
    {
        ArgumentNullException.ThrowIfNull(guest);
        ArgumentNullException.ThrowIfNull(can);
        var locked = GuestLockRules.IsBusyLock(guest.Lock);
        string? Blocked(bool possible) => viewingAs ? Messages.Ui_Ctx_ViewingAs : locked ? GuestLockRules.Tooltip : possible ? null : Messages.Ui_Ctx_NotNow;
        var migrateBlocked = Blocked(true);

        var sheet = AppLinks.Guest(guest.DatacenterId, guest.VmId);
        var commands = new List<ContextMenuItem>();
        // Template: no Start, no Shut down, no Reboot, hidden as on its row (it does not power on).
        if (can(Capabilities.VmPower) && !guest.IsTemplate)
        {
            commands.AddRange(_Power.Select(p => new ContextMenuItem(ContextMenuKind.Power, p.Label(), p.Icon, Power: p.Action,
                Disabled: Blocked(GuestPowerRules.IsAllowed(p.Action, guest.Type, guest.Status, null, guest.IsTemplate)))));
        }

        // The console stays open during a task (only reading and the console do).
        if (guest.IsRunning && can(Capabilities.VmConsole))
            commands.Add(new ContextMenuItem(ContextMenuKind.Console, Messages.Ui_Ctx_Console, CommandIcons.Console, Disabled: viewingAs ? Messages.Ui_Ctx_ViewingAs : null));
        if (can(Capabilities.VmMigrate))
        {
            commands.Add(migrateInPlace
                ? new ContextMenuItem(ContextMenuKind.Command, Messages.Ui_Ctx_Migrate, CommandIcons.Migrate, Command: MigrateCommand, Disabled: migrateBlocked)
                : Link(Messages.Ui_Ctx_Migrate, CommandIcons.Migrate, $"{sheet}?tab=migration", migrateBlocked));
        }
        if (can(Capabilities.VmBackups))
            commands.Add(Link(Messages.Ui_Ctx_Backup, CommandIcons.Backup, $"{sheet}?tab=backups", Blocked(true)));
        if (can(Capabilities.VmDisks))
            commands.Add(Link(Messages.Ui_Ctx_MoveDisks, CommandIcons.MoveDisk, $"{sheet}?tab=disks", Blocked(true)));

        var links = new List<ContextMenuItem> { Link(Messages.Ui_Ctx_GuestSheet, "bi-pc-display", sheet) };
        if (proxmoxUi is not null)
            links.Add(Proxmox(WebLinks.Guest(proxmoxUi, guest.Type, guest.VmId)));
        return new ContextMenu(guest.Name, guest.Type == GuestType.Lxc ? "bi-box" : "bi-display", Join(commands, links));
    }

    /// <summary>"Migrate the ticked VMs" action of a selection menu.</summary>
    public const string MigrateCommand = "migrate";

    /// <summary>"Back up the ticked VMs" action of a selection menu.</summary>
    public const string BackupCommand = "backup";

    /// <summary>
    ///     Right-click menu on one ticked VM among several: the actions apply to all ticked VMs, like the bulk
    ///     bar ("Start 3", "Shut down 3", "Reboot 3", Migrate, Back up). An action that no ticked VM
    ///     allows is greyed out; a missing feature hides it.
    /// </summary>
    /// <param name="name">Name of the clicked VM (header).</param>
    /// <param name="count">Ticked VMs.</param>
    /// <param name="canPower">"Start, shut down" feature on the ticked VMs.</param>
    /// <param name="powerAllowed">At least one ticked VM lends itself to the action.</param>
    /// <param name="canMigrate">"Migrate" feature.</param>
    /// <param name="migrateBlocked">Reason that prevents migrating (several datacenters); null: allowed.</param>
    /// <param name="canBackup">"Back up" feature.</param>
    /// <param name="backupBlocked">Reason that prevents backing up; null: allowed.</param>
    /// <param name="viewingAs">"View as": read-only.</param>
    /// <param name="powerCount">Ticked VMs that lend themselves to each action (label "Start the 2 stopped ones"); null: all of them.</param>
    public static ContextMenu Selection(string name, int count, bool canPower, Func<PowerAction, bool> powerAllowed, bool canMigrate, string? migrateBlocked,
        bool canBackup, string? backupBlocked, bool viewingAs, Func<PowerAction, int>? powerCount = null)
    {
        ArgumentNullException.ThrowIfNull(powerAllowed);
        var items = new List<ContextMenuItem>();
        if (canPower)
        {
            items.AddRange(_Power.Select(p => new ContextMenuItem(ContextMenuKind.Power, SelectionLabel(p.Action, p.Label(), count, powerCount?.Invoke(p.Action) ?? count),
                    p.Icon, Power: p.Action,
                Disabled: viewingAs ? Messages.Ui_Ctx_ViewingAs : powerAllowed(p.Action) ? null : Messages.Ui_Ctx_NotNow)));
        }

        if (canMigrate)
            items.Add(new ContextMenuItem(ContextMenuKind.Command, Messages.Ui_Ctx_Migrate, CommandIcons.Migrate, Command: MigrateCommand,
                Disabled: viewingAs ? Messages.Ui_Ctx_ViewingAs : migrateBlocked));
        if (canBackup)
            items.Add(new ContextMenuItem(ContextMenuKind.Command, Messages.Ui_Ctx_Backup, CommandIcons.Backup, Command: BackupCommand,
                Disabled: viewingAs ? Messages.Ui_Ctx_ViewingAs : backupBlocked));
        return new ContextMenu(string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Ui_Ctx_SelectionTitle, name, count), "bi-check2-square", items);
    }

    /// <summary>
    ///     "Start 3" when all the ticked ones lend themselves to it; otherwise those that do, named by their state:
    ///     "Start the 2 stopped ones", "Shut down the running VM".
    /// </summary>
    public static string SelectionLabel(PowerAction action, string verb, int count, int allowed)
    {
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        if (allowed >= count || allowed <= 0)
            return string.Format(culture, Messages.Ui_Ctx_OnSelection, verb, count);
        var stopped = action == PowerAction.Start;
        return allowed == 1
            ? string.Format(culture, Messages.Ui_Ctx_OnSelectionOne, verb, stopped ? Messages.Ui_Ctx_StateStopped : Messages.Ui_Ctx_StateRunning)
            : string.Format(culture, Messages.Ui_Ctx_OnSelectionSome, verb, allowed, stopped ? Messages.Ui_Ctx_StateStoppedMany : Messages.Ui_Ctx_StateRunning);
    }

    /// <summary>
    ///     Menu of a node. <paramref name="can" />: the feature on the node's datacenter; for <see cref="Capabilities.Infrastructure" />,
    ///     does the person read it in full (node page, updates)?
    /// </summary>
    public static ContextMenu Node(string datacenterId, string node, string? proxmoxUi, Func<string, bool> can, bool viewingAs)
    {
        ArgumentNullException.ThrowIfNull(can);
        var commands = new List<ContextMenuItem>();
        if (can(Capabilities.NodesMaintenance))
        {
            var blocked = viewingAs ? Messages.Ui_Ctx_ViewingAs : null;
            commands.Add(Link(Messages.Ui_Ctx_Maintenance, CommandIcons.Maintenance, MaintenancePlanner.WizardPath(datacenterId, node), blocked));
            commands.Add(Link(Messages.Ui_Ctx_NodeReboot, CommandIcons.Reboot,
                MaintenancePlanner.WizardPath(datacenterId, node, MaintenancePlanner.PresetReboot), blocked));
        }

        if (can(Capabilities.VmCreate))
            commands.Add(NewVm(datacenterId, node, viewingAs));

        var whole = can(Capabilities.Infrastructure);
        var links = new List<ContextMenuItem>();
        if (whole)
            links.Add(Link(Messages.Ui_Ctx_NodeSheet, "bi-hdd-rack", AppLinks.Node(datacenterId, node)));
        links.Add(Link(Messages.Ui_Ctx_NodeGuests, "bi-hdd-stack", AppLinks.NodeInventory(datacenterId, node)));
        if (whole)
            links.Add(Link(Messages.Ui_Ctx_Updates, "bi-arrow-down-circle", AppLinks.Node(datacenterId, node, "updates")));
        if (proxmoxUi is not null)
            links.Add(Proxmox(WebLinks.Node(proxmoxUi, node)));
        return new ContextMenu(node, "bi-hdd-rack", Join(commands, links));
    }

    /// <summary>Menu of a storage seen by a node.</summary>
    /// <summary>"Edit" of a storage (Storage tab of the datacenter): the page opens its dialog.</summary>
    public const string StorageEditCommand = "storage-edit";

    /// <summary>"Remove from Proxmox" of a storage: the page opens its dialog.</summary>
    public const string StorageRemoveCommand = "storage-remove";

    /// <summary>"Prune by the retention rule" command (storage that takes backups).</summary>
    public const string StoragePurgeCommand = "storage-purge";

    /// <summary>
    ///     Menu of a storage: with <paramref name="canManage" /> (Storage tab, node maintenance), "Edit" and "Remove from
    ///     Proxmox" (red) first, then the links.
    /// </summary>
    public static ContextMenu Storage(string datacenterId, string node, string storage, string? proxmoxUi, Func<string, bool> can, bool canManage = false,
        bool canPurge = false)
    {
        ArgumentNullException.ThrowIfNull(can);
        var commands = canManage
            ? new List<ContextMenuItem>
            {
                new(ContextMenuKind.Command, Messages.Ui_Ctx_StorageEdit, "bi-pencil", Command: StorageEditCommand),
                new(ContextMenuKind.Command, Messages.Ui_Ctx_StorageRemove, "bi-x-circle", Command: StorageRemoveCommand, Tone: ActionTone.Red)
            }
            : [];
        // "Prune by the rule" for a storage that takes backups, after "Edit" (at the top, it would pass for the
        // main action, even without a retention rule).
        if (canManage && canPurge)
            commands.Insert(1, new(ContextMenuKind.Command, Messages.Ui_Ctx_StoragePurge, "bi-scissors", Command: StoragePurgeCommand));
        var links = new List<ContextMenuItem>();
        if (can(Capabilities.Infrastructure))
            links.Add(Link(Messages.Ui_Ctx_NodeStorages, "bi-hdd-rack", AppLinks.Node(datacenterId, node, "storage")));
        if (proxmoxUi is not null)
            links.Add(Proxmox(WebLinks.Storage(proxmoxUi, node, storage)));
        return new ContextMenu(storage, "bi-database", Join(commands, links));
    }

    /// <summary>Menu of a datacenter.</summary>
    public static ContextMenu Datacenter(string datacenterId, string name, string? proxmoxUi, Func<string, bool> can, bool viewingAs = false)
    {
        ArgumentNullException.ThrowIfNull(can);
        var commands = new List<ContextMenuItem>();
        if (can(Capabilities.VmCreate))
            commands.Add(NewVm(datacenterId, null, viewingAs));
        var links = new List<ContextMenuItem>
        {
            Link(Messages.Ui_Ctx_Open, "bi-buildings", AppLinks.Datacenter(datacenterId)),
            Link(Messages.Ui_Ctx_Inventory, "bi-hdd-stack", AppLinks.Inventory(datacenterId))
        };
        if (can(Capabilities.Infrastructure))
            links.Add(Link(Messages.Ui_Ctx_Reports, "bi-clipboard-data", "/reports"));
        if (proxmoxUi is not null)
            links.Add(Proxmox(WebLinks.Root(proxmoxUi)));
        return new ContextMenu(name, "bi-buildings", Join(commands, links));
    }

    /// <summary>"Create" (VM, LXC, Docker): the datacenter inventory opens the dialog (node chosen in advance from a node).</summary>
    private static ContextMenuItem NewVm(string datacenterId, string? node, bool viewingAs) =>
        Link(Messages.Ui_Ctx_NewVm, CommandIcons.Create,
            $"/inventory?dc={AppLinks.Dc(datacenterId)}&new=1{(node is null ? "" : $"&node={Uri.EscapeDataString(node)}")}",
            viewingAs ? Messages.Ui_Ctx_ViewingAs : null);

    private static ContextMenuItem Link(string label, string icon, string href, string? disabled = null) =>
        new(ContextMenuKind.Link, label, icon, href, Disabled: disabled);

    private static ContextMenuItem Proxmox(string href) => new(ContextMenuKind.External, Messages.Ui_Ctx_Proxmox, ProxmoxIcon, href);

    /// <summary>Commands, a separator, then the links (the separator only if it splits two groups).</summary>
    private static List<ContextMenuItem> Join(List<ContextMenuItem> commands, List<ContextMenuItem> links) =>
        commands.Count == 0 ? links : [.. commands, ContextMenuItem.Separator, .. links];
}
