using Entities.Constants;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     MCP tools "Writes: VM and CT": arming actions of the tools that change a VM, one per on-screen action and under
///     its number (docs/numeros.md, never a new one). Requested by an MCP tool only: their approval only holds for the tool that requested it.
/// </summary>
public static partial class TokenArmingRules
{
    public const string GuestStartup = "startup";
    public const string GuestAgent = "agent";
    public const string CpuType = "cpu-type";
    public const string IoLimits = "io-limits";
    public const string NicLink = "nic-link";
    public const string PendingRevert = "pending-revert";
    public const string Notes = "notes";
    public const string Tags = "tags";
    public const string GuestPool = "guest-pool";
    public const string Protection = "protection";
    public const string Template = "template";
    public const string Cdrom = "cdrom";
    public const string RemoveDisk = "remove-disk";
    public const string EditDisk = "edit-disk";
    public const string DetachDisk = "detach-disk";
    public const string AttachDisk = "attach-disk";
    public const string BootOrder = "boot-order";
    public const string CloudInitDrive = "cloudinit-drive";
    public const string EditNetwork = "edit-network";
    public const string RemoveNetwork = "remove-network";
    public const string ContainerOptions = "container-options";
    public const string MountPoint = "mount-point";
    public const string ContainerConvert = "container-convert";
    public const string Device = "device";
    public const string UserPassword = "user-password";
    public const string Firewall = "firewall";
    public const string Ha = "ha";
    public const string HaRepair = "ha-repair";
    public const string HaRemove = "ha-remove";
    public const string Unlock = "unlock";

    private static IEnumerable<TokenArmingGesture> EcrVmGestures() =>
    [
        new(GuestStartup, 18, Messages.TokenArming_Gesture_GuestStartup, McpOnly: true),
        new(Protection, 39, Messages.TokenArming_Gesture_Protection, McpOnly: true),
        new(Device, 40, Messages.TokenArming_Gesture_Device, McpOnly: true),
        new(ContainerOptions, 44, Messages.TokenArming_Gesture_ContainerOptions, McpOnly: true),
        new(MountPoint, 45, Messages.TokenArming_Gesture_MountPoint, McpOnly: true),
        new(ContainerConvert, 46, Messages.TokenArming_Gesture_ContainerConvert, McpOnly: true),
        new(Ha, 23, Messages.TokenArming_Gesture_Ha, McpOnly: true),
        new(HaRepair, 24, Messages.TokenArming_Gesture_HaRepair, McpOnly: true),
        new(HaRemove, 25, Messages.TokenArming_Gesture_HaRemove, McpOnly: true),
        new(PendingRevert, 50, Messages.TokenArming_Gesture_PendingRevert, McpOnly: true),
        new(Firewall, 51, Messages.TokenArming_Gesture_Firewall, McpOnly: true),
        new(GuestAgent, 52, Messages.TokenArming_Gesture_GuestAgent, McpOnly: true),
        new(Unlock, 57, Messages.TokenArming_Gesture_Unlock, McpOnly: true),
        new(Notes, 58, Messages.TokenArming_Gesture_Notes, McpOnly: true),
        new(CpuType, 59, Messages.TokenArming_Gesture_CpuType, McpOnly: true),
        new(Tags, 60, Messages.TokenArming_Gesture_Tags, McpOnly: true),
        new(GuestPool, 61, Messages.TokenArming_Gesture_GuestPool, McpOnly: true),
        new(Cdrom, 64, Messages.TokenArming_Gesture_Cdrom, McpOnly: true),
        new(NicLink, 68, Messages.TokenArming_Gesture_NicLink, McpOnly: true),
        new(Template, 74, Messages.TokenArming_Gesture_Template, McpOnly: true),
        new(UserPassword, 75, Messages.TokenArming_Gesture_UserPassword, McpOnly: true),
        new(EditNetwork, 79, Messages.TokenArming_Gesture_EditNetwork, McpOnly: true),
        new(RemoveDisk, 80, Messages.TokenArming_Gesture_RemoveDisk, McpOnly: true),
        new(RemoveNetwork, 83, Messages.TokenArming_Gesture_RemoveNetwork, McpOnly: true),
        new(IoLimits, 84, Messages.TokenArming_Gesture_IoLimits, McpOnly: true),
        new(EditDisk, 93, Messages.TokenArming_Gesture_EditDisk, McpOnly: true),
        new(DetachDisk, 94, Messages.TokenArming_Gesture_DetachDisk, McpOnly: true),
        new(AttachDisk, 95, Messages.TokenArming_Gesture_AttachDisk, McpOnly: true),
        new(BootOrder, 96, Messages.TokenArming_Gesture_BootOrder, McpOnly: true),
        new(CloudInitDrive, 98, Messages.TokenArming_Gesture_CloudInitDrive, McpOnly: true)
    ];

    /// <summary>Capability (Permissions page) that the API checks for an action of the "Writes: VM and CT" MCP tools; null for an unknown action.</summary>
    private static string? EcrVmCapability(string gesture) => gesture switch
    {
        UserPassword => Capabilities.VmCommand,
        ContainerConvert => Capabilities.VmBackups,
        Ha or HaRepair or HaRemove => Capabilities.VmHa,
        GuestStartup or Protection or Device or ContainerOptions or MountPoint or PendingRevert or Firewall or GuestAgent or Unlock or Notes or CpuType or Tags
            or GuestPool or Cdrom or NicLink or Template or EditNetwork or RemoveDisk or RemoveNetwork or IoLimits or EditDisk or DetachDisk
            or AttachDisk or BootOrder or CloudInitDrive => Capabilities.VmConfig,
        _ => null
    };
}
