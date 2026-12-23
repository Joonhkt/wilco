using System.Globalization;
using System.Text.RegularExpressions;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>
///     PBS privileges the application needs, per function and per ACL path (PBS 4 API documentation):
///     <list type="bullet">
///         <item><c>status/datastore-usage</c>, <c>admin/datastore/{store}/groups|snapshots|status|namespace</c>, jobs <c>admin/verify|prune|gc</c>:
///         Datastore.Audit on <c>/datastore/{store}</c> (without it, PBS returns empty lists, filtered by rights);</item>
///         <item><c>nodes/localhost/status</c>: Sys.Audit on <c>/system/status</c> (otherwise 403);</item>
///         <item><c>nodes/localhost/tasks</c>: Sys.Audit on <c>/system/tasks</c> (otherwise only the token's tasks);</item>
///         <item><c>admin/sync</c>: Remote.Audit on <c>/remote</c>;</item>
///         <item>GC: Datastore.Modify, verification: Datastore.Verify, on <c>/datastore/{store}</c>;</item>
///         <item>stopping a task launched by an identity other than the token (vzdump backup…): Sys.Modify on <c>/system/tasks</c>
///         (PBS always lets an identity stop its own tasks). Only the Admin role gives it: PBS has no custom roles.</item>
///     </list>
///     The effective rights of a PBS token are the intersection of those of its user and its own: the fix commands
///     always target both.
/// </summary>
public static class PbsPrivileges
{
    public const string DatastoreAudit = "Datastore.Audit";
    public const string DatastoreModify = "Datastore.Modify";
    public const string DatastoreVerify = "Datastore.Verify";
    public const string SysAudit = "Sys.Audit";
    public const string SysModify = "Sys.Modify";
    public const string RemoteAudit = "Remote.Audit";

    public const string StatusPath = "/system/status";
    public const string TasksPath = "/system/tasks";
    public const string CertificatesPath = "/system/certificates";
    public const string RemotePath = "/remote";
    public const string DatastoreRoot = "/datastore";

    public static string DatastorePath(string store) => $"{DatastoreRoot}/{store}";

    /// <summary>
    ///     Real reads that confirm an announced right: GET /access/permissions may say a privilege is granted that the call itself
    ///     refuses (403). A real refusal prevails over the diagnostic (see <see cref="WithRefused" />).
    /// </summary>
    public static IReadOnlyList<(string Path, string Privilege, string Endpoint)> Probes { get; } =
        [(StatusPath, SysAudit, "nodes/localhost/status"), (CertificatesPath, SysAudit, "nodes/localhost/certificates/info")];

    /// <summary>Checks where each (path, privilege) pair refused by the real read switches to "not granted".</summary>
    public static IReadOnlyList<PbsPrivilegeCheckDto> WithRefused(IReadOnlyList<PbsPrivilegeCheckDto> checks, IReadOnlyCollection<(string Path, string Privilege)> refused) =>
        refused.Count == 0 ? checks : checks.Select(c => c.Granted && refused.Contains((c.Path, c.Privilege)) ? c with { Granted = false } : c).ToList();

    /// <summary>Paths to query (GET /access/permissions?path=…) for a set of datastores; without a known datastore, /datastore.</summary>
    public static IReadOnlyList<string> Paths(IEnumerable<string> stores)
    {
        var storePaths = StorePaths(stores);
        return [StatusPath, TasksPath, CertificatesPath, RemotePath, .. storePaths];
    }

    /// <summary>
    ///     Compares the effective privileges, path by path, with those the application needs. Essential: reading each
    ///     datastore, the server state, its tasks. Optional: syncs, stopping tasks launched elsewhere, GC and verification.
    /// </summary>
    /// <param name="stores">Known datastores (visible, or written by a PVE storage); none: the check is on /datastore.</param>
    /// <param name="privilegesAt">Effective privileges of the token on a path (empty if it has none).</param>
    public static IReadOnlyList<PbsPrivilegeCheckDto> Evaluate(IEnumerable<string> stores, Func<string, IReadOnlySet<string>> privilegesAt)
    {
        var storePaths = StorePaths(stores);
        var checks = new List<PbsPrivilegeCheckDto>();

        void Check(string function, string path, string privilege, bool optional) => checks.Add(new PbsPrivilegeCheckDto
        {
            Function = function, FunctionTexts = ResourceTexts.InEachLanguage(function), Path = path, Privilege = privilege,
            Granted = privilegesAt(path).Contains(privilege), Optional = optional
        });

        foreach (var path in storePaths)
            Check(F(Messages.Pbs_Function_Datastore, StoreLabel(path)), path, DatastoreAudit, false);
        Check(Messages.Pbs_Function_Status, StatusPath, SysAudit, false);
        Check(Messages.Pbs_Function_Tasks, TasksPath, SysAudit, false);
        Check(Messages.Pbs_Function_Certificates, CertificatesPath, SysAudit, true);
        Check(Messages.Pbs_Function_Sync, RemotePath, RemoteAudit, true);
        Check(Messages.Pbs_Function_StopTasks, TasksPath, SysModify, true);
        foreach (var path in storePaths)
        {
            Check(F(Messages.Pbs_Function_Gc, StoreLabel(path)), path, DatastoreModify, true);
            Check(F(Messages.Pbs_Function_Verify, StoreLabel(path)), path, DatastoreVerify, true);
        }

        return checks;
    }

    /// <summary>
    ///     Sentence of the banner: "The token … does not see the server state…: it lacks Sys.Audit on /system/status…".
    ///     Null if nothing essential is missing.
    /// </summary>
    public static string? Summary(string tokenId, IReadOnlyList<PbsPrivilegeCheckDto> checks)
    {
        var missing = checks.Where(c => c is { Granted: false, Optional: false }).ToList();
        if (missing.Count == 0)
            return null;
        var what = string.Join(", ", missing.Select(c => c.Function).Distinct(StringComparer.Ordinal));
        var privileges = string.Join(", ", missing.Select(c => F(Messages.Pbs_Access_PrivilegeOn, c.Privilege, c.Path)).Distinct(StringComparer.Ordinal));
        return F(Messages.Pbs_Access_Summary, tokenId, what, privileges);
    }

    /// <summary>
    ///     Action privilege (GC: Datastore.Modify, verification: Datastore.Verify) that the diagnostic says the token lacks on a
    ///     datastore (check of this datastore, or of /datastore when none was known): the failing check, otherwise null (granted,
    ///     or rights not read: PBS will decide).
    /// </summary>
    public static PbsPrivilegeCheckDto? MissingAction(PbsAccessDto? access, string store, string privilege)
    {
        if (access is not { PermissionsRead: true })
            return null;
        var path = DatastorePath(store);
        return access.Checks.FirstOrDefault(c => c is { Granted: false } && c.Privilege == privilege && (c.Path == path || c.Path == DatastoreRoot));
    }

    /// <summary>
    ///     Stopping a PBS task: PBS lets an identity stop its own tasks (those of the token: GC, verification launched from
    ///     the application); a task of another identity (<paramref name="taskUser" />, user of its UPID) requires Sys.Modify on
    ///     /system/tasks. The failing check if the diagnostic says the token does not have it, otherwise null (permitted, or rights not read: PBS
    ///     will decide).
    /// </summary>
    public static PbsPrivilegeCheckDto? MissingTaskStop(PbsAccessDto? access, string taskUser)
    {
        if (access is not { PermissionsRead: true } || string.Equals(taskUser, access.TokenId, StringComparison.Ordinal))
            return null;
        return access.Checks.FirstOrDefault(c => c is { Granted: false } && c.Privilege == SysModify && c.Path == TasksPath);
    }

    private static List<string> StorePaths(IEnumerable<string> stores)
    {
        var paths = stores.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => DatastorePath(s.Trim())).Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal).ToList();
        return paths.Count == 0 ? [DatastoreRoot] : paths;
    }

    private static string StoreLabel(string path) =>
        path == DatastoreRoot ? Messages.Pbs_Function_AllDatastores : F(Messages.Pbs_Function_OneDatastore, path[(DatastoreRoot.Length + 1)..]);
}

/// <summary>
///     Commands to copy to create or repair the tokens, generated with the identifiers entered (and not example names: copied as
///     is, a script with fixed names would set the rights on a token other than the application's).
/// </summary>
/// <summary>Access given to the PVE token by the datacenter wizard.</summary>
public enum PveTokenAccess
{
    ReadOnly,
    Manage,
    ManageAndLabo
}

public static partial class TokenCommands
{
    /// <summary>PVE role of the application, set only once on / (no other role on a deeper path, except the lab pool).</summary>
    public const string PveRole = "Wilco";

    /// <summary>PVE role of the lab, on the lab pool only.</summary>
    public const string PveLaboRole = "WilcoLabo";

    /// <summary>
    ///     Privileges of the <see cref="PveRole" /> role (Proxmox VE 9), on /: everything the application does. Pool.Audit: without it, GET /pools
    ///     comes back empty without error and /cluster/resources removes the pool of the VMs; Sys.Modify on /: Ceph noout flag, apt update, stopping a
    ///     task launched elsewhere; Sys.PowerMgmt: rebooting a node; Sys.Syslog: Logs page (syslog of the nodes); VM.Config.Cloudinit: cloud-init drive recreated in SCSI;
    ///     SDN.Audit: SDN zones; SDN.Allocate: "New VNet" (zone, VNet, subnet); Datastore.AllocateTemplate: ISO upload and download; Datastore.Allocate: deletion of an ISO;
    ///     VM.Allocate and VM.Config.HWType: New VM (disk controller); VM.Clone: new VM from a template; Pool.Allocate: VM
    ///     placed in a pool.
    /// </summary>
    public const string PveRolePrivileges =
        "VM.Audit,VM.Console,VM.PowerMgmt,VM.Snapshot,VM.Snapshot.Rollback,VM.Backup,VM.Migrate,VM.Allocate,VM.Clone,VM.Config.Disk,VM.Config.CDROM,VM.Config.HWType,VM.Config.Options," +
        "VM.Config.CPU,VM.Config.Memory,VM.Config.Network,VM.Config.Cloudinit,VM.GuestAgent.Audit,SDN.Use,SDN.Audit,SDN.Allocate,Datastore.Audit," +
        "Datastore.AllocateSpace,Datastore.AllocateTemplate,Datastore.Allocate,Pool.Audit,Pool.Allocate,Sys.Audit,Sys.Console,Sys.Modify,Sys.PowerMgmt,Sys.Syslog," +
        "Sys.Incoming,Mapping.Audit,Mapping.Modify";

    /// <summary>Privilege that an ISO upload or download requires on "/storage/{stockage}".</summary>
    public const string IsoPrivilege = "Datastore.AllocateTemplate";

    /// <summary>
    ///     Privilege that deleting an ISO requires on "/storage/{stockage}" (in <see cref="PveRolePrivileges" />:
    ///     without it, Proxmox refuses the deletion).
    /// </summary>
    public const string IsoDeletePrivilege = "Datastore.Allocate";

    /// <summary>Privilege that a new VM from a template requires on "/vms/{template}".</summary>
    public const string ClonePrivilege = "VM.Clone";

    /// <summary>
    ///     Privileges of the <see cref="PveLaboRole" /> role, on /pool/{pool}: Pool.Audit is repeated there, because the ACL of this path replaces that of /
    ///     (without it, the application does not see the pool).
    /// </summary>
    public const string PveLaboRolePrivileges = "VM.Clone,VM.Allocate,VM.Config.Cloudinit,Pool.Allocate,Pool.Audit";

    /// <summary>User of a token: "wilco@pbs!wilco" → "wilco@pbs".</summary>
    public static string UserOf(string tokenId)
    {
        var bang = tokenId.IndexOf('!', StringComparison.Ordinal);
        return (bang < 0 ? tokenId : tokenId[..bang]).Trim();
    }

    /// <summary>Token name: "wilco@pbs!wilco" → "wilco" (empty without "!").</summary>
    public static string TokenNameOf(string tokenId)
    {
        var bang = tokenId.IndexOf('!', StringComparison.Ordinal);
        return bang < 0 ? "" : tokenId[(bang + 1)..].Trim();
    }

    /// <summary>Command that checks the effective rights of a PBS token.</summary>
    public static string PbsCheck(string tokenId) => !IsSafeTokenId(tokenId) ? Refused : $"proxmox-backup-manager user permissions {Q(tokenId)} --path /";

    /// <summary>
    ///     Commands that grant a PBS token what it lacks, to it and to its user: Audit role on / for reading
    ///     (Sys.Audit, Datastore.Audit), RemoteAudit role on /remote for syncs (Remote.Audit, which the Audit role does not
    ///     give), DatastoreAdmin on /datastore for actions (optional), Admin on /system/tasks to stop tasks launched elsewhere
    ///     (optional: only PBS role that gives Sys.Modify), then the check. Empty if nothing is missing.
    /// </summary>
    public static IReadOnlyList<string> PbsFix(string tokenId, IReadOnlyList<PbsPrivilegeCheckDto> checks)
    {
        if (!IsSafeTokenId(tokenId))
            return checks.Any(c => !c.Granted) ? [Refused] : [];
        var user = UserOf(tokenId);
        var lines = new List<string>();
        var needAudit = checks.Any(c => !c.Granted && c.Privilege is PbsPrivileges.DatastoreAudit or PbsPrivileges.SysAudit);
        var needRemote = checks.Any(c => !c.Granted && c.Privilege is PbsPrivileges.RemoteAudit);
        var needAdmin = checks.Any(c => !c.Granted && c.Privilege is PbsPrivileges.DatastoreModify or PbsPrivileges.DatastoreVerify);
        var needStop = checks.Any(c => c is { Granted: false, Privilege: PbsPrivileges.SysModify, Path: PbsPrivileges.TasksPath });
        if (needAudit)
        {
            lines.Add(Messages.Pbs_Command_AuditComment);
            lines.Add($"proxmox-backup-manager acl update / Audit --auth-id {Q(user)}");
            lines.Add($"proxmox-backup-manager acl update / Audit --auth-id {Q(tokenId)}");
        }

        if (needRemote)
        {
            lines.Add(Messages.Pbs_Command_RemoteComment);
            lines.AddRange(RemoteAuditLines(tokenId));
        }

        if (needAdmin)
        {
            lines.Add(Messages.Pbs_Command_AdminComment);
            lines.Add($"proxmox-backup-manager acl update /datastore DatastoreAdmin --auth-id {Q(user)}");
            lines.Add($"proxmox-backup-manager acl update /datastore DatastoreAdmin --auth-id {Q(tokenId)}");
        }

        if (needStop)
        {
            lines.Add(Messages.Pbs_Command_StopTasksComment);
            lines.AddRange(StopTasksLines(tokenId));
        }

        if (lines.Count > 0)
        {
            lines.Add(Messages.Pbs_Command_CheckComment);
            lines.Add(PbsCheck(tokenId));
        }

        return lines;
    }

    /// <summary>Text in single quotes for the shell ("L'outil" → 'L'\''outil'), nothing is interpreted inside.</summary>
    private static string ShellQuote(string text) => "'" + text.Replace("'", "'\\''", StringComparison.Ordinal) + "'";

    /// <summary>Role of the application (or PVEAuditor in read-only) given to the token itself (privilege separation), the identifier escaped as in the scripts.</summary>
    public static string PveTokenAclCommand(string tokenId, string role = PveRole) => $"pveum aclmod / -token {Q(tokenId.Trim())} -role {Word(role)}";

    /// <summary>User, token name or identifier pasted into a script: always in single quotes.</summary>
    internal static string Q(string text) => ShellQuote(text);

    /// <summary>Word of a command to copy: as is if it only has characters without effect for the shell, otherwise in single quotes.</summary>
    internal static string Word(string text) => PlainWordPattern().IsMatch(text) ? text : ShellQuote(text);

    [GeneratedRegex(@"^[A-Za-z0-9._/@:!+,=-]+\z", RegexOptions.CultureInvariant)]
    private static partial Regex PlainWordPattern();

    /// <summary>
    ///     Safe identifier for a script: user (letters, digits, ". _ -") with its realm, and token name (letter first). Any
    ///     other ("; $( )") produces no command, only a comment.
    /// </summary>
    public static bool IsSafeTokenId(string tokenId) => SafeTokenIdPattern().IsMatch(tokenId.Trim());

    [GeneratedRegex(@"^[A-Za-z0-9._-]+@[A-Za-z0-9._-]+![A-Za-z][A-Za-z0-9._-]*\z")]
    private static partial Regex SafeTokenIdPattern();

    /// <summary>Refused script: a comment alone, nothing runs if it is pasted.</summary>
    internal static string Refused => "# " + Messages.Validation_TokenId;

    /// <summary>
    ///     Creation of the user, the token and its rights on a PBS (token guide), in numbered steps: read-only
    ///     (<paramref name="write" /> false) = read roles only (Audit on /, RemoteAudit on /remote); read and write = plus
    ///     DatastoreAdmin on /datastore and Admin on /system/tasks. Same text displayed and copied.
    /// </summary>
    public static string PbsScript(string tokenId, bool write = true)
    {
        if (!IsSafeTokenId(tokenId))
            return Refused;
        var user = UserOf(tokenId);
        var steps = new List<(string, string[])>
        {
            (Format(Messages.TokenScript_User, user), [$"proxmox-backup-manager user create {Q(user)} --comment {ShellQuote(AppIdentity.Name)}"]),
            (Format(Messages.TokenScript_PbsToken, TokenNameOf(tokenId)), [$"proxmox-backup-manager user generate-token {Q(user)} {Q(TokenNameOf(tokenId))}"]),
            (Title(Messages.Pbs_Command_AuditComment), [$"proxmox-backup-manager acl update / Audit --auth-id {Q(user)}", $"proxmox-backup-manager acl update / Audit --auth-id {Q(tokenId)}"]),
            (Title(Messages.Pbs_Command_RemoteComment), RemoteAuditLines(tokenId))
        };
        if (write)
        {
            steps.Add((Title(Messages.Pbs_Command_AdminComment), [$"proxmox-backup-manager acl update /datastore DatastoreAdmin --auth-id {Q(user)}",
                $"proxmox-backup-manager acl update /datastore DatastoreAdmin --auth-id {Q(tokenId)}"]));
            steps.Add((Title(Messages.Pbs_Command_StopTasksComment), StopTasksLines(tokenId)));
        }

        steps.Add((Title(Messages.Pbs_Command_CheckComment), [PbsCheck(tokenId)]));
        return string.Join('\n', Numbered(steps));
    }

    /// <summary>Readable script: each step preceded by "# 1. title", then its commands, one per line.</summary>
    private static string[] Numbered(IEnumerable<(string Title, string[] Lines)> steps) =>
        [.. steps.SelectMany((step, i) => (string[])[$"# {i + 1}. {step.Title}", .. step.Lines])];

    /// <summary>Step title taken from a command comment ("# Facultatif : …" → "Facultatif : …").</summary>
    private static string Title(string comment) => comment.TrimStart('#', ' ');

    private static string Format(string format, params object[] args) => string.Format(CultureInfo.CurrentCulture, format, args);

    /// <summary>RemoteAudit role (Remote.Audit) on /remote, to the user and to the token: reading of the sync jobs.</summary>
    private static string[] RemoteAuditLines(string tokenId) =>
    [
        $"proxmox-backup-manager acl update {PbsPrivileges.RemotePath} RemoteAudit --auth-id {Q(UserOf(tokenId))}",
        $"proxmox-backup-manager acl update {PbsPrivileges.RemotePath} RemoteAudit --auth-id {Q(tokenId)}"
    ];

    /// <summary>
    ///     Admin role on /system/tasks, to the user and to the token: stop a task launched by another identity (Sys.Modify). PBS has no
    ///     narrower role that gives Sys.Modify; limited to this path, it only applies to tasks (list, read, stop).
    /// </summary>
    private static string[] StopTasksLines(string tokenId) =>
    [
        $"proxmox-backup-manager acl update {PbsPrivileges.TasksPath} Admin --auth-id {Q(UserOf(tokenId))}",
        $"proxmox-backup-manager acl update {PbsPrivileges.TasksPath} Admin --auth-id {Q(tokenId)}"
    ];

    /// <summary>PVE 9 privilege that reads the addresses seen by the QEMU agent; PVE 8 does not know it.</summary>
    public const string Pve9GuestAgentPrivilege = "VM.GuestAgent.Audit";

    /// <summary>Equivalent of the PVE 9 privilege on PVE 8.</summary>
    public const string Pve8GuestAgentPrivilege = "VM.Monitor";

    /// <summary>Privileges of the role for a PVE version: <see cref="PveRolePrivileges" /> (PVE 9), with VM.Monitor instead of VM.GuestAgent.Audit on PVE 8.</summary>
    public static string PveRolePrivilegesFor(int? pveMajor) =>
        pveMajor == 8 ? PveRolePrivileges.Replace(Pve9GuestAgentPrivilege, Pve8GuestAgentPrivilege, StringComparison.Ordinal) : PveRolePrivileges;

    /// <summary>
    ///     Replayable and safe script: subshell with "set -e" (an error stops everything, never a token without rights, and the SSH session
    ///     stays open), already existing token refused before any creation, role created or rewritten.
    /// </summary>
    private static string PveWrap(string tokenId, params string[] lines)
    {
        if (!IsSafeTokenId(tokenId))
            return Refused;
        var user = UserOf(tokenId);
        var name = TokenNameOf(tokenId);
        var exists = string.Format(CultureInfo.CurrentCulture, Messages.Pbs_Command_PveTokenExists, user, name);
        string[] head =
        [
            "(",
            "set -e",
            $"if pveum user token list {Q(user)} --noborder --noheader 2>/dev/null | awk '{{print $1}}' | grep -qxF -- {Q(name)}; then echo {ShellQuote(exists)}; exit 1; fi"
        ];
        return string.Join('\n', [.. head, .. lines, ")"]);
    }

    /// <summary>Role of the application: the QEMU agent privilege is chosen in the script according to the PVE version (8.x or 9.x).</summary>
    private static string[] PveRoleLines(string role, string privileges, bool agentByVersion)
    {
        var privs = agentByVersion ? privileges.Replace(Pve9GuestAgentPrivilege, "$GA", StringComparison.Ordinal) : privileges;
        var lines = new List<string>();
        if (agentByVersion)
        {
            lines.Add(Messages.Pbs_Command_PveVersionComment);
            lines.Add($"GA={Pve9GuestAgentPrivilege}");
            lines.Add($"pveversion | grep -q 'pve-manager/8' && GA={Pve8GuestAgentPrivilege}");
        }

        lines.Add($"pveum role modify {role} --privs \"{privs}\" 2>/dev/null || pveum role add {role} --privs \"{privs}\"");
        return [.. lines];
    }

    /// <summary>
    ///     Steps of the PVE script according to the access: the user, the role (read-only: PVEAuditor, built-in role, nothing to create), its rights on /,
    ///     the lab role on its pool (management + lab), the token (after the rights: an error stops everything before a token exists), the check.
    /// </summary>
    private static IEnumerable<(string, string[])> PveSteps(string tokenId, PveTokenAccess access, string laboPool)
    {
        var user = UserOf(tokenId);
        var name = TokenNameOf(tokenId);
        yield return (Format(Messages.TokenScript_User, user), [$"pveum user add {Q(user)} --comment {ShellQuote(PveUserComment)} || true"]);
        if (access == PveTokenAccess.ReadOnly)
            yield return (Format(Messages.TokenScript_PveAuditorAcl, PveAuditorRole, user), [$"pveum aclmod / -user {Q(user)} -role {PveAuditorRole}"]);
        else
        {
            yield return (Format(Messages.TokenScript_PveRole, PveRole), PveRoleLines(PveRole, PveRolePrivileges, true));
            yield return (Format(Messages.TokenScript_PveAcl, PveRole, user), [$"pveum aclmod / -user {Q(user)} -role {PveRole}"]);
            if (access == PveTokenAccess.ManageAndLabo)
                yield return PveLaboStep(tokenId, laboPool);
        }

        yield return (Format(Messages.TokenScript_PveToken, name, user), [$"pveum user token add {Q(user)} {Q(name)} --privsep 0"]);
        yield return (Messages.TokenScript_Check, [$"pveum user token permissions {Q(user)} {Q(name)} --path /"]);
    }

    /// <summary>
    ///     Creation of the user, the role and the token (without privilege separation) on a PVE 8 or 9 node (token guide), in numbered
    ///     steps: management (read and write, default) or read-only (PVEAuditor). Same text displayed and copied.
    /// </summary>
    public static string PveScript(string tokenId, PveTokenAccess access = PveTokenAccess.Manage) =>
        PveWrap(tokenId, Numbered(PveSteps(tokenId, access == PveTokenAccess.ReadOnly ? access : PveTokenAccess.Manage, "labo")));

    /// <summary>Built-in read-only PVE role, set on / for the "Read-only" access.</summary>
    public const string PveAuditorRole = "PVEAuditor";

    /// <summary>User entered in the wizard: "robot" → "robot@pve", "robot@pam" unchanged.</summary>
    public static string PveUserOf(string user)
    {
        var trimmed = user.Trim();
        return trimmed.Contains('@', StringComparison.Ordinal) ? trimmed : trimmed + "@pve";
    }

    /// <summary>Token identifier "utilisateur@realm!nom" from the two fields of the wizard.</summary>
    public static string PveTokenIdOf(string user, string tokenName) => $"{PveUserOf(user)}!{tokenName.Trim()}";

    /// <summary>Error message if the user or the token name are not permitted by Proxmox, otherwise null.</summary>
    public static string? PveTokenError(string user, string tokenName) =>
        string.IsNullOrWhiteSpace(user) || string.IsNullOrWhiteSpace(tokenName) || !PveUserPattern().IsMatch(user.Trim()) ? Messages.Validation_TokenId
            : Entities.Validation.ProxmoxValidator.TokenId(PveTokenIdOf(user, tokenName));

    /// <summary>User safe to paste into a shell: letters, digits, ". _ -", with or without "@realm".</summary>
    [GeneratedRegex(@"^[A-Za-z0-9._-]+(@[A-Za-z0-9._-]+)?\z")]
    private static partial Regex PveUserPattern();

    /// <summary>
    ///     Commands of the "New datacenter" wizard: user, token and rights according to the chosen access (read-only: PVEAuditor on /,
    ///     management: the application role, management + lab: plus the lab role on its pool), then the verification.
    /// </summary>
    public static string PveScript(string user, string tokenName, PveTokenAccess access, string laboPool = "labo")
    {
        if (PveTokenError(user, tokenName) is { } error)
            throw new ArgumentException(error, nameof(user));

        var tokenId = PveTokenIdOf(user, tokenName);
        return PveWrap(tokenId, Numbered(PveSteps(tokenId, access, laboPool)));
    }

    /// <summary>Lab role on the lab pool (lab cluster only), for the token's user.</summary>
    public static string PveLaboScript(string tokenId, string laboPool = "labo") =>
        IsSafeTokenId(tokenId) ? string.Join('\n', Numbered([PveLaboStep(tokenId, laboPool)])) : Refused;

    private static (string, string[]) PveLaboStep(string tokenId, string laboPool) =>
    (
        Title(Format(Messages.Pbs_Command_LaboComment, laboPool)),
        [.. PveRoleLines(PveLaboRole, PveLaboRolePrivileges, false), $"pveum aclmod {Q($"/pool/{laboPool}")} -user {Q(UserOf(tokenId))} -role {PveLaboRole}"]
    );
}
