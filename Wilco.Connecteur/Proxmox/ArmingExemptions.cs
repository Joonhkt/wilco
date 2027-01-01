using System.Text.RegularExpressions;
using Entities.Services;

namespace Wilco.Connecteur.Proxmox;

/// <summary>
///     Allowlist of the writes exempt from arming (pure core, tested): they do not modify the VM
///     and are used daily. The veto of <c>ProxmoxClientFactory.CreateWriter</c> consults it, still within
///     <c>ProxmoxClient</c>.SendAsync: the mandatory passage stays the same, rights (roles) are checked by the controllers, and these
///     operations go through GuestOperationsService.ExecuteAsync, so are audited (success and failure). A read-only client still refuses
///     them. Any other write requires arming, including the shell of a node (node termproxy). On a production armed by passkey, the
///     two console exemptions fall (<c>Veto.Dispense</c>): the console is signed.
/// </summary>
public static partial class ArmingExemptions
{
    /// <summary>Opening the console of a VM or container (vncproxy): a single-use session, nothing is modified.</summary>
    public const string Console = "console";

    /// <summary>
    ///     Terminal of a VM or container (guest termproxy, automatic console): a single-use session like its
    ///     vncproxy, nothing is modified; opening audited under the console, "VM console" right checked. No field, except the serial port
    ///     of a VM (<c>serial=serial0</c> to <c>serial3</c>); any other option requires arming.
    /// </summary>
    public const string GuestTerminal = "terminal d'un invité";

    /// <summary>
    ///     Backup of a single VM (vzdump with a single number): a copy, the VM is not modified. The "stop" mode (the VM is stopped during
    ///     the copy) always requires arming, like a request without mode (the node default may be "stop") or without <c>remove=0</c> (the
    ///     retention of the storage would then erase older backups).
    /// </summary>
    public const string GuestBackup = "sauvegarde d'une VM";

    /// <summary>
    ///     Backup of a host's configuration ("host-backup" of the SSH key): a copy to the PBS, then the pruning of the excess
    ///     copies of this host only, like the kept copies of a VM; the node is not modified. Read by the veto of
    ///     <c>ProxmoxClientFactory.EnsureNodeCommandArmedAsync</c>, audited
    ///     (success and failure), UserRoles.BackupHosts roles checked. Restore ("host-restore") and script update always
    ///     require arming.
    /// </summary>
    public const string HostBackup = "sauvegarde d'un nœud";

    /// <summary>Name of the exemption covering this command of the maintenance SSH key, null if it requires arming.</summary>
    public static string? Match(NodeSshCommand command) => command == NodeSshCommand.HostBackup ? HostBackup : null;

    /// <summary>
    ///     Update of a server's script at wilco startup: <c>WILCO_SCRIPTS_AUTO=true</c> in the docker compose is
    ///     the administrator's consent for THIS action only ("self-update", embedded signed script), under the system identity
    ///     <see cref="ScriptsAutoPrincipal" />, audited (success and failure). Nothing else: any other command, or another author, requires arming.
    /// </summary>
    public const string ScriptsAuto = "mise à jour des scripts au démarrage";

    /// <summary>Identifier of the system user "wilco (startup)", the only author <see cref="ScriptsAuto" /> covers.</summary>
    public const string ScriptsAutoPrincipal = "system:scripts-auto";

    /// <summary>
    ///     <see cref="ScriptsAuto" /> if the command is "self-update", the author of the signed order is the system user
    ///     <see cref="ScriptsAutoPrincipal" /> and the connector has received consent (<paramref name="optIn" />); null otherwise.
    /// </summary>
    public static string? MatchScriptsAuto(NodeSshCommand command, string? author, bool system, bool optIn) =>
        optIn && system && command == NodeSshCommand.SelfUpdate && string.Equals(author, ScriptsAutoPrincipal, StringComparison.Ordinal) ? ScriptsAuto : null;

    /// <summary>
    ///     Only fields admitted in an exempt backup (those GuestOperationsService.BackupAsync sends): closed list, not a
    ///     blocklist. Any other vzdump field (all, pool, exclude, prune-backups, script, mailto, dumpdir, etc.) requires arming.
    /// </summary>
    private static readonly string[] _BackupFields = ["vmid", "storage", "mode", "notes-template", "protected", "compress", "remove"];

    /// <summary>Backup modes that do not modify the VM ("stop" stops it: arming).</summary>
    private static readonly string[] _BackupModes = ["snapshot", "suspend"];

    /// <summary>Name of the exemption covering this write, null if it requires arming.</summary>
    public static string? Match(HttpMethod method, string path, IEnumerable<KeyValuePair<string, string?>>? form)
    {
        ArgumentNullException.ThrowIfNull(method);
        // Parameters in the URL (Proxmox reads them like those of the form) or "." / ".." segment: never exempted.
        var bare = (path ?? "").Trim('/');
        if (method != HttpMethod.Post || bare.Contains('?', StringComparison.Ordinal) || bare.Split('/').Any(s => s.Length > 0 && s.All(c => c == '.')))
            return null;

        if (ConsolePath().IsMatch(bare))
            return Console;

        if (GuestTerminalPath().IsMatch(bare))
        {
            var sent = (form ?? []).Where(kv => kv.Value is not null).ToList();
            return sent.Count == 0 || (sent is [{ Key: "serial", Value: { } port }] && SerialPort().IsMatch(port)) ? GuestTerminal : null;
        }

        if (!BackupPath().IsMatch(bare))
            return null;

        var fields = (form ?? []).Where(kv => kv.Value is not null).ToList();
        if (fields.Any(kv => !_BackupFields.Contains(kv.Key, StringComparer.Ordinal))
            || fields.Any(kv => kv.Key == "mode" && !_BackupModes.Contains(kv.Value, StringComparer.Ordinal)))
            return null;

        // The mode is required: without it Proxmox takes the node default (/etc/vzdump.conf), which may be "stop".
        if (fields.Count(kv => kv.Key == "mode") != 1)
            return null;
        // Same for the removal of older backups, which Proxmox does unless told otherwise.
        if (fields.Where(kv => kv.Key == "remove").ToList() is not [{ Value: "0" }])
            return null;
        var vmIds = fields.Where(kv => kv.Key == "vmid").ToList();
        return vmIds.Count == 1 && VmId().IsMatch(vmIds[0].Value!) ? GuestBackup : null;
    }

    [GeneratedRegex(@"^nodes/[A-Za-z0-9.-]+/(qemu|lxc)/[0-9]+/vncproxy\z")]
    private static partial Regex ConsolePath();

    [GeneratedRegex(@"^nodes/[A-Za-z0-9.-]+/(qemu|lxc)/[0-9]+/termproxy\z")]
    private static partial Regex GuestTerminalPath();

    [GeneratedRegex(@"^serial[0-3]\z")]
    private static partial Regex SerialPort();

    [GeneratedRegex(@"^nodes/[A-Za-z0-9.-]+/vzdump\z")]
    private static partial Regex BackupPath();

    [GeneratedRegex(@"^[0-9]+\z")]
    private static partial Regex VmId();
}
