using Entities.Models;
using Entities.Resources;
using Entities.Validation;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>What prevents "Connect automatically (guest agent)" on a VM, before or after the launch.</summary>
public enum DockerAgentRefusal
{
    None,

    /// <summary>Container, template or object without a QEMU agent.</summary>
    NotVm,

    /// <summary>VM stopped.</summary>
    Stopped,

    /// <summary>The QEMU agent does not answer (option off, agent absent or silent).</summary>
    AgentSilent,

    /// <summary>Windows VM: the key command is an sh command.</summary>
    Windows,

    /// <summary>Docker absent from the VM (code 41 of the command).</summary>
    NoDocker,

    /// <summary>The account does not exist in the VM and could not be created (code 42).</summary>
    NoAccount,

    /// <summary>sudo absent from the VM (code 43): the manual command uses it too.</summary>
    NoSudo,

    /// <summary>Folder of the wilco scripts not owned by root or open to other accounts (code 48): nothing is changed.</summary>
    FolderUnsafe,

    /// <summary>visudo refuses the read rule (code 44).</summary>
    SudoRejected,

    /// <summary>Autre code de sortie non nul.</summary>
    Failed
}

/// <summary>
///     "Connect automatically (guest agent)": wilco runs in the VM, as root through the QEMU agent, the command of the
///     manual procedure (<see cref="DockerCommands.KeyCommand" />, reused as is), preceded by three read-only checks
///     (Docker, account, sudo) that exit with a known code. No more rights than the command to paste.
/// </summary>
public static class DockerAgentRules
{
    public const int NoDockerExit = 41;
    public const int NoAccountExit = 42;
    public const int NoSudoExit = 43;

    /// <summary>Exit code of the check of the read script folder (like a proxy): nothing is changed.</summary>
    public const int FolderExit = ReverseProxyAgentRules.DirectoryExit;

    /// <summary>Exit code: visudo refuses the read rule (nothing is placed in /etc/sudoers.d).</summary>
    public const int SudoRejectedExit = ReverseProxyAgentRules.SudoRejectedExit;

    /// <summary>
    ///     Script run by the agent (<c>/bin/sh -c</c>, as root), shown as is in "Connect" and pasted by hand
    ///     (<see cref="ManualCommand" />): a single text, one "# n. …" step per phase. Read and write (as before): Docker and sudo
    ///     checked, the account created if missing (without password: "*"), its key placed by itself (old wilco line replaced), the
    ///     read-only access of this instance removed, the account added to the docker group, the stacks folder given (<see cref="GiveStacks" />). Read only: Docker, sudo and visudo checked, the
    ///     scripts folder checked, the read script placed (<see cref="DockerReadRules.Helper" />), the account created if missing (removal
    ///     of write access: removed from the docker group), its key limited to the script (<see cref="DockerReadRules.KeyLine" />), the sudo rule checked
    ///     by visudo. Null if the account, the key, the label or the folder is not safe.
    /// </summary>
    public static string? Command(DockerAccessStep step, string? user, string? publicKey, string? tag, string? stacksDir = null) =>
        Parts(step, user, publicKey, tag, stacksDir) is { } parts ? string.Join("\n", parts) : null;

    /// <summary>
    ///     The agent commands, run one after the other (the next only if the previous one succeeded), each under the 4 096
    ///     bytes of a command: read only, 1. checks, 2. read script, 3. account, key and sudo rule. Joined, this is
    ///     <see cref="Command" /> (numbers carried on from one command to the next). Null like it.
    /// </summary>
    public static IReadOnlyList<string>? Parts(DockerAccessStep step, string? user, string? publicKey, string? tag, string? stacksDir = null)
    {
        if (DockerValidator.User(user) is not null || !ReverseProxyAgentRules.IsTag(tag) || DockerReadRules.WriteKeyLine(publicKey, tag!) is not { } writeLine)
            return null;
        var login = user!.Trim();
        var product = Constants.Product.Id;
        var helper = DockerReadRules.HelperPath(tag!);
        var stacks = (stacksDir ?? "").Trim().TrimEnd('/');
        if (step == DockerAccessStep.ReadWrite)
            return stacks.Length > 0 && DockerValidator.Directory(stacks) is not null ? null : Number([
            [
                (Messages.DockerScript_Check, $"umask 022\ncommand -v docker >/dev/null 2>&1 || exit {NoDockerExit}\ncommand -v sudo >/dev/null 2>&1 || exit {NoSudoExit}"),
                (F(Messages.DockerScript_Account, login), Account(login)),
                (F(Messages.DockerScript_Key, product), $"sudo -H -u {login} sh -c {Quote(KeyScript(publicKey!, tag!, writeLine))} || exit 1"),
                (Messages.DockerScript_DropRead, $"rm -f -- {DockerReadRules.SudoersFile(tag!)} {helper} || exit 1"),
                (F(Messages.DockerScript_Group, login), $"usermod -aG docker {login}{(stacks.Length > 0 ? " || exit 1" : "")}"),
                .. stacks.Length > 0 ? [(F(Messages.DockerScript_StacksFolder, stacks, login), GiveStacks(login, stacks))] : Array.Empty<(string, string)>()
            ]]);
        if (DockerReadRules.Helper(login, stacksDir) is not { } lines || DockerReadRules.KeyLine(publicKey, tag!) is not { } readLine
            || DockerReadRules.Sudoers(login, tag) is not { } sudoers)
            return null;
        string folder = ReverseProxyAgentRules.HelperDirectory, temp = $"{folder}/.docker-read-{tag}.new", file = DockerReadRules.SudoersFile(tag!),
            sudoTemp = DockerReadRules.SudoersTemp(tag!);
        var parents = string.Join(' ', Parents(folder));
        List<(string, string)> steps =
        [
            (Messages.DockerScript_CheckRead,
                $"umask 022\ncommand -v docker >/dev/null 2>&1 || exit {NoDockerExit}\ncommand -v sudo >/dev/null 2>&1 && command -v visudo >/dev/null 2>&1 || exit {NoSudoExit}"),
            (F(Messages.DockerScript_Folder, folder),
                $"mkdir -p -- {folder} 2>/dev/null\nfor x in {parents}; do\n" +
                "  [ -d \"$x\" ] && [ ! -L \"$x\" ] && m=$(stat -c '%u %a' -- \"$x\") && [ \"${m%% *}\" = 0 ] && [ $((0${m#* } & 18)) -eq 0 ] ||\n" +
                $"    {{ echo \"$x : {Messages.ProxyAgent_DirectoryUnsafe.Replace("\"", "", StringComparison.Ordinal).Replace("$", "", StringComparison.Ordinal).Replace("`", "", StringComparison.Ordinal)}\" >&2; exit {FolderExit}; }}\ndone"),
            (F(Messages.DockerScript_Helper, product, helper),
                $"umask 022\nrm -f -- {temp}\nprintf '%s\\n' \\\n{string.Join(" \\\n", lines.Select(l => "  " + Quote(l)))} > {temp} &&\n" +
                $"  chmod 0755 -- {temp} &&\n  mv -fT -- {temp} {helper} || {{ rm -f -- {temp}; exit 1; }}"),
        ];
        // Each command sets its umask (the agent may run under 0); read only, install or removal: the account always leaves the docker group.
        List<(string, string)> account = [(F(Messages.DockerScript_Account, login), "umask 022\n" + Account(login))];
        account.Add((F(Messages.DockerScript_LeaveGroup, login),
                $"if id -nG {login} | tr ' ' '\\n' | grep -qx docker; then gpasswd -d {login} docker >/dev/null || exit 1; fi"));
        account.Add((F(Messages.DockerScript_ReadKey, product), $"sudo -H -u {login} sh -c {Quote(KeyScript(publicKey!, tag!, readLine))} || exit 1"));
        account.Add((F(Messages.DockerScript_Sudoers, helper),
            $"umask 0227\nprintf '%s\\n' {Quote(sudoers)} > {sudoTemp} &&\n  visudo -cf {sudoTemp} >/dev/null 2>&1 || {{ rm -f {sudoTemp}; exit {SudoRejectedExit}; }}\n" +
            $"mv -f {sudoTemp} {file}"));
        // Three commands: checks, read script (the longest), then account, key and sudo rule.
        return Number([steps[..2], steps[2..], account]);
    }

    /// <summary>
    ///     Install requested through the agent: the chosen level (a read on a host that writes removes write access), otherwise that of the saved host;
    ///     null without a choice for a host not yet saved. Never "Read and written" by default (MCP, repair).
    /// </summary>
    public static DockerAccessStep? AgentStep(DockerAccessStep? asked, DockerAccessLevel? current) => (asked, current) switch
    {
        (DockerAccessStep.Read, DockerAccessLevel.ReadWrite) => DockerAccessStep.RemoveWrite,
        ({ } step, _) => step,
        (null, DockerAccessLevel.Read) => DockerAccessStep.Read,
        (null, DockerAccessLevel.ReadWrite) => DockerAccessStep.ReadWrite,
        _ => null
    };

    /// <summary>
    ///     Level kept by "Save": lowered or kept as is; never raised without proof (Prove: "Read" kept, then "Read and written"
    ///     only if the write trial passes, proof that the account has the docker group). Without a level: the saved one; new host
    ///     without a level (MCP): proven too. A new host chosen on screen keeps the chosen level (the install shown).
    /// </summary>
    public static (DockerAccessLevel Stored, bool Prove) SavedLevel(DockerAccessLevel? asked, DockerAccessLevel? current) => (asked, current) switch
    {
        (null, null) => (DockerAccessLevel.Read, true),
        ({ } level, null) => (level, false),
        (DockerAccessLevel.ReadWrite, DockerAccessLevel.Read) => (DockerAccessLevel.Read, true),
        ({ } level, _) => (level, false),
        (null, { } kept) => (kept, false)
    };

    /// <summary>One step per phase, "# n. comment" then its lines, numbers carried on from one command to the next: the text run, shown and pasted.</summary>
    private static IReadOnlyList<string> Number(IReadOnlyList<IReadOnlyList<(string Comment, string Body)>> parts)
    {
        var n = 0;
        return parts.Select(steps => string.Join("\n", steps.Select(s => $"# {(++n).ToString(System.Globalization.CultureInfo.InvariantCulture)}. {s.Comment}\n{s.Body.TrimEnd()}"))).ToList();
    }

    /// <summary>The folder and each of its parents, from the root to it.</summary>
    private static IEnumerable<string> Parents(string folder)
    {
        yield return "/";
        var path = "";
        foreach (var part in folder.Split('/', StringSplitOptions.RemoveEmptyEntries))
            yield return path += "/" + part;
    }

    /// <summary>Account created if missing, with its group of the same name, over several lines; otherwise exit <see cref="NoAccountExit" />.</summary>
    private static string Account(string login) =>
        $"id -u {login} >/dev/null 2>&1 || {{\n  getent group {login} >/dev/null 2>&1 || groupadd {login} >/dev/null 2>&1\n" +
        $"  useradd -m -g {login} -s /bin/sh -p '*' {login} >/dev/null 2>&1\n}} || exit {NoAccountExit}";

    /// <summary>
    ///     Stacks folder made if missing, and given to the account if it belongs to root and holds nothing but stacks (never /etc, whatever the
    ///     settings say). Otherwise left as it is: the connection is made, and a stack that cannot be created there says it.
    /// </summary>
    private static string GiveStacks(string login, string dir) =>
        $"d={Quote(dir)}\n[ -e \"$d\" ] || mkdir -p -- \"$d\"\nsudo -u {login} test -w \"$d\" || {{\n  k=\n  for s in \"$d\"/* \"$d\"/.[!.]*; do\n" +
        $"    [ ! -e \"$s\" ] || {string.Join(" || ", DockerOutput.ComposeFileNames.Select(f => $"[ -e \"$s/{f}\" ]"))} || k=1\n  done\n" +
        $"  [ -z \"$k\" ] && [ \"$(stat -L -c %u -- \"$d\")\" = 0 ] && chown {login} \"$d\"\n}}\ntrue";

    /// <summary>
    ///     Key placed by the account itself (never root in its folder): ~/.ssh at 700, authorized_keys at 600, the lines of the current key
    ///     (same body) and those with the instance comment removed, the others kept, then <paramref name="line" /> added.
    /// </summary>
    private static string KeyScript(string publicKey, string tag, string line) =>
        "umask 077; mkdir -p ~/.ssh && chmod 700 ~/.ssh && touch ~/.ssh/authorized_keys && chmod 600 ~/.ssh/authorized_keys && " +
        $"{{ grep -vF -e {DockerReadRules.KeyBody(publicKey)} -e ' {DockerReadRules.InstanceComment(tag)}' ~/.ssh/authorized_keys; printf '%s\\n' {Quote(line)}; }} > ~/.ssh/.authorized_keys.wilco && " +
        "mv -f ~/.ssh/.authorized_keys.wilco ~/.ssh/authorized_keys";

    /// <summary>
    ///     Agent command (<see cref="Command" /> or that of a proxy) shaped for a root shell pasted by hand: an <c>sh -c</c>
    ///     (its <c>exit</c> do not close the administrator's terminal), then "OK" or "KO (code)". Same content as through the agent, nothing
    ///     else; no secret (the public key only).
    /// </summary>
    public static string RootOneShot(string command) => $"sh -c {Quote(command)} && echo OK || echo \"KO ($?)\"";

    /// <summary>The script of <see cref="Command" /> to paste as root, byte for byte (<see cref="ReverseProxyAgentRules.Manual" />); null like it.</summary>
    public static string? ManualCommand(DockerAccessStep step, string? user, string? publicKey, string? tag, string? stacksDir = null) =>
        ReverseProxyAgentRules.Manual(Command(step, user, publicKey, tag, stacksDir));

    private static string Quote(string value) => "'" + value.Replace("'", "'\\''", StringComparison.Ordinal) + "'";

    /// <summary>
    ///     Account created if missing, with its group of the same name (created if missing: useradd refuses an existing group of the same name without -g);
    ///     otherwise exit <paramref name="exit" />. An existing account is not touched.
    /// </summary>
    public static string AccountStep(string login, int exit) =>
        $"id -u {login} >/dev/null 2>&1 || {{ getent group {login} >/dev/null 2>&1 || groupadd {login} >/dev/null 2>&1; " +
        $"useradd -m -g {login} -s /bin/sh -p '*' {login} >/dev/null 2>&1; }} || exit {exit}; ";

    /// <summary>Refusal before any launch, from the guest and the reading of the system by the agent (agent/get-osinfo, read).</summary>
    public static DockerAgentRefusal Before(GuestType type, bool template, bool running, bool agentAnswers, bool windows) =>
        type != GuestType.Qemu || template ? DockerAgentRefusal.NotVm
        : !running ? DockerAgentRefusal.Stopped
        : !agentAnswers ? DockerAgentRefusal.AgentSilent
        : windows ? DockerAgentRefusal.Windows
        : DockerAgentRefusal.None;

    /// <summary>Outcome according to the exit code of the command.</summary>
    public static DockerAgentRefusal After(int? exitCode) => exitCode switch
    {
        0 => DockerAgentRefusal.None,
        NoDockerExit => DockerAgentRefusal.NoDocker,
        NoAccountExit => DockerAgentRefusal.NoAccount,
        NoSudoExit => DockerAgentRefusal.NoSudo,
        FolderExit => DockerAgentRefusal.FolderUnsafe,
        SudoRejectedExit => DockerAgentRefusal.SudoRejected,
        _ => DockerAgentRefusal.Failed
    };

    /// <summary>Readable reason of a refusal; null for <see cref="DockerAgentRefusal.None" />.</summary>
    public static string? Reason(DockerAgentRefusal refusal, string vmName, string user, int? exitCode = null) => refusal switch
    {
        DockerAgentRefusal.None => null,
        DockerAgentRefusal.NotVm => Messages.DockerAgent_NotVm,
        DockerAgentRefusal.Stopped => F(Messages.DockerAgent_Stopped, vmName),
        DockerAgentRefusal.AgentSilent => F(Messages.DockerAgent_AgentSilent, vmName),
        DockerAgentRefusal.Windows => F(Messages.DockerAgent_Windows, vmName),
        DockerAgentRefusal.NoDocker => F(Messages.DockerAgent_NoDocker, vmName),
        DockerAgentRefusal.NoAccount => F(Messages.DockerAgent_NoAccount, vmName, user.Trim()),
        DockerAgentRefusal.NoSudo => F(Messages.DockerAgent_NoSudo, vmName),
        DockerAgentRefusal.FolderUnsafe => F(Messages.DockerAgent_FolderUnsafe, vmName, ReverseProxyAgentRules.HelperDirectory),
        DockerAgentRefusal.SudoRejected => F(Messages.DockerAgent_SudoRejected, vmName, user.Trim()),
        _ => F(Messages.Docker_KeyInstallFailed, vmName, exitCode ?? -1)
    };
}

