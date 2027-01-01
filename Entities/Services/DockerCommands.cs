using System.Globalization;
using Entities.Models;

namespace Entities.Services;

/// <summary>Kind of a Docker command: the demo simulation plays it accordingly, the real SSH runs <see cref="DockerCommand.Script" />.</summary>
public enum DockerVerb
{
    /// <summary>Writing a file on the host (wilco.yaml of Gatus).</summary>
    WriteFile,

    /// <summary>"Try": version of the Docker server.</summary>
    Check,

    /// <summary>Containers, stacks and compose files of the stacks folder.</summary>
    Read,

    Action,

    /// <summary>compose.yaml and .env of a stack.</summary>
    ReadFiles,

    /// <summary>compose.yaml and .env received on standard input, validated by docker compose config then saved.</summary>
    SaveFiles,

    /// <summary>New stack: folder created, compose.yaml and .env received on standard input, validated, then "up -d".</summary>
    CreateStack,

    /// <summary>Stack copied from another host: like <see cref="CreateStack" />, without starting it (images and startup: next steps).</summary>
    CopyStack,

    /// <summary>Journaux en direct (logs -f).</summary>
    Logs,

    /// <summary>Terminal in a container (docker exec -it).</summary>
    Terminal,

    /// <summary>"Check for updates": local digests and image registry digests, nothing is pulled or restarted.</summary>
    CheckUpdates,

    /// <summary>Disk space: <c>docker system df</c>, read only.</summary>
    DiskUsage,

    /// <summary>"Clean up": untagged images and build cache deleted, never the volumes.</summary>
    Prune,

    /// <summary>Images in use by a stack, noted before "Update", read only.</summary>
    Snapshot,

    /// <summary>"Roll back to the previous version": previous images pinned by a temporary override, services restarted.</summary>
    Revert,

    /// <summary>"Check rights" of a host: account, docker group, plugins, stacks folder; read only.</summary>
    Rights,

    /// <summary>End of what a closed terminal left in its container.</summary>
    EndTerminal
}

/// <summary>
///     Command run on a Docker host: its kind and what it targets (for the demo simulation and the log), and the shell script
///     (sh) sent over SSH. <see cref="ReadOnly" />: the request sent instead of the script to a read-only host (the read
///     script checks it, <see cref="DockerReadRules" />); null: a write action, refused in read only.
/// </summary>
public sealed record DockerCommand(DockerVerb Verb, string Script, DockerTargetKind? Kind = null, string? Name = null, DockerAction? Action = null,
    string? Directory = null, string? Service = null, bool Stats = true, string? ReadOnly = null)
{
    /// <summary>Changes the host or opens a shell on it: never sent before a person compared the fingerprint of the host. An unlisted kind counts as a change.</summary>
    public bool Modifies => Verb is not (DockerVerb.Check or DockerVerb.Read or DockerVerb.ReadFiles or DockerVerb.Logs or DockerVerb.CheckUpdates or DockerVerb.DiskUsage
        or DockerVerb.Snapshot or DockerVerb.Rights);
}

/// <summary>
///     Docker commands sent over SSH to the account of the docker group, like Dockge: each value coming from outside is validated first
///     (<see cref="Validation.DockerValidator" />) then quoted (<see cref="Quote" />). Pure core, tested.
/// </summary>
public static class DockerCommands
{
    /// <summary>Compose output without colors or bars (readable in the output of a job).</summary>
    public const string Compose = "docker compose --ansi never";

    /// <summary>Exit code of <see cref="CreateStack" />: the account may not write in the stacks folder.</summary>
    public const int NoFolderExit = 69;

    /// <summary>Exit code of <see cref="SaveFiles" /> and <see cref="WriteFile" />: the file in place cannot keep its permissions and owner; nothing is written.</summary>
    public const int OwnerExit = 64;

    /// <summary>
    ///     <c>may old new</c>: whether the old file can be replaced; <c>put new old</c> replaces it, permissions and owner kept: renamed, or, when the
    ///     account may not give a file away, written into the old one (put back if it fails). <c>stat</c>: BusyBox has no <c>--reference</c>.
    /// </summary>
    private const string Put =
        "keep() { o=$(stat -L -c %u:%g \"$1\") && m=$(stat -L -c %a \"$1\") && chown \"$o\" \"$2\" && chmod \"$m\" \"$2\"; } 2>/dev/null; " +
        "may() { keep \"$1\" \"$2\" || [ -w \"$1\" ]; }; " +
        "put() { if keep \"$2\" \"$1\"; then mv -f \"$1\" \"$2\"; return; fi; b=$(mktemp \"$1.XXXXXX\") && cat \"$2\" > \"$b\" || { rm -f \"$b\"; return 1; }; " +
        "cat \"$1\" > \"$2\" || { cat \"$b\" > \"$2\"; rm -f \"$b\"; return 1; }; rm -f \"$b\" \"$1\"; }; ";

    /// <summary>Text in single quotes for sh: "l'app" becomes 'l'\''app'.</summary>
    public static string Quote(string value) => "'" + value.Replace("'", "'\\''", StringComparison.Ordinal) + "'";

    /// <summary>Disk space: one "Type|Size|Reclaimable" line per family (<see cref="DockerOutput.Disk" />). Read only.</summary>
    public static DockerCommand DiskUsage() =>
        new(DockerVerb.DiskUsage, "docker system df --format '{{.Type}}|{{.Size}}|{{.Reclaimable}}'", ReadOnly: DockerReadRules.DiskUsage);

    /// <summary>"Clean up": <c>image prune</c> (without <c>-a</c>: only untagged images) then <c>builder prune</c>. Never <c>volume prune</c>.</summary>
    public static DockerCommand Prune() =>
        new(DockerVerb.Prune, "docker image prune -f && docker builder prune -f");

    /// <summary>
    ///     "Check for updates": for each image, one line "image TAB local digests TAB registry digest"
    ///     (<see cref="DockerUpdateRules.Parse" />). Read only: <c>docker buildx imagetools inspect</c> queries the registry without pulling anything.
    ///     Names are validated (<see cref="DockerUpdateRules.IsCheckable" />) then quoted.
    /// </summary>
    public static DockerCommand CheckUpdates(IEnumerable<string> images, int timeoutSeconds)
    {
        var refs = images.Where(DockerUpdateRules.IsCheckable).ToList();
        var seconds = Math.Max(1, timeoutSeconds).ToString(CultureInfo.InvariantCulture);
        var script = refs.Count == 0 ? "true"
            : $"for r in {string.Join(' ', refs.Select(Quote))}; do " +
              "l=$(docker image inspect --format '{{join .RepoDigests \" \"}}' \"$r\" 2>/dev/null); " +
              $"m=$(timeout {seconds} docker buildx imagetools inspect \"$r\" --format '{{{{.Manifest.Digest}}}}' 2>/dev/null); " +
              "printf '%s\\t%s\\t%s\\n' \"$r\" \"$l\" \"$m\"; done; true";
        return new DockerCommand(DockerVerb.CheckUpdates, script, Name: string.Join(' ', refs), ReadOnly: DockerReadRules.Updates(refs, Math.Max(1, timeoutSeconds)));
    }

    /// <summary>"Try": version of the Docker server, then the number of Compose stacks ("piles=2", <see cref="DockerOutput.Check" />).</summary>
    /// <summary>
    ///     Images in use by a stack, before "Update": one "service|image|ID|digest" line per container
    ///     (<see cref="DockerRevertRules.Parse" />), all of them or a failure (code 61): "Update" then does not start. Read only.
    /// </summary>
    public static DockerCommand Snapshot(DockerStackDto stack)
    {
        ArgumentNullException.ThrowIfNull(stack);
        const string loop = "l=$(docker ps -aq --filter \"label=com.docker.compose.project=$p\") || exit 61; for c in $l; do " +
                            "r=$(docker inspect -f '{{index .Config.Labels \"com.docker.compose.service\"}}|{{.Config.Image}}|{{.Image}}' \"$c\") || exit 61; " +
                            "id=${r##*|}; d=$(docker image inspect -f '{{if .RepoDigests}}{{index .RepoDigests 0}}{{end}}' \"$id\" 2>/dev/null); echo \"$r|$d\"; done";
        return new DockerCommand(DockerVerb.Snapshot, $"p={Quote(stack.Name)}; {loop}; true", DockerTargetKind.Stack, stack.Name, Directory: stack.Directory);
    }

    /// <summary>
    ///     "Roll back to the previous version": a temporary compose override pins the previous image of each service still present
    ///     in the compose (<c>config --services</c>), then "up -d" restarts what changes; the override is deleted, compose.yaml is not touched.
    ///     References are validated (<see cref="DockerRevertRules" />) then quoted.
    /// </summary>
    public static DockerCommand Revert(DockerStackDto stack, IReadOnlyList<DockerPreviousImage> previous)
    {
        ArgumentNullException.ThrowIfNull(stack);
        ArgumentNullException.ThrowIfNull(previous);
        var compose = ComposeFor(stack) + (stack.ConfigFiles.Count == 0 && stack.ComposeFile.Length > 0 ? $" -f {Quote(stack.ComposeFile)}" : "");
        List<string> script = [$"{Cd(stack)}sv=$({compose} config --services) || exit $?; o=$(mktemp /tmp/wilco-revert.XXXXXX) || exit 1; echo 'services:' > \"$o\"; "];
        foreach (var item in previous)
        {
            var block = DockerRevertRules.Override([item]);
            if (block.Length <= "services:\n".Length)
                continue;
            script.Add($"if printf '%s\\n' \"$sv\" | grep -qxF -- {Quote(item.Service)}; then printf '%s\\n' {string.Join(' ', block.Split('\n', StringSplitOptions.RemoveEmptyEntries).Skip(1).Select(Quote))} >> \"$o\"; fi; ");
        }

        script.Add($"if [ \"$(wc -l < \"$o\")\" -lt 3 ]; then rm -f \"$o\"; echo 'No service of the previous version is still in the compose file' >&2; exit 1; fi; ");
        script.Add($"{compose} -f \"$o\" up -d; r=$?; rm -f \"$o\"; exit $r");
        return new DockerCommand(DockerVerb.Revert, string.Concat(script), DockerTargetKind.Stack, stack.Name, DockerAction.Update, stack.Directory);
    }

    public static DockerCommand Check() =>
        new(DockerVerb.Check, $"docker version --format '{{{{.Server.Version}}}}' || exit $?; echo \"{DockerOutput.StacksPrefix}$({Compose} ls -aq 2>/dev/null | wc -l)\"", ReadOnly: DockerReadRules.Check);

    /// <summary>
    ///     Reading of a host: docker ps -a, docker compose ls -a, compose files of the subfolders of the stacks folder and their SHA-256
    ///     ("compose changed"), and, for the page,
    ///     CPU and RAM of the running containers (docker stats, one measurement, about 2 s: <paramref name="stats" /> false before an action).
    /// </summary>
    public static DockerCommand Read(string stacksDir, bool stats = true)
    {
        var dir = Quote(stacksDir.TrimEnd('/'));
        var globs = string.Join(' ', DockerOutput.ComposeFileNames.Select(f => $"{dir}/*/{f}"));
        return new DockerCommand(DockerVerb.Read,
            $"echo '{DockerOutput.PsMarker}'; docker ps -a --no-trunc --format '{{{{json .}}}}' || exit 3; " +
            $"echo '{DockerOutput.LsMarker}'; {Compose} ls -a --format json 2>/dev/null; " +
            $"echo '{DockerOutput.DirsMarker}'; for f in {globs}; do [ -f \"$f\" ] && echo \"$f\"; done; " +
            $"echo '{DockerOutput.SumsMarker}'; for f in {globs}; do [ -f \"$f\" ] && sha256sum \"$f\"; done; " +
            $"echo '{DockerOutput.ImagesMarker}'; docker images --no-trunc --digests --format '{{{{json .}}}}' 2>/dev/null; " +
            $"echo '{DockerOutput.StatsMarker}'; " + (stats ? "docker stats --no-stream --format '{{json .}}' 2>/dev/null; true" : "true"),
            Directory: stacksDir, Stats: stats, ReadOnly: DockerReadRules.Read(stats));
    }

    /// <summary>
    ///     Docker Compose targeting the stack project, whatever the folder: "-p stack" and each of its compose files with "-f"
    ///     (those of docker compose ls, validated by <see cref="DockerOutput.ConfigPaths" />), quoted. Without a known file: the name alone.
    /// </summary>
    public static string ComposeFor(DockerStackDto stack)
    {
        ArgumentNullException.ThrowIfNull(stack);
        return $"{Compose} -p {Quote(stack.Name)}" + string.Concat(stack.ConfigFiles.Select(f => $" -f {Quote(f)}"));
    }

    /// <summary>"cd 'folder' &amp;&amp;" when the stack folder is known (relative paths of the compose file, .env).</summary>
    private static string Cd(DockerStackDto stack) => stack.Directory.Length > 0 ? $"cd {Quote(stack.Directory)} && " : "";

    /// <summary>
    ///     Action on a stack, always by its project (<see cref="ComposeFor" />): start (up -d), stop (stop), restart
    ///     (restart), update (pull then up -d), delete (down: containers and networks, files kept).
    /// </summary>
    public static DockerCommand StackAction(DockerStackDto stack, DockerAction action)
    {
        ArgumentNullException.ThrowIfNull(stack);
        var compose = ComposeFor(stack);
        var script = Cd(stack) + action switch
        {
            DockerAction.Start => $"{compose} up -d",
            DockerAction.Stop => $"{compose} stop",
            DockerAction.Restart => $"{compose} restart",
            DockerAction.Update => $"{compose} pull && {compose} up -d",
            DockerAction.Kill => $"{compose} kill",
            DockerAction.ForceRestart => $"{compose} restart -t 0",
            DockerAction.Remove => $"{compose} down",
            _ => throw new ArgumentOutOfRangeException(nameof(action))
        };
        return new DockerCommand(DockerVerb.Action, script, DockerTargetKind.Stack, stack.Name, action, stack.Directory);
    }

    /// <summary>
    ///     Delete a stack without container: removes its "stacks folder/name" folder (compose.yaml and .env). The name is that of a valid
    ///     stack (<see cref="Validation.DockerValidator.Stack" />, neither "." nor ".." nor "/"), the path quoted and always under the stacks
    ///     root; refused if Docker still keeps a container of the project, even stopped (code 4), or does not answer (code 5). Same action as "Delete" (<see cref="DockerAction.Remove" />).
    /// </summary>
    public static DockerCommand RemoveEmptyStack(string stacksDir, string name)
    {
        if (Validation.DockerValidator.Stack(name) is not null || Validation.DockerValidator.Directory(stacksDir) is not null
            || stacksDir.Trim().TrimEnd('/').Length == 0)
            throw new ArgumentException("Nom de pile ou dossier des piles invalide.", nameof(name));
        var path = $"{stacksDir.Trim().TrimEnd('/')}/{name}";
        var dir = Quote(path);
        return new DockerCommand(DockerVerb.Action,
            $"[ -d {dir} ] || exit 3; left=$(docker ps -a -q --filter {Quote("label=com.docker.compose.project=" + name)}) || {{ echo 'docker does not answer'; exit 5; }}; "
            + $"[ -z \"$left\" ] || {{ echo 'containers remain'; exit 4; }}; rm -rf -- {dir}",
            DockerTargetKind.Stack, name, DockerAction.Remove, path);
    }

    /// <summary>"Save and apply", in two tracked steps: pull the images of the stack (pull), then restart the changed services (up -d).</summary>
    public static (DockerCommand Pull, DockerCommand Up) Apply(DockerStackDto stack)
    {
        ArgumentNullException.ThrowIfNull(stack);
        var compose = ComposeFor(stack);
        return (new DockerCommand(DockerVerb.Action, $"{Cd(stack)}{compose} pull", DockerTargetKind.Stack, stack.Name, DockerAction.Update, stack.Directory),
            new DockerCommand(DockerVerb.Action, $"{Cd(stack)}{compose} up -d", DockerTargetKind.Stack, stack.Name, DockerAction.Start, stack.Directory));
    }

    /// <summary>
    ///     Action on a container: docker start, stop, restart, rm -f; update: pull then up -d of its service, by the project of its
    ///     stack (<see cref="ComposeFor" />).
    /// </summary>
    public static DockerCommand ContainerAction(string container, DockerAction action, DockerStackDto? stack = null, string? service = null)
    {
        var script = action switch
        {
            DockerAction.Start => $"docker start {Quote(container)}",
            DockerAction.Stop => $"docker stop {Quote(container)}",
            DockerAction.Restart => $"docker restart {Quote(container)}",
            DockerAction.Update when stack is not null =>
                $"{Cd(stack)}{ComposeFor(stack)} pull {Quote(service ?? "")} && {ComposeFor(stack)} up -d {Quote(service ?? "")}",
            DockerAction.Kill => $"docker kill {Quote(container)}",
            DockerAction.ForceRestart => $"docker restart -t 0 {Quote(container)}",
            DockerAction.Remove => $"docker rm -f {Quote(container)}",
            _ => throw new ArgumentOutOfRangeException(nameof(action))
        };
        return new DockerCommand(DockerVerb.Action, script, DockerTargetKind.Container, container, action, stack?.Directory, service);
    }

    /// <summary>The compose file of the stack, the one that will be written ("file=name base64"), and .env if it exists ("env=base64").</summary>
    public static DockerCommand ReadFiles(DockerStackDto stack)
    {
        ArgumentNullException.ThrowIfNull(stack);
        var file = Quote(stack.ComposeFile);
        return new DockerCommand(DockerVerb.ReadFiles,
            $"cd {Quote(stack.Directory)} || exit 3; if [ -f {file} ]; then echo \"file={stack.ComposeFile} $(base64 -w0 {file})\"; fi; " +
            "if [ -f .env ]; then echo \"env=$(base64 -w0 .env)\"; fi",
            DockerTargetKind.Stack, stack.Name, Directory: stack.Directory, ReadOnly: DockerReadRules.Files(stack.Name, stack.ComposeFile));
    }

    /// <summary>
    ///     Saves the compose file of the stack and .env received on standard input (two base64 lines, <see cref="DockerOutput.FilesInput" />):
    ///     written to unique temporary files of the folder (mktemp, umask 077), validated by <c>docker compose config -q</c> for this
    ///     project, then put in place with the permissions and owner of the old file (impossible: <see cref="OwnerExit" />); if refused, nothing
    ///     changes (code 4, the Compose error as output). An empty .env is only created if it existed; a new .env stays 0600.
    /// </summary>
    /// <summary>
    ///     New stack: "stacks folder/name" folder created (existing: code 5; not allowed: <see cref="NoFolderExit" />), compose.yaml and .env (base64, one line each,
    ///     on standard input) written with 600, validated by "docker compose config" (refusal: folder removed, code 4), then started
    ///     ("up -d", images pulled: the output is followed).
    /// </summary>
    public static DockerCommand CreateStack(string stacksDir, string name)
    {
        var parent = Quote(stacksDir.TrimEnd('/') + "/");
        var dir = Quote($"{stacksDir.TrimEnd('/')}/{name}");
        // The last level without "-p": of two creations at the same moment, only one makes the folder, the other one does not touch it.
        return new DockerCommand(DockerVerb.CreateStack,
            $"[ -e {dir} ] && exit 5; umask 077; read -r c && read -r e || exit 3; mkdir -p {parent} || exit {NoFolderExit}; " +
            $"mkdir {dir} 2>/dev/null || {{ [ -e {dir} ] && exit 5; exit {NoFolderExit}; }}; cd {dir} || exit 3; " +
            "printf '%s' \"$c\" | base64 -d > compose.yaml && printf '%s' \"$e\" | base64 -d > .env || exit 3; [ -s .env ] || rm -f .env; " +
            $"{Compose} -p {Quote(name)} config -q || {{ cd / && rm -rf {dir}; exit 4; }}; " +
            $"{Compose} -p {Quote(name)} up -d 2>&1",
            DockerTargetKind.Stack, name, Directory: $"{stacksDir.TrimEnd('/')}/{name}");
    }

    /// <summary>
    ///     Stack copied from another host: like <see cref="CreateStack" /> (existing folder: code 5; Compose refusal: folder
    ///     removed, code 4), without "up -d": pulling images and starting are the next steps of the job.
    /// </summary>
    public static DockerCommand CopyStack(string stacksDir, string name)
    {
        var create = CreateStack(stacksDir, name);
        var script = create.Script[..create.Script.LastIndexOf($"{Compose} -p {Quote(name)} up -d", StringComparison.Ordinal)].TrimEnd();
        return create with { Verb = DockerVerb.CopyStack, Script = script };
    }

    /// <summary>
    ///     Writes a file (content in base64 on the first line of the input) next to its destination then renames it; permissions and
    ///     owner of the file in place kept (impossible: <see cref="OwnerExit" />, nothing is written), 644 for a new one. The folder must exist.
    /// </summary>
    public static DockerCommand WriteFile(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        var file = Quote(path);
        return new DockerCommand(DockerVerb.WriteFile,
            $"{Put}read -r c || exit 3; d=$(dirname {file}); [ -d \"$d\" ] || exit 3; t=$(mktemp \"$d/.wilco-write.XXXXXX\") || exit 3; trap 'rm -f \"$t\"' EXIT; " +
            "printf '%s' \"$c\" | base64 -d > \"$t\" || exit 3; " +
            $"if [ -f {file} ]; then may {file} \"$t\" || exit {OwnerExit}; put \"$t\" {file}; else chmod 644 \"$t\" && mv -f \"$t\" {file}; fi || exit 3");
    }

    public static DockerCommand SaveFiles(DockerStackDto stack)
    {
        ArgumentNullException.ThrowIfNull(stack);
        var file = Quote(stack.ComposeFile);
        return new DockerCommand(DockerVerb.SaveFiles,
            $"{Put}cd {Quote(stack.Directory)} || exit 3; umask 077; read -r c && read -r e || exit 3; " +
            "t=$(mktemp ./.wilco-compose.XXXXXX) || exit 3; u=$(mktemp ./.wilco-env.XXXXXX) || { rm -f \"$t\"; exit 3; }; " +
            "trap 'rm -f \"$t\" \"$u\"' EXIT; " +
            "printf '%s' \"$c\" | base64 -d > \"$t\" && printf '%s' \"$e\" | base64 -d > \"$u\" || exit 3; " +
            $"{Compose} -p {Quote(stack.Name)} -f \"$t\" --env-file \"$u\" config -q || exit 4; " +
            $"{{ [ ! -f {file} ] || may {file} \"$t\"; }} && {{ [ ! -f .env ] || may .env \"$u\"; }} || exit {OwnerExit}; " +
            $"if [ -f {file} ]; then put \"$t\" {file}; else mv -f \"$t\" {file}; fi || exit 3; " +
            "if [ -f .env ]; then put \"$u\" .env || exit 3; " +
            "elif [ -s \"$u\" ]; then mv -f \"$u\" .env || exit 3; fi",
            DockerTargetKind.Stack, stack.Name, Directory: stack.Directory);
    }

    /// <summary>
    ///     Live logs: of a stack (compose logs -f, by its project, <see cref="ComposeFor" />) or of a container (docker logs -f), the
    ///     last <paramref name="tail" /> lines first.
    /// </summary>
    public static DockerCommand Logs(DockerTargetKind kind, string name, int tail, DockerStackDto? stack = null)
    {
        var lines = Math.Max(1, tail).ToString(CultureInfo.InvariantCulture);
        var script = kind == DockerTargetKind.Stack
            ? stack is not null ? $"{Cd(stack)}{ComposeFor(stack)} logs -f --tail {lines}" : $"{Compose} -p {Quote(name)} logs -f --tail {lines}"
            : $"docker logs -f --tail {lines} {Quote(name)}";
        return new DockerCommand(DockerVerb.Logs, script, kind, name, Directory: stack?.Directory, ReadOnly: DockerReadRules.Logs(kind, name, Math.Max(1, tail)));
    }

    /// <summary>
    ///     Single command in a running container (MCP run_docker_command): docker exec without terminal, sh -c, errors joined to the output.
    ///     Bounded inside the container by timeout -k 5 (closing the docker exec client does not kill the launched process), like the guest-run script;
    ///     without timeout in the image, the command goes alone.
    /// </summary>
    public static DockerCommand Exec(string container, string command, long seconds)
    {
        var limit = Math.Max(1, seconds).ToString(CultureInfo.InvariantCulture);
        var runner = $"if command -v timeout >/dev/null 2>&1; then exec timeout -k 5 {limit} sh -c \"$1\"; fi; exec sh -c \"$1\"";
        return new DockerCommand(DockerVerb.Terminal, $"docker exec {Quote(container)} sh -c {Quote(runner)} sh {Quote(command)} 2>&1", DockerTargetKind.Container, container);
    }

    /// <summary>Lines of a container with their time, since N seconds, without following (Logs page): errors joined to the output.</summary>
    public static DockerCommand LogsSince(string container, int tail, long sinceSeconds) =>
        new(DockerVerb.Logs, $"docker logs --timestamps --since {Math.Max(1, sinceSeconds).ToString(CultureInfo.InvariantCulture)}s --tail {Math.Max(1, tail).ToString(CultureInfo.InvariantCulture)} {Quote(container)} 2>&1",
            DockerTargetKind.Container, container, ReadOnly: DockerReadRules.Since(container, Math.Max(1, tail), Math.Max(1, sinceSeconds)));

    /// <summary>Last lines of a container, without following (MCP docker_logs): errors joined to the output.</summary>
    public static DockerCommand LogsOnce(string container, int tail) =>
        new(DockerVerb.Logs, $"docker logs --tail {Math.Max(1, tail).ToString(CultureInfo.InvariantCulture)} {Quote(container)} 2>&1", DockerTargetKind.Container, container,
            ReadOnly: DockerReadRules.Tail(container, Math.Max(1, tail)));

    /// <summary>
    ///     Terminal in a container: launched directly by the SSH channel in command mode with a pseudo-terminal (never typed into an interactive
    ///     shell of the host, which a Ctrl+C would leave open), a single command replaced by docker exec; bash if it exists, otherwise sh.
    ///     The channel closes with it. <paramref name="mark" />: to find its shell again (<see cref="EndTerminal" />).
    /// </summary>
    public static DockerCommand Terminal(string container, string mark) =>
        new(DockerVerb.Terminal,
            $"exec docker exec -it -e TERM=xterm-256color -e WILCO_TERMINAL={mark} {Quote(container)} sh -c 'if command -v bash >/dev/null 2>&1; then exec bash; else exec sh; fi'",
            DockerTargetKind.Container, container);

    /// <summary>
    ///     Run in the container, with the mark of a terminal: the end of <c>docker exec</c> does not end what it started. Its shell, head of a
    ///     session with a terminal, is told that the terminal hung up, then killed; the system hangs up on the rest, and what <c>nohup</c> started
    ///     goes on. The marks are read without any program, which the image may not have.
    /// </summary>
    private const string HangUp =
        """
        a=$1 t=; for p in /proc/[0-9]*; do m= s=
        { while IFS= read -r l || [ -n "$l" ]; do case $l in *"WILCO_TERMINAL=$a"*) m=1;; esac; done < $p/environ; read -r s < $p/stat; } 2>/dev/null
        set -- ${s##*) }; [ -n "$m" ] && [ "/proc/$4" = $p ] && [ "$5" != 0 ] && t="$t $4"; done
        [ -z "$t" ] || { kill -HUP $t; sleep 1; kill -KILL $t; } 2>/dev/null; true
        """;

    /// <summary>Ends the shell of a closed terminal (<see cref="Terminal" />) and what runs in it.</summary>
    public static DockerCommand EndTerminal(string container, string mark) =>
        new(DockerVerb.EndTerminal, $"docker exec {Quote(container)} sh -c {Quote(HangUp.ReplaceLineEndings("\n"))} sh {mark}", DockerTargetKind.Container, container);

    /// <summary>
    ///     Command to paste on the server, as root: wilco's public key placed in authorized_keys of the account (created
    ///     if needed, without duplicate), then the account added to the docker group. The account is validated first (<see cref="Validation.DockerValidator.User" />).
    /// </summary>
    public static string KeyCommand(string user, string publicKey)
    {
        var login = user.Trim();
        return $"sudo -H -u {login} sh -c {Quote("umask 077; " + AppendKey(publicKey))} && usermod -aG docker {login}";
    }

    /// <summary>Adding the key to ~/.ssh/authorized_keys without duplicate (the base64 body of the key searched as is), permissions reset to 700 and 600.</summary>
    private static string AppendKey(string publicKey)
    {
        var line = publicKey.Trim();
        var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var body = parts.Length > 1 ? parts[1] : line;
        return "mkdir -p ~/.ssh && chmod 700 ~/.ssh && touch ~/.ssh/authorized_keys && chmod 600 ~/.ssh/authorized_keys && " +
               $"{{ grep -qF {Plain(body)} ~/.ssh/authorized_keys || echo {Plain(line)} >> ~/.ssh/authorized_keys; }}";
    }

    /// <summary>
    ///     In double quotes when the text only has characters with no effect for sh (an OpenSSH key: base64, spaces, comment):
    ///     the command to copy stays readable; otherwise in single quotes (<see cref="Quote" />).
    /// </summary>
    private static string Plain(string value) =>
        value.All(c => char.IsAsciiLetterOrDigit(c) || c is '+' or '/' or '=' or ' ' or '.' or '_' or '-' or '@' or ':') ? $"\"{value}\"" : Quote(value);
}
