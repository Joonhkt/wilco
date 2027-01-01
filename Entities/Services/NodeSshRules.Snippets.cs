namespace Entities.Services;

/// <summary>
///     QEMU agent in new VMs: "snippet-agent &lt;storage&gt;" writes on the node a cloud-init snippet with fixed content (nothing comes
///     from the user), in a storage that accepts the "snippets" content. New VM adds it as "cicustom: vendor=" to VMs created from a
///     cloud-init template (<see cref="AgentSnippetRules" />): the QEMU agent is installed and started at first boot. Vendor data
///     merges with Proxmox's: account, SSH keys and IP remain.
/// </summary>
public static partial class NodeSshRules
{
    /// <summary>First version of the script that installs the QEMU agent snippet.</summary>
    public const int AgentSnippetSince = 28;

    /// <summary>Script version whose snippet also unblocks guest-exec on Alma, Rocky and RHEL (<see cref="QemuGaRules" />); not yet installed on the nodes, like 29.</summary>
    public const int AgentSnippetQgaSince = 29;

    /// <summary>Name of the file placed in the "snippets" folder of the storage.</summary>
    public const string AgentSnippetFile = "wilco-agent.yaml";

    /// <summary>
    ///     Content of the snippet, in pure ASCII (it goes into the VM), without apostrophes (strings between apostrophes in the script):
    ///     the qemu-guest-agent package installed, the service started, then (Alma, Rocky, RHEL) guest-exec unblocked in
    ///     /etc/sysconfig/qemu-ga by <see cref="QemuGaRules.UnblockScript" />, which does nothing without that file (Debian and Ubuntu
    ///     unchanged).
    /// </summary>
    public static string AgentSnippet { get; } =
        "#cloud-config\n"
        + "packages:\n"
        + "  - qemu-guest-agent\n"
        + QemuGaRules.WriteFilesBlock()
        + "runcmd:\n"
        + "  - [systemctl, enable, --now, qemu-guest-agent]\n"
        + $"  - [sh, {QemuGaRules.VmScriptPath}]\n";

    /// <summary>First version of the script that writes and removes a VM's free-form user-data ("snippet-user", "snippet-user-remove").</summary>
    public const int UserDataSince = 56;
}
