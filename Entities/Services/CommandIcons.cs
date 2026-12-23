using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Icons of the command buttons: those that act on the infrastructure or launch, stop or resume a process (starting
///     a VM, running maintenance, interrupting a job…). A command keeps the same icon on every page, and so does the button of its
///     confirmation (<c>ConfirmDialogRequest.Icon</c>). The other buttons also carry a small icon before their
///     text, the one that says the action; never a "+" before a creation.
/// </summary>
public static class CommandIcons
{
    // VM life cycle (like the Proxmox buttons: a clean shutdown, a clearly distinct forced stop, a reboot).

    /// <summary>Start; also "Run" an operation, a tool, the maintenance.</summary>
    public const string Start = "bi-play-fill";

    /// <summary>Stop (clean shutdown by the OS); also stopping a Semaphore task.</summary>
    public const string Shutdown = "bi-stop-fill";

    /// <summary>Forced stop (power off the VM): the stop sign, clearly distinct from the clean shutdown.</summary>
    public const string Stop = "bi-x-octagon";

    /// <summary>Restart (same icon as the "restart required" badges).</summary>
    public const string Reboot = "bi-arrow-repeat";

    /// <summary>Reset (forced hardware reset, like the reset button on the case: the lightning bolt, not a return arrow).</summary>
    public const string Reset = "bi-lightning-charge";

    public const string Suspend = "bi-pause-fill";

    /// <summary>Resume a suspended VM.</summary>
    public const string Resume = "bi-play-circle";

    // VM operations.

    public const string Migrate = "bi-arrow-left-right";

    /// <summary>Move to another datacenter, next to Migrate.</summary>
    public const string Relocate = "bi-truck";

    /// <summary>Create an empty VM installed from an ISO ("New VM…", confirmation, audit): never a "+" before a button.</summary>
    public const string CreateVm = "bi-disc";

    /// <summary>"Create" (VM, LXC or Docker stack): inventory button, right-click menu, palette; never a "+".</summary>
    public const string Create = "bi-stars";

    /// <summary>Console (VNC in the page) or remote desktop (lab RDP).</summary>
    public const string Console = "bi-display";

    /// <summary>Send Ctrl+Alt+Del to the console.</summary>
    public const string SendKeys = "bi-keyboard";

    /// <summary>Close the console.</summary>
    public const string Disconnect = "bi-x-circle";

    /// <summary>Plug a network card back in (VM page › Resources › Network).</summary>
    public const string NicPlug = "wi-rj45-cable";

    /// <summary>Unplug a network card, and "unplugged" badge.</summary>
    public const string NicUnplug = "wi-rj45-cable-off";

    /// <summary>Take a snapshot.</summary>
    public const string Snapshot = "bi-camera";

    /// <summary>Roll back to a snapshot (restore it).</summary>
    public const string Rollback = "bi-skip-backward";

    public const string Backup = "bi-archive";

    /// <summary>Move a disk to another storage.</summary>
    public const string MoveDisk = "bi-device-hdd";

    /// <summary>Put a VM under HA, or change its HA state.</summary>
    public const string HaApply = "bi-shield-check";

    public const string HaRemove = "bi-shield-x";

    /// <summary>Supprimer (environnement, snapshot).</summary>
    public const string Delete = "bi-trash";

    /// <summary>Destroy a client (VM, pool, monitoring).</summary>
    public const string Destroy = "bi-trash3";

    /// <summary>Open the trash: the icon on the pages of the objects that go there (walls, firewall profiles, schedules, themes, probes).</summary>
    public const string Trash = "bi-trash3";

    // Clients.

    public const string Deploy = "bi-rocket-takeoff";

    /// <summary>Retry a failed deployment.</summary>
    public const string Relaunch = "bi-arrow-repeat";

    /// <summary>Abandon a failed deployment.</summary>
    public const string Abandon = "bi-x-circle";

    /// <summary>Reading that searches (scan vulnerabilities, detect services).</summary>
    public const string Search = "bi-search";

    // Jobs, tasks, maintenance.

    /// <summary>Interrupt a job, a Proxmox task.</summary>
    public const string Interrupt = "bi-stop-circle";

    /// <summary>Follow a task launched outside the application: it joins My tasks.</summary>
    public const string Follow = "bi-eye";

    /// <summary>Continue a job despite a failed check.</summary>
    public const string ForceContinue = "bi-skip-end-fill";

    /// <summary>"Done": manual action of a job done, the job resumes.</summary>
    public const string StepDone = "bi-check2-circle";

    /// <summary>Run a step "by hand" (go-ahead).</summary>
    public const string StepGate = "bi-play-fill";

    /// <summary>Skip a manual action of a job.</summary>
    public const string StepSkip = "bi-skip-forward";

    /// <summary>Protect a VM in Proxmox (no deletion, no restore over it): the padlock of its "protected" badge.</summary>
    public const string Protect = "bi-lock";

    /// <summary>Remove the Proxmox protection of a VM.</summary>
    public const string Unprotect = "bi-unlock2";

    /// <summary>Convert a stopped VM to a template (VM page, ⋯ menu): the layers, like the "template" badge of PBS.</summary>
    public const string ConvertToTemplate = "bi-layers";

    /// <summary>Open the maintenance wizard of a node (evacuate, update, take back).</summary>
    public const string Maintenance = "bi-wrench-adjustable";

    // Infrastructure, integrations, health.

    /// <summary>Arm a production datacenter (the armed or locked state itself is a padlock).</summary>
    public const string Arm = "bi-unlock";

    /// <summary>Refresh the data, rerun the health checks, recheck rights.</summary>
    public const string Refresh = "bi-arrow-clockwise";

    /// <summary>Refresh the list of node updates (apt update).</summary>
    public const string RefreshUpdates = "bi-cloud-arrow-down";

    /// <summary>Test the connection to a datacenter or a PBS.</summary>
    public const string TestConnection = "bi-wifi";

    /// <summary>Test an integration (test notification).</summary>
    public const string TestIntegration = "bi-send-check";

    /// <summary>Pin or replace the fingerprint of a certificate, then test again.</summary>
    public const string PinCertificate = "bi-pin-angle";

    /// <summary>Run the garbage collection (GC) of a PBS datastore.</summary>
    public const string GarbageCollect = "bi-recycle";

    /// <summary>Run the verification of a PBS datastore.</summary>
    public const string Verify = "bi-patch-check";

    // Node optimizations (maintenance SSH key).

    /// <summary>Set the CPU governor of a node.</summary>
    public const string Governor = "bi-speedometer2";

    /// <summary>Remove the "no subscription" banner of a node or a PBS.</summary>
    public const string RemoveNag = "bi-eye-slash";

    /// <summary>Update the maintenance script of a node through the SSH key.</summary>
    public const string UpdateScript = "bi-file-earmark-arrow-up";

    /// <summary>Update the packages of a VM (QEMU agent): the icon of a node update.</summary>
    public const string UpdatePackages = "bi-arrow-down-circle";

    // Labo.

    /// <summary>Return to the clean state of an environment.</summary>
    public const string CleanState = "bi-arrow-counterclockwise";

    /// <summary>Keep the current state as the clean state.</summary>
    public const string KeepState = "bi-pin";

    /// <summary>Extend an environment.</summary>
    public const string Extend = "bi-clock-history";

    /// <summary>Ask the administrators for an extension.</summary>
    public const string RequestExtension = "bi-envelope";

    /// <summary>Icon of a VM life cycle action (buttons, bulk actions, confirmations).</summary>
    public static string Power(PowerAction action) => action switch
    {
        PowerAction.Start => Start,
        PowerAction.Shutdown => Shutdown,
        PowerAction.Stop => Stop,
        PowerAction.Reboot => Reboot,
        PowerAction.Reset => Reset,
        PowerAction.Suspend => Suspend,
        PowerAction.Resume => Resume,
        _ => throw new ArgumentOutOfRangeException(nameof(action), action, null)
    };

    /// <summary>Icon of a life cycle action of a lab environment (all its VMs).</summary>
    public static string LaboPower(LaboPowerAction action) => action switch
    {
        LaboPowerAction.Start => Start,
        LaboPowerAction.Shutdown => Shutdown,
        LaboPowerAction.Reboot => Reboot,
        LaboPowerAction.Stop => Stop,
        _ => throw new ArgumentOutOfRangeException(nameof(action), action, null)
    };
}
