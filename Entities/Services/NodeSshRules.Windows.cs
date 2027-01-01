namespace Entities.Services;

/// <summary>
///     Windows VMs (Windows part): Windows Update through the QEMU agent, in PowerShell (COM API Microsoft.Update.Session: search,
///     download, installation KB by KB, HRESULT code of each one, reboot requested), without RDP or WinRM; programs through winget
///     if it is there. Same commands as Linux (pkg-update, pkg-status, pkg-pending): the node script recognizes a Windows VM through
///     the agent (get-osinfo). The PowerShell scripts are installed encoded (base 64): their variables (id, mode, additional
///     updates) are added by the node script after checking the argument, never received as is.
/// </summary>
public static partial class NodeSshRules
{
    /// <summary>
    ///     Windows Update categories (stable identifiers, whatever the Windows language): security and critical ("Security only"),
    ///     drivers and upgrades (excluded by default from "All").
    /// </summary>
    public const string CategorySecurity = "0fa1201d-4330-4fa8-8ae9-b877473b6441";

    public const string CategoryCritical = "e6cf1350-c01b-414d-a61f-263d14d133b4";
    public const string CategoryUpgrades = "3689bdc8-b205-4af4-8d4a-a63924c5e9d5";
    public const string CategoryDrivers = "ebfc1fc5-71a4-4f7b-9aca-3b9a503104a0";
}
