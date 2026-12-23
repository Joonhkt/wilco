using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Entities.Models;
using Entities.Validation;

namespace Entities.Services;

/// <summary>
///     "Read-only" for a Docker host: the account is not in the docker group (as good as root); its key only opens
///     <c>sudo -n</c> of a fixed root script of this instance (<see cref="HelperPath" />, key line <see cref="KeyLine" />), which receives the
///     wilco request (<c>$SSH_ORIGINAL_COMMAND</c>, a single argument), splits it into words (without wildcards), checks the verb and each
///     argument, then runs the only Docker reading of that verb; everything else exits with <see cref="RefusedExit" />. The stack files are
///     read by the account itself (<c>su</c>), never by root. The request of a command (<see cref="DockerCommand.ReadOnly" />) is built here,
///     next to the script that reads it. Pure core, tested with the real script.
/// </summary>
public static class DockerReadRules
{
    /// <summary>Script exit code: request refused (unknown verb, wrong argument, too many or not enough arguments).</summary>
    public const int RefusedExit = 2;

    /// <summary>Cap on the requested log lines (like the log settings).</summary>
    private const int MaxNumberDigits = 9;

    /// <summary>Root read script of this instance: the only command of its sudo rule and of the wilco key.</summary>
    public static string HelperPath(string tag) => $"{ReverseProxyAgentRules.HelperDirectory}/docker-read-{tag}";

    /// <summary>/etc/sudoers.d file of this instance ("docker" role).</summary>
    public static string SudoersFile(string tag) => $"/etc/sudoers.d/{Constants.Product.Id}-docker-{tag}";

    /// <summary>Temporary file checked by visudo; "." in the name: sudo never reads it.</summary>
    public static string SudoersTemp(string tag) => $"/etc/sudoers.d/.{Constants.Product.Id}-docker-{tag}.new";

    /// <summary>sudo rule of read only: only the read script, without a fixed argument (it checks its own); null if the account is not safe.</summary>
    public static string? Sudoers(string? user, string? tag) =>
        DockerValidator.User(user) is null && ReverseProxyAgentRules.IsTag(tag) ? $"{user!.Trim()} ALL=(root) NOPASSWD: {HelperPath(tag!)}" : null;

    /// <summary>
    ///     Label of this instance on a Docker host: 12 hexadecimal digits of the SHA-256 of the datacenter and VMID of the host in its
    ///     database. It names the placed key (<see cref="InstanceComment" />), the sudo file and the read script.
    /// </summary>
    public static string InstanceTag(string datacenterId, int vmId) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"docker:{datacenterId.Trim()}/{vmId.ToString(CultureInfo.InvariantCulture)}")))[..12];

    /// <summary>Comment of the wilco key on a Docker host, specific to the instance.</summary>
    public static string InstanceComment(string tag) => $"{Constants.Product.Id}-docker-{tag}";

    /// <summary>base64 body of an OpenSSH public key safe for sh (type, body, comment without special character); null otherwise.</summary>
    public static string? KeyBody(string? publicKey)
    {
        var line = (publicKey ?? "").Trim();
        var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2 || !parts[0].All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '.' or '@')
            || !parts[1].All(c => char.IsAsciiLetterOrDigit(c) || c is '+' or '/' or '='))
            return null;
        return parts[1];
    }

    /// <summary>Line of the wilco key in read and write: type, body, instance comment; null without a readable key.</summary>
    public static string? WriteKeyLine(string? publicKey, string tag) =>
        KeyBody(publicKey) is { } body ? $"{publicKey!.Trim().Split(' ')[0]} {body} {InstanceComment(tag)}" : null;

    /// <summary>
    ///     Line of the wilco key in read only: forced command <c>sudo -n</c> of the read script with the request as a single argument,
    ///     <c>restrict</c> (no terminal, no forwarding, no agent); null without a readable key.
    /// </summary>
    public static string? KeyLine(string? publicKey, string tag) =>
        WriteKeyLine(publicKey, tag) is { } line ? $"command=\"sudo -n {HelperPath(tag)} \\\"$SSH_ORIGINAL_COMMAND\\\"\",restrict {line}" : null;

    /// <summary>
    ///     Text of the read script (one line per element), account and stacks folder fixed inside: a request (one argument), split
    ///     into words without wildcards; verbs <c>check</c>, <c>read 0|1</c>, <c>df</c>, <c>files stack file</c>, <c>logs c|s lines name</c>,
    ///     <c>since lines seconds name</c>, <c>tail lines name</c>, <c>rights</c>, <c>updates seconds image…</c>; names
    ///     <c>[A-Za-z0-9][A-Za-z0-9_.-]</c>, numbers of 1 to 9 digits, compose files from the list; otherwise exit <see cref="RefusedExit" />.
    ///     Null if the account or the folder is not safe.
    /// </summary>
    public static IReadOnlyList<string>? Helper(string? user, string? stacksDir)
    {
        if (DockerValidator.User(user) is not null || DockerValidator.Directory(stacksDir) is not null)
            return null;
        var dir = stacksDir!.Trim().TrimEnd('/');
        var files = string.Join('|', DockerOutput.ComposeFileNames);
        // The folder once in the script (d=…): the root shell puts it in the loop run by the account, in single quotes (safe alphabet).
        var globs = string.Join(' ', DockerOutput.ComposeFileNames.Select(f => $"'$d'/*/{f}"));
        var x = RefusedExit.ToString(CultureInfo.InvariantCulture);
        return
        [
            "#!/bin/sh",
            $"# {Constants.Product.Id} : lecture Docker seule (Connecter)",
            // Leave the caller's folder (kept by sudo) first: Compose, as root, would read .env there by following links.
            $"set -euf; cd / || exit {x}; IFS=' '; umask 077",
            "PATH=/usr/sbin:/usr/bin:/sbin:/bin; LC_ALL=C; export PATH LC_ALL",
            // Docker and Compose without the received environment (DOCKER_*, COMPOSE_*); Compose: project "/", no .env read.
            "E='env -i PATH=/usr/sbin:/usr/bin:/sbin:/bin LC_ALL=C HOME=/root'; D=\"$E docker\"; C=\"$D compose --ansi never --project-directory / --env-file /dev/null\"",
            $"d={DockerCommands.Quote(dir)}; u={user!.Trim()}",
            $"[ $# -eq 1 ] || exit {x}; set -- $1; [ $# -ge 1 ] || exit {x}",
            $"n() {{ case $1 in ''|[!A-Za-z0-9]*|*[!A-Za-z0-9_.-]*) exit {x};; esac; [ ${{#1}} -le 128 ] || exit {x}; }}",
            $"k() {{ case $1 in ''|*[!0-9]*) exit {x};; esac; [ ${{#1}} -le {MaxNumberDigits} ] || exit {x}; }}",
            "s() { su -s /bin/sh -c \"$1\" \"$u\"; }",
            "case \"$#:$1\" in",
            $"1:check) $D version --format '{{{{.Server.Version}}}}' || exit $?; echo \"{DockerOutput.StacksPrefix}$($C ls -aq 2>/dev/null | wc -l)\"; echo \"{DockerOutput.DirPrefix}$d\" ;;",
            $"2:read) case $2 in 0|1) ;; *) exit {x};; esac",
            $"  echo '{DockerOutput.PsMarker}'; $D ps -a --no-trunc --format '{{{{json .}}}}' || exit 3",
            $"  echo '{DockerOutput.LsMarker}'; $C ls -a --format json 2>/dev/null || true",
            $"  echo '{DockerOutput.DirsMarker}'; s \"for f in {globs}; do [ -f \\\"\\$f\\\" ] && echo \\\"\\$f\\\"; done; true\"",
            $"  echo '{DockerOutput.SumsMarker}'; s \"for f in {globs}; do [ -f \\\"\\$f\\\" ] && sha256sum \\\"\\$f\\\"; done; true\"",
            $"  echo '{DockerOutput.ImagesMarker}'; $D images --no-trunc --digests --format '{{{{json .}}}}' 2>/dev/null || true",
            $"  echo '{DockerOutput.StatsMarker}'; [ $2 = 0 ] || $D stats --no-stream --format '{{{{json .}}}}' 2>/dev/null || true ;;",
            "1:df) exec $D system df --format '{{.Type}}|{{.Size}}|{{.Reclaimable}}' ;;",
            $"3:files) n \"$2\"; case $3 in {files}) ;; *) exit {x};; esac",
            "  s \"cd -- '$d/$2' 2>/dev/null && [ ! -L '$d/$2' ] || exit 3; if [ -f $3 ] && [ ! -L $3 ]; then echo \\\"file=$3 \\$(base64 -w0 $3)\\\"; fi; " +
            "if [ -f .env ] && [ ! -L .env ]; then echo \\\"env=\\$(base64 -w0 .env)\\\"; fi\" ;;",
            $"4:logs) k \"$3\"; n \"$4\"; case $2 in c) exec $D logs -f --tail \"$3\" \"$4\" ;; s) exec $C -p \"$4\" logs -f --tail \"$3\" ;; esac; exit {x} ;;",
            "4:since) k \"$2\"; k \"$3\"; n \"$4\"; exec $D logs --timestamps --since \"$3\"s --tail \"$2\" \"$4\" 2>&1 ;;",
            "3:tail) k \"$2\"; n \"$3\"; exec $D logs --tail \"$2\" \"$3\" 2>&1 ;;",
            "1:rights) echo \"user=$u\"; echo \"groups=$(id -nG \"$u\")\"; $D info >/dev/null 2>&1 && echo socket=ok || echo socket=no; " +
            "$D compose version >/dev/null 2>&1 && echo compose=ok || echo compose=no; $D buildx version >/dev/null 2>&1 && echo buildx=ok || echo buildx=no; " +
            "echo dir=ro; echo registry=no ;;",
            // Registry queried only for an image present on the host, and by the account (its credentials), never with those of root.
            $"*:updates) [ $# -ge 2 ] || exit {x}; k \"$2\"; w=$2; shift 2; for r; do case $r in [!A-Za-z0-9]*|*[!A-Za-z0-9._/:@-]*) exit {x};; esac; done",
            "  for r; do l=$($D image inspect --format '{{join .RepoDigests \" \"}}' \"$r\" 2>/dev/null) || l=; m=; " +
            "[ -z \"$l\" ] || m=$(s \"timeout $w docker buildx imagetools inspect '$r' --format '{{.Manifest.Digest}}' 2>/dev/null\") || m=; " +
            "printf '%s\\t%s\\t%s\\n' \"$r\" \"$l\" \"$m\"; done; true ;;",
            $"*) exit {x} ;;",
            "esac"
        ];
    }

    /// <summary>
    ///     Stacks folder changed without a new install: the read script of the host ("check", <see cref="DockerOutput.DirPrefix" /> line)
    ///     still reads another folder than the saved one. False without this line (old script, simulator).
    /// </summary>
    public static bool StaleDir(string? stacksDir, string? checkOutput) =>
        DockerOutput.CheckDir(checkOutput) is { } seen && !string.Equals(seen, (stacksDir ?? "").Trim().TrimEnd('/'), StringComparison.Ordinal);

    private static string Number(long value) => Math.Clamp(value, 1, 999_999_999).ToString(CultureInfo.InvariantCulture);

    private static bool IsName(string? name) => name is not null && DockerValidator.Container(name) is null;

    /// <summary>"check" request (Docker version, number of stacks), like <see cref="DockerCommands.Check" />.</summary>
    public const string Check = "check";

    /// <summary>"df" request (disk space), like <see cref="DockerCommands.DiskUsage" />.</summary>
    public const string DiskUsage = "df";

    /// <summary>"rights" request: account, groups, Docker, Compose, buildx; folder always "read only".</summary>
    public const string Rights = "rights";

    /// <summary>"read" request: the host reading, with or without docker stats.</summary>
    public static string Read(bool stats) => stats ? "read 1" : "read 0";

    /// <summary>"files" request: compose and .env of the stack of the stacks folder; null if the name or the file is not in the list.</summary>
    public static string? Files(string? stack, string? composeFile) =>
        IsName(stack) && composeFile is not null && DockerOutput.ComposeFileNames.Contains(composeFile, StringComparer.Ordinal) ? $"files {stack} {composeFile}" : null;

    /// <summary>"logs" request: live logs of a container (c) or of a stack by its project (s); null if the name is not safe.</summary>
    public static string? Logs(DockerTargetKind kind, string? name, int tail) =>
        IsName(name) ? $"logs {(kind == DockerTargetKind.Stack ? "s" : "c")} {Number(tail)} {name}" : null;

    /// <summary>"since" request: timestamped lines of a container since N seconds; null if the name is not safe.</summary>
    public static string? Since(string? container, int tail, long seconds) => IsName(container) ? $"since {Number(tail)} {Number(seconds)} {container}" : null;

    /// <summary>"tail" request: last lines of a container; null if the name is not safe.</summary>
    public static string? Tail(string? container, int tail) => IsName(container) ? $"tail {Number(tail)} {container}" : null;

    /// <summary>"updates" request: local and registry digests; null without a safe image.</summary>
    public static string? Updates(IReadOnlyList<string> images, int timeoutSeconds) =>
        images.Count > 0 && images.All(i => i.Length > 0 && char.IsAsciiLetterOrDigit(i[0]) && i.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '/' or ':' or '@' or '-'))
            ? $"updates {Number(timeoutSeconds)} {string.Join(' ', images)}"
            : images.Count == 0 ? $"updates {Number(timeoutSeconds)}" : null;
}
