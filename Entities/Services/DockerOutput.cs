using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Entities.Models;

namespace Entities.Services;

/// <summary>Raw reading of a Docker host split: docker ps lines, docker compose ls JSON, compose files of the stacks folder.</summary>
public sealed record DockerRawRead(string Containers, string Stacks, IReadOnlyList<string> ComposeFiles, string Stats = "")
{
    /// <summary>SHA-256 of the compose files of the stacks folder, by path (sha256sum); empty on an old format.</summary>
    public IReadOnlyDictionary<string, string> Sums { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>docker images lines ("##images" section), for the build date of the images; empty on an old format.</summary>
    public string Images { get; init; } = "";
}

/// <summary>
///     Parsing of the Docker outputs, in the real format (Docker 26, Compose 2.26): <c>docker ps -a --no-trunc --format '{{json .}}'</c> (one object
///     per line), <c>docker compose ls -a --format json</c> (an array), compose files found in the stacks folder, and reading of the
///     files of a stack ("file=name base64", "env=base64" lines). An unreadable line is ignored. Pure core, tested.
/// </summary>
public static partial class DockerOutput
{
    /// <summary>Separators of the sections of a host reading (<see cref="DockerCommands.Read" />).</summary>
    public const string PsMarker = "##ps";

    public const string LsMarker = "##ls";
    public const string DirsMarker = "##dirs";
    public const string StatsMarker = "##stats";

    /// <summary><c>docker images --no-trunc --format '{{json .}}'</c> section (build date of the images).</summary>
    public const string ImagesMarker = "##images";

    /// <summary>Section of the SHA-256 of the compose files ("hash  path", sha256sum).</summary>
    public const string SumsMarker = "##sums";

    /// <summary>Line of the number of stacks of <see cref="DockerCommands.Check" /> ("piles=2").</summary>
    public const string StacksPrefix = "piles=";

    /// <summary>Line of the stacks folder written in the read script ("check" in read only: "dossier=/opt/stacks").</summary>
    public const string DirPrefix = "dossier=";

    /// <summary>Stacks folder read by the read script (<see cref="DirPrefix" /> line); null without this line.</summary>
    public static string? CheckDir(string? text) =>
        (text ?? "").Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith(DirPrefix, StringComparison.Ordinal)) is { } line
            ? line[DirPrefix.Length..].TrimEnd('/')
            : null;

    /// <summary>
    ///     Output of <see cref="DockerCommands.Check" />: version of the Docker server (first non-empty line) and number of stacks
    ///     ("piles=2", 0 without this line).
    /// </summary>
    public static (string Version, int Stacks) Check(string? text)
    {
        var lines = (text ?? "").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
        var stacks = lines.FirstOrDefault(l => l.StartsWith(StacksPrefix, StringComparison.Ordinal)) is { } line
                     && int.TryParse(line[StacksPrefix.Length..].Trim(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture,
                         out var count)
            ? count
            : 0;
        return (lines.FirstOrDefault(l => !l.StartsWith(StacksPrefix, StringComparison.Ordinal) && !l.StartsWith(DirPrefix, StringComparison.Ordinal)) ?? "", stacks);
    }

    /// <summary>Maximum expanded ports of a published range ("8000-8100": only the first ones).</summary>
    private const int MaxRange = 16;

    /// <summary>Compose files looked for in the folder of a stack, in Docker Compose order.</summary>
    public static IReadOnlyList<string> ComposeFileNames { get; } = ["compose.yaml", "compose.yml", "docker-compose.yaml", "docker-compose.yml"];

    /// <summary>Splits the output of a host reading into its three sections.</summary>
    public static DockerRawRead Split(string? text)
    {
        var sections = new Dictionary<string, StringBuilder>(StringComparer.Ordinal)
        {
            [PsMarker] = new(), [LsMarker] = new(), [DirsMarker] = new(), [StatsMarker] = new(), [SumsMarker] = new(), [ImagesMarker] = new()
        };
        StringBuilder? current = null;
        foreach (var raw in (text ?? "").Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (sections.TryGetValue(line.Trim(), out var section))
            {
                current = section;
                continue;
            }

            current?.Append(line).Append('\n');
        }

        var files = sections[DirsMarker].ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(f => f.StartsWith('/')).ToList();
        return new DockerRawRead(sections[PsMarker].ToString(), sections[LsMarker].ToString(), files, sections[StatsMarker].ToString())
        {
            Sums = Sums(sections[SumsMarker].ToString()), Images = sections[ImagesMarker].ToString()
        };
    }

    /// <summary>Reads each JSON line ("{…}") of a Docker output; a cut or malformed line is ignored.</summary>
    private static void EachJsonLine(string? text, Action<JsonElement> read)
    {
        foreach (var raw in (text ?? "").Split('\n'))
        {
            var line = raw.Trim();
            if (!line.StartsWith('{'))
                continue;
            try
            {
                using var json = JsonDocument.Parse(line);
                read(json.RootElement);
            }
            catch (JsonException)
            {
                // Cut or malformed line: ignored.
            }
        }
    }

    /// <summary>sha256sum lines ("64 hexadecimal digits, two spaces, absolute path") by path; an unreadable line is ignored.</summary>
    public static IReadOnlyDictionary<string, string> Sums(string? text)
    {
        var sums = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var raw in (text ?? "").Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.Length > 66 && line[64] == ' ' && line[66] == '/' && line[..64].All(Uri.IsHexDigit))
                sums[line[66..]] = line[..64].ToLowerInvariant();
        }

        return sums;
    }

    /// <summary>
    ///     CPU and RAM from <c>docker stats --no-stream --format '{{json .}}'</c> ("CPUPerc": "0.12%", "MemUsage": "12.5MiB / 3.8GiB"),
    ///     by container name; an unreadable line is ignored.
    /// </summary>
    public static IReadOnlyDictionary<string, (double? Cpu, long? Memory)> Stats(string? text)
    {
        var stats = new Dictionary<string, (double?, long?)>(StringComparer.Ordinal);
        EachJsonLine(text, root =>
        {
            var name = Text(root, "Name");
            if (name.Length == 0)
                return;
            var cpu = double.TryParse(Text(root, "CPUPerc").TrimEnd('%'), NumberStyles.Float, CultureInfo.InvariantCulture, out var percent) ? percent : (double?)null;
            stats[name] = (cpu, Bytes(Text(root, "MemUsage").Split('/')[0]));
        });

        return stats;
    }

    /// <summary>Containers with their CPU and RAM (<see cref="Stats" />); a container absent from the figures stays without.</summary>
    public static IReadOnlyList<DockerContainerDto> WithStats(IReadOnlyList<DockerContainerDto> containers, IReadOnlyDictionary<string, (double? Cpu, long? Memory)> stats) =>
        [.. containers.Select(c => stats.TryGetValue(c.Name, out var s) ? c with { CpuPercent = s.Cpu, MemoryBytes = s.Memory } : c)];

    /// <summary>Docker size ("12.5MiB", "1.2GiB", "512KiB", "3.4kB", "0B") in bytes; unreadable: null.</summary>
    public static long? Bytes(string? text)
    {
        var value = (text ?? "").Trim();
        var unit = value.Length;
        while (unit > 0 && char.IsLetter(value[unit - 1]))
            unit--;
        if (!double.TryParse(value[..unit], NumberStyles.Float, CultureInfo.InvariantCulture, out var number) || number < 0)
            return null;
        double? factor = value[unit..] switch
        {
            "B" => 1,
            "KiB" => ByteUnits.Kib,
            "MiB" => ByteUnits.Mib,
            "GiB" => ByteUnits.Gib,
            "TiB" => ByteUnits.Tib,
            "kB" or "KB" => 1e3,
            "MB" => 1e6,
            "GB" => 1e9,
            "TB" => 1e12,
            _ => null
        };
        return factor is { } f ? (long)Math.Round(number * f) : null;
    }

    /// <summary>
    ///     Space freed by "Clean up": sum of the "Total reclaimed space: 1.2GB" (docker image prune) and "Total: 512MB" (docker
    ///     builder prune) lines; no readable line: null.
    /// </summary>
    public static long? Reclaimed(string? text)
    {
        long? total = null;
        foreach (Match match in ReclaimedLine().Matches(text ?? ""))
            if (Bytes(match.Groups[1].Value) is { } bytes)
                total = (total ?? 0) + bytes;
        return total;
    }

    [GeneratedRegex(@"^\s*Total(?: reclaimed space)?:\s*(\S+)\s*$", RegexOptions.Multiline)]
    private static partial Regex ReclaimedLine();

    /// <summary>
    ///     Docker date ("2026-10-12 09:14:03 +0200 CEST", offset kept); unreadable or empty: null.
    /// </summary>
    public static DateTimeOffset? DockerDate(string? text)
    {
        var value = (text ?? "").Trim();
        if (value.Length < 25)
            return null;
        return DateTimeOffset.TryParseExact(value[..25], "yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? date
            : null;
    }

    /// <summary>
    ///     Image to show: "nginx:1.20@sha256:…" (pinned by a rollback) becomes "nginx:1.20"; without a tag ("nginx@sha256:…"),
    ///     as is.
    /// </summary>
    public static string DisplayImage(string? image, IReadOnlyDictionary<string, string>? tags = null)
    {
        var name = image ?? "";
        var at = name.IndexOf("@sha256:", StringComparison.Ordinal);
        if (at > 0 && name[..at].LastIndexOf(':') > name[..at].LastIndexOf('/'))
            return name[..at];
        // Container recreated or stopped after a rollback: Docker keeps "nginx@sha256:…" without the tag; that of the local image.
        return at > 0 && tags is not null && tags.TryGetValue(name, out var tagged) ? tagged : name;
    }

    /// <summary>
    ///     Tag of the local images by digest ("nginx@sha256:…" → "nginx:1.20") from <c>docker images --digests</c>; the first
    ///     tag read if several carry the same digest.
    /// </summary>
    public static IReadOnlyDictionary<string, string> ImageTags(string? text)
    {
        var tags = new Dictionary<string, string>(StringComparer.Ordinal);
        EachJsonLine(text, root =>
        {
            var (repository, tag, digest) = (Text(root, "Repository"), Text(root, "Tag"), Text(root, "Digest"));
            if (repository.Length > 0 && repository != "<none>" && tag.Length > 0 && tag != "<none>" && digest.StartsWith("sha256:", StringComparison.Ordinal))
                tags.TryAdd(repository + "@" + digest, repository + ":" + tag);
        });

        return tags;
    }

    /// <summary>Containers with the image to show (<see cref="DisplayImage" />), after looking up their build date.</summary>
    public static IReadOnlyList<DockerContainerDto> WithDisplayImages(IReadOnlyList<DockerContainerDto> containers, IReadOnlyDictionary<string, string>? tags = null) =>
        [.. containers.Select(c => DisplayImage(c.Image, tags) is var shown && shown != c.Image ? c with { Image = shown } : c)];

    /// <summary>"nginx" becomes "nginx:latest"; a digest ("@sha256:…") is removed.</summary>
    public static string ImageKey(string? image)
    {
        var name = (image ?? "").Trim();
        var at = name.IndexOf('@', StringComparison.Ordinal);
        if (at >= 0)
            name = name[..at];
        return name.LastIndexOf(':') > name.LastIndexOf('/') ? name : name + ":latest";
    }

    /// <summary>
    ///     Build date of the images from <c>docker images --no-trunc --format '{{json .}}'</c>, by "Repository:Tag", "Repository@Digest" and by full ID
    ///     ("sha256:…"); an unnamed image ("&lt;none&gt;") is only known by its ID.
    /// </summary>
    public static IReadOnlyDictionary<string, DateTimeOffset> Images(string? text)
    {
        var images = new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);
        EachJsonLine(text, root =>
        {
            if (DockerDate(Text(root, "CreatedAt")) is not { } created)
                return;
            var repository = Text(root, "Repository");
            var tag = Text(root, "Tag");
            if (repository.Length > 0 && repository != "<none>" && tag.Length > 0 && tag != "<none>")
                images[repository + ":" + tag] = created;
            var digest = Text(root, "Digest");
            if (repository.Length > 0 && repository != "<none>" && digest.StartsWith("sha256:", StringComparison.Ordinal))
                images[repository + "@" + digest] = created;
            var id = Text(root, "ID");
            if (id.Length > 0)
                images[id] = created;
        });

        return images;
    }

    /// <summary>Containers with the build date of their image (<see cref="Images" />); an unknown image stays without.</summary>
    public static IReadOnlyList<DockerContainerDto> WithImages(IReadOnlyList<DockerContainerDto> containers, IReadOnlyDictionary<string, DateTimeOffset> images) =>
        [.. containers.Select(c => (images.TryGetValue(c.Image.Contains('@', StringComparison.Ordinal) ? c.Image : ImageKey(c.Image), out var d) || images.TryGetValue(c.Image, out d)) ? c with { ImageCreatedAt = d } : c)];

    /// <summary>The docker command found no Docker running: its message before Docker 29, then since.</summary>
    public static bool IsStopped(IEnumerable<string> lines) =>
        lines.Any(l => l.Contains("cannot connect to the docker daemon", StringComparison.OrdinalIgnoreCase)
                       || l.Contains("failed to connect to the docker api", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    ///     Containers from <c>docker ps -a --format '{{json .}}'</c>, sorted by stack then by name. Those of wilco are known by the title of
    ///     their image or the label of a module; the core with all its stack, since nothing marks its database.
    /// </summary>
    public static IReadOnlyList<DockerContainerDto> Containers(string? text)
    {
        var list = new List<DockerContainerDto>();
        var cores = new HashSet<string>(StringComparer.Ordinal);
        EachJsonLine(text, root =>
        {
            var id = Text(root, "ID");
            var name = Text(root, "Names").Split(',')[0].Trim();
            if (id.Length == 0 || name.Length == 0)
                return;
            var labels = Labels(Text(root, "Labels"));
            var title = labels.GetValueOrDefault("org.opencontainers.image.title") ?? "";
            if (title == Constants.Product.Id + " API" && labels.GetValueOrDefault(ProjectLabel) is { Length: > 0 } core)
                cores.Add(core);
            list.Add(new DockerContainerDto
            {
                Id = id.Length > 12 ? id[..12] : id, Name = name, Image = Text(root, "Image"), State = Text(root, "State").ToLowerInvariant(),
                Status = Text(root, "Status"), Ports = Ports(Text(root, "Ports")), Stack = labels.GetValueOrDefault(ProjectLabel) is { Length: > 0 } p ? p : null,
                Service = labels.GetValueOrDefault(ServiceLabel) is { Length: > 0 } s ? s : null,
                CreatedAt = DockerDate(Text(root, "CreatedAt")),
                IsWilco = title == Constants.Product.Id || title.StartsWith(Constants.Product.Id + " ", StringComparison.Ordinal) || labels.ContainsKey("wilco.module")
            });
        });

        return [.. list.Select(c => c.Stack is { } stack && cores.Contains(stack) ? c with { IsWilco = true } : c).OrderBy(c => c.Stack ?? "￿", StringComparer.Ordinal).ThenBy(c => c.Name, StringComparer.Ordinal)];
    }

    /// <summary>Compose label of the project of a container.</summary>
    public const string ProjectLabel = "com.docker.compose.project";

    public const string ServiceLabel = "com.docker.compose.service";
    public const string WorkingDirLabel = "com.docker.compose.project.working_dir";
    public const string ConfigFilesLabel = "com.docker.compose.project.config_files";

    /// <summary>
    ///     docker ps labels ("key=value" separated by commas, a value possibly containing some): a comma only separates if it
    ///     is followed by a key and a "=".
    /// </summary>
    public static IReadOnlyDictionary<string, string> Labels(string? text)
    {
        var labels = new Dictionary<string, string>(StringComparer.Ordinal);
        if (string.IsNullOrEmpty(text))
            return labels;
        foreach (var part in LabelSeparator().Split(text))
        {
            var equal = part.IndexOf('=', StringComparison.Ordinal);
            if (equal > 0)
                labels.TryAdd(part[..equal].Trim(), part[(equal + 1)..]);
        }

        return labels;
    }

    /// <summary>
    ///     docker ps ports ("0.0.0.0:8082->8080/tcp, :::8082->8080/tcp, 6379/tcp"): a port published in IPv4 and in IPv6 is counted only
    ///     once; a range is expanded (16 ports at most). Sorted by container port.
    /// </summary>
    public static IReadOnlyList<DockerPortDto> Ports(string? text)
    {
        var ports = new List<DockerPortDto>();
        foreach (var raw in TextRules.CommaList(text))
        {
            var slash = raw.LastIndexOf('/');
            var protocol = slash > 0 ? raw[(slash + 1)..] : "tcp";
            var body = slash > 0 ? raw[..slash] : raw;
            var arrow = body.IndexOf("->", StringComparison.Ordinal);
            if (arrow < 0)
            {
                foreach (var port in Range(body))
                    ports.Add(new DockerPortDto { ContainerPort = port, Protocol = protocol });
                continue;
            }

            var host = body[..arrow];
            var colon = host.LastIndexOf(':');
            var hostPorts = Range(colon >= 0 ? host[(colon + 1)..] : host);
            var containerPorts = Range(body[(arrow + 2)..]);
            for (var i = 0; i < containerPorts.Count; i++)
                ports.Add(new DockerPortDto { HostPort = i < hostPorts.Count ? hostPorts[i] : null, ContainerPort = containerPorts[i], Protocol = protocol });
        }

        return [.. ports.Distinct().OrderBy(p => p.ContainerPort).ThenBy(p => p.HostPort ?? 0)];
    }

    /// <summary>"8080" or "8000-8003"; unreadable: no port.</summary>
    private static List<int> Range(string text)
    {
        var dash = text.IndexOf('-', StringComparison.Ordinal);
        if (dash < 0)
            return int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var single) && single is > 0 and <= 65535 ? [single] : [];
        if (!int.TryParse(text[..dash], NumberStyles.None, CultureInfo.InvariantCulture, out var from)
            || !int.TryParse(text[(dash + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var to) || from <= 0 || to > 65535 || to < from)
            return [];
        return [.. Enumerable.Range(from, Math.Min(to - from + 1, MaxRange))];
    }

    /// <summary>
    ///     Stacks: those of <c>docker compose ls -a</c> (folder taken from their first compose file), those of the containers (Compose
    ///     labels) and those of the stacks folder without container (never started). Running out of total counted on the containers.
    /// </summary>
    public static IReadOnlyList<DockerStackDto> Stacks(string? composeLs, IReadOnlyList<DockerContainerDto> containers, IReadOnlyList<string> composeFiles,
        IReadOnlyDictionary<string, string>? workingDirs = null, IReadOnlyDictionary<string, IReadOnlyList<string>>? configFiles = null)
    {
        var known = new Dictionary<string, (string Directory, IReadOnlyList<string> Files)>(StringComparer.Ordinal);
        try
        {
            if (!string.IsNullOrWhiteSpace(composeLs) && composeLs.TrimStart().StartsWith('['))
            {
                using var json = JsonDocument.Parse(composeLs.Trim());
                foreach (var item in json.RootElement.EnumerateArray())
                {
                    var name = Text(item, "Name");
                    if (name.Length == 0)
                        continue;
                    var files = ConfigPaths(Text(item, "ConfigFiles"));
                    known[name] = (files.Count > 0 ? SplitPath(files[0]).Directory : "", files);
                }
            }
        }
        catch (JsonException)
        {
            // Unreadable docker compose ls output: stacks taken from the containers alone.
        }

        var folderFiles = composeFiles.Where(f => Validation.DockerValidator.Directory(f) is null).ToList();
        foreach (var file in folderFiles)
        {
            var (directory, _) = SplitPath(file);
            var name = ProjectName(directory);
            if (name.Length > 0 && !known.ContainsKey(name) && known.Values.All(k => k.Directory != directory))
                known[name] = (directory, [file]);
        }

        foreach (var stack in containers.Select(c => c.Stack).OfType<string>().Distinct(StringComparer.Ordinal))
        {
            if (known.ContainsKey(stack))
                continue;
            var files = configFiles?.GetValueOrDefault(stack) ?? [];
            known[stack] = workingDirs?.GetValueOrDefault(stack) is { Length: > 0 } dir ? (dir, files)
                : files.Count > 0 ? (SplitPath(files[0]).Directory, files)
                : ("", []);
        }

        // Stack whose labels only gave temporary files (rollback of an old version): the compose.yaml of its folder prevails.
        foreach (var lost in known.Where(k => k.Value.Files.Count == 0).Select(k => k.Key).ToList())
            if (folderFiles.FirstOrDefault(f => SplitPath(f).Directory is var dir && (known[lost].Directory.Length > 0 ? dir == known[lost].Directory : ProjectName(dir) == lost)) is { } inFolder)
                known[lost] = (SplitPath(inFolder).Directory, [inFolder]);

        return
        [
            .. known.Select(k =>
            {
                var mine = containers.Where(c => c.Stack == k.Key).ToList();
                return new DockerStackDto
                {
                    Name = k.Key, Directory = k.Value.Directory, ComposeFile = SingleFile(k.Value.Directory, k.Value.Files), ConfigFiles = k.Value.Files,
                    Running = mine.Count(c => c.IsRunning), Total = mine.Count, State = StackState(mine)
                };
            }).OrderBy(s => s.Name, StringComparer.Ordinal)
        ];
    }

    /// <summary>
    ///     Compose files of a project ("/a/compose.yaml,/a/compose.prod.yaml"): all valid (absolute path, without space or ".."), otherwise
    ///     none (the stack is then neither editable nor startable, only stoppable by its name).
    /// </summary>
    public static IReadOnlyList<string> ConfigPaths(string? text)
    {
        var files = TextRules.CommaList(text).Distinct(StringComparer.Ordinal)
            .Where(f => !TempOverride().IsMatch(f)).ToList();
        return files.All(f => Validation.DockerValidator.Directory(f) is null) ? files : [];
    }

    /// <summary>
    ///     Temporary override of a rollback (<see cref="DockerCommands.Revert" />, "/tmp/wilco-revert.XXXXXX", or "/tmp/tmp.XXXXXXXXXX" for old versions):
    ///     deleted afterwards but kept in the container labels; it is never a file of the stack.
    /// </summary>
    [GeneratedRegex(@"^/tmp/(tmp|wilco-revert)\.[A-Za-z0-9]+$")]
    private static partial Regex TempOverride();

    /// <summary>Name of the editable compose file: the only file of the project, in the stack folder; empty otherwise.</summary>
    public static string SingleFile(string directory, IReadOnlyList<string> files) =>
        directory.Length > 0 && files is [var only] && SplitPath(only) is var (dir, name) && dir == directory ? name : "";

    /// <summary>Compose files of each stack from the container labels (docker ps), when docker compose ls does not give them.</summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<string>> ConfigFiles(string? text)
    {
        var files = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        EachJsonLine(text, root =>
        {
            var labels = Labels(Text(root, "Labels"));
            if (labels.GetValueOrDefault(ProjectLabel) is { Length: > 0 } project && ConfigPaths(labels.GetValueOrDefault(ConfigFilesLabel)) is { Count: > 0 } paths)
                files.TryAdd(project, paths);
        });

        return files;
    }

    /// <summary>Working folder of each stack from the container labels (docker ps).</summary>
    public static IReadOnlyDictionary<string, string> WorkingDirs(string? text)
    {
        var dirs = new Dictionary<string, string>(StringComparer.Ordinal);
        EachJsonLine(text, root =>
        {
            var labels = Labels(Text(root, "Labels"));
            if (labels.GetValueOrDefault(ProjectLabel) is { Length: > 0 } project && labels.GetValueOrDefault(WorkingDirLabel) is { Length: > 0 } dir)
                dirs.TryAdd(project, dir);
        });

        return dirs;
    }

    /// <summary>
    ///     State of a stack from its containers: all running, all paused (neither "stopped", nor Start offered), none running
    ///     or paused (stopped), otherwise partly; without container, empty.
    /// </summary>
    public static DockerStackState StackState(int running, int total, int paused = 0) => total == 0 ? DockerStackState.Empty
        : running == total ? DockerStackState.Running
        : paused == total ? DockerStackState.Paused
        : running == 0 && paused == 0 ? DockerStackState.Stopped
        : DockerStackState.Partial;

    /// <summary>
    ///     State of a stack from its containers, the worst wins: a failed container (<see cref="DockerRules.IsFailed" />) marks it as
    ///     failed, even if all are running; otherwise <see cref="StackState(int, int, int)" />.
    /// </summary>
    public static DockerStackState StackState(IReadOnlyCollection<DockerContainerDto> containers)
    {
        ArgumentNullException.ThrowIfNull(containers);
        return containers.Any(DockerRules.IsFailed) ? DockerStackState.Failed
            : StackState(containers.Count(c => c.IsRunning), containers.Count, containers.Count(c => c.State == "paused"));
    }

    /// <summary>
    ///     Project name Docker Compose gives to the folder of a stack: its name, in lowercase, reduced to letters, digits, "-" and "_"
    ///     ("/opt/stacks/Mon App": "monapp").
    /// </summary>
    public static string ProjectName(string? directory)
    {
        var name = (directory ?? "").TrimEnd('/');
        name = name[(name.LastIndexOf('/') + 1)..].ToLowerInvariant();
        var kept = new string([.. name.Where(c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-' or '_')]);
        return kept.TrimStart('-', '_');
    }

    /// <summary>"/opt/stacks/web/compose.yaml": ("/opt/stacks/web", "compose.yaml").</summary>
    public static (string Directory, string File) SplitPath(string path)
    {
        var slash = path.LastIndexOf('/');
        return slash <= 0 ? ("", "") : (path[..slash], path[(slash + 1)..]);
    }

    /// <summary>
    ///     Files of a stack read by <see cref="DockerCommands.ReadFiles" />: "file=name base64" (its compose file) and "env=base64"
    ///     (.env, if it exists). Null: compose file absent, or another one than <paramref name="expected" /> (the one that will be written).
    /// </summary>
    public static (string ComposeFile, string Compose, string Env)? Files(string? text, string expected)
    {
        string? file = null;
        var compose = "";
        var env = "";
        foreach (var raw in (text ?? "").Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.StartsWith("file=", StringComparison.Ordinal))
            {
                var space = line.IndexOf(' ', StringComparison.Ordinal);
                file = space < 0 ? line[5..] : line[5..space];
                compose = space < 0 ? "" : Decode(line[(space + 1)..]);
            }
            else if (line.StartsWith("env=", StringComparison.Ordinal))
                env = Decode(line[4..]);
        }

        return file is { Length: > 0 } && file == expected ? (file, compose, env) : null;
    }

    /// <summary>Lines of compose.yaml and .env sent on the standard input of <see cref="DockerCommands.SaveFiles" />: two base64 lines.</summary>
    public static string FilesInput(string compose, string env) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes(compose)) + "\n" + Convert.ToBase64String(Encoding.UTF8.GetBytes(env)) + "\n";

    private static string Decode(string base64)
    {
        try
        {
            return Encoding.UTF8.GetString(Convert.FromBase64String(base64.Trim()));
        }
        catch (FormatException)
        {
            return "";
        }
    }

    private static string Text(JsonElement element, string name) =>
        JsonRead.Str(element, name) ?? "";

    [GeneratedRegex(@",(?=[A-Za-z0-9_.\-/]+=)")]
    private static partial Regex LabelSeparator();

    /// <summary>
    ///     Disk space: reads the "Type|Size|Reclaimable" lines of <c>docker system df</c>; null if no line is recognized.
    /// </summary>
    public static DockerDiskDto? Disk(string output)
    {
        var (images, containers, volumes, cache, found) = (0L, 0L, 0L, 0L, false);
        foreach (var line in (output ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = line.Split('|');
            if (parts.Length < 2 || ParseSize(parts[1]) is not { } bytes)
                continue;
            switch (parts[0].Trim())
            {
                case "Images": images = bytes; break;
                case "Containers": containers = bytes; break;
                case "Local Volumes": volumes = bytes; break;
                case "Build Cache": cache = bytes; break;
                default: continue;
            }

            found = true;
        }

        return found ? new DockerDiskDto { Images = images, Containers = containers, Volumes = volumes, BuildCache = cache } : null;
    }

    /// <summary>Docker size "1.234GB", "512MB", "20.48kB", "0B" (decimal units) in bytes; null if unreadable.</summary>
    public static long? ParseSize(string? text)
    {
        var value = (text ?? "").Trim();
        var split = value.Length;
        while (split > 0 && !char.IsAsciiDigit(value[split - 1]) && value[split - 1] != '.')
            split--;
        if (split == 0 || !double.TryParse(value[..split], NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
            return null;
        var factor = value[split..].Trim().ToUpperInvariant() switch
        {
            "B" or "" => 1d,
            "KB" => 1e3,
            "MB" => 1e6,
            "GB" => 1e9,
            "TB" => 1e12,
            "PB" => 1e15,
            _ => -1d
        };
        return factor < 0 ? null : (long)Math.Round(number * factor);
    }
}
