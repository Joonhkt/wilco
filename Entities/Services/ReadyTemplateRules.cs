using System.Globalization;
using System.Text.RegularExpressions;
using Entities.Models;
using Entities.Resources;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>
///     Cloud image publisher of the "Ready to use: official cloud images" setting: version index, path of the image and of the
///     checksum file ({v}: version, {c}: Debian codename), usual account, QEMU agent included.
/// </summary>
public sealed record ReadyImageSource(string Family, string Label, string IndexUrl, string ImagePath, string ChecksumPath, string User, bool Agent);

/// <summary>Version of an official image: "Debian 13" (trixie), "Ubuntu 24.04".</summary>
public sealed record ReadyImageVersion(ReadyImageSource Source, string Version, string? Codename = null)
{
    /// <summary>"debian-13", "ubuntu-2404", "alma-9".</summary>
    public string Id => $"{Source.Family}-{Version.Replace(".", "", StringComparison.Ordinal)}";

    public string Label => $"{Source.Label} {Version}";
    public string ImageUrl => Combine(Source.IndexUrl, Fill(Source.ImagePath));
    public string ChecksumUrl => Combine(Source.IndexUrl, Fill(Source.ChecksumPath));
    public string Host => new Uri(Source.IndexUrl).Host;

    /// <summary>Name of the published file (searched in the checksum file).</summary>
    public string FileName => ImageUrl[(ImageUrl.LastIndexOf('/') + 1)..];

    public ReadyImageDto ToDto(DateOnly? published) => new() { Id = Id, Label = Label, Host = Host, Agent = Source.Agent, User = Source.User, Published = published };

    private string Fill(string path) => path.Replace("{v}", Version, StringComparison.Ordinal).Replace("{c}", Codename ?? "", StringComparison.Ordinal);

    private static string Combine(string root, string path) => root.TrimEnd('/') + "/" + path.TrimStart('/');
}

/// <summary>Steps of the job of a ready-to-use template, in order.</summary>
public enum ReadyStepKind
{
    Download,
    Reuse,
    Create,
    Clone,
    Drives,
    User,
    Snippet,
    Clean,
    Stop,
    Start,
    Manual,
    Virtio,
    Answer,
    CreateWindows,
    Install,
    Eject,
    Convert,
    Tag,

    /// <summary>Answer ISO (administrator password) deleted whatever happens: success, failure, timeout, interruption, VM deleted.</summary>
    AnswerCleanup
}

/// <summary>QEMU agent of a template: in the image, set by snippet, already in the VM, or absent (chosen).</summary>
public enum ReadyAgentMode
{
    Included,
    Snippet,
    Present,
    None
}

/// <summary>What decides the steps.</summary>
public sealed record ReadyPlanInput(ReadyTemplateSource Source, bool Windows, bool Copy, bool ImagePresent, ReadyAgentMode Agent, bool DriversPresent);

/// <summary>What the checks of an existing VM know about it (configuration and agent).</summary>
public sealed record ReadyVmFacts(
    string Name,
    bool Windows,
    bool Running,
    bool AgentAnswers,
    string? OsName,
    bool CloudInitDrive,
    bool SerialConsole,
    string? Disk,
    long DiskBytes,
    string? DiskStorage,
    string? Bridge,
    bool Copy);

/// <summary>
///     Ready-to-use templates (pure core): publishers and versions of the cloud images read on their sites, official checksums, names
///     tpl-&lt;os&gt;-&lt;version&gt;, tag and mark, checks and steps according to the source, unplugged network of a copy, cleanup of a Linux VM.
/// </summary>
public static partial class ReadyTemplateRules
{
    /// <summary>
    ///     Instants (since startup) at which the Enter key is sent to a Windows 11 VM: in UEFI, the Windows CD waits at "Press
    ///     any key to boot from CD" for about 5 s, shortly after power on. Four sends over the first 12 seconds catch it
    ///     without tuning.
    /// </summary>
    private static readonly TimeSpan[] _Windows11BootKeyTimes = [TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(6), TimeSpan.FromSeconds(9), TimeSpan.FromSeconds(12)];

    /// <summary>
    ///     Sends of the Enter key when booting on the ISO (<see cref="_Windows11BootKeyTimes" />): only for Windows 11 client
    ///     (UEFI, <see cref="NewVmRules.IsWindows11ClientIso" />); none for another ISO, booted in BIOS without prompt.
    /// </summary>
    public static IReadOnlyList<TimeSpan> BootKeyTimes(string? windowsIso) =>
        windowsIso is { Length: > 0 } iso && NewVmRules.IsWindows11ClientIso(NewVmRules.IsoName(iso)) ? _Windows11BootKeyTimes : [];

    /// <summary>Tag set on each ready-to-use template ("New VM" puts them first).</summary>
    public const string Tag = "pret-a-l-emploi";

    /// <summary>Default setting: Debian (SHA512SUMS), Ubuntu (SHA256SUMS), AlmaLinux and Rocky (CHECKSUM), official sites.</summary>
    public const string DefaultSources =
        "debian Debian https://cloud.debian.org/images/cloud/ {c}/latest/debian-{v}-genericcloud-amd64.qcow2 {c}/latest/SHA512SUMS debian 0 ; "
        + "ubuntu Ubuntu https://cloud-images.ubuntu.com/releases/ {v}/release/ubuntu-{v}-server-cloudimg-amd64.img {v}/release/SHA256SUMS ubuntu 0 ; "
        + "alma AlmaLinux https://repo.almalinux.org/almalinux/ {v}/cloud/x86_64/images/AlmaLinux-{v}-GenericCloud-latest.x86_64.qcow2 {v}/cloud/x86_64/images/CHECKSUM almalinux 1 ; "
        + "rocky Rocky https://dl.rockylinux.org/pub/rocky/ {v}/images/x86_64/Rocky-{v}-GenericCloud-Base.latest.x86_64.qcow2 {v}/images/x86_64/Rocky-{v}-GenericCloud-Base.latest.x86_64.qcow2.CHECKSUM rocky 1";

    /// <summary>Debian codenames (cloud.debian.org directories) and their version.</summary>
    private static readonly IReadOnlyDictionary<string, string> _DebianCodenames = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["bookworm"] = "12", ["trixie"] = "13", ["forky"] = "14", ["duke"] = "15"
    };

    /// <summary>
    ///     Publishers of the setting: one line per publisher, separated by ";" or a line break, fields separated by spaces "id nom index image
    ///     sommes compte agent";
    ///     index in https only, incomplete or duplicate line ignored.
    /// </summary>
    public static IReadOnlyList<ReadyImageSource> ParseSources(string? text)
    {
        var sources = new List<ReadyImageSource>();
        foreach (var line in (text ?? "").Split([';', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (line.Split(' ', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries) is not [var family, var label, var index, var image, var sums, var user, var agent]
                || !FamilyRegex().IsMatch(family) || label.Length == 0 || image.Length == 0 || sums.Length == 0 || !UserRegex().IsMatch(user)
                || !Uri.TryCreate(index, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps
                || sources.Any(s => s.Family == family))
                continue;
            sources.Add(new ReadyImageSource(family, label, index, image, sums, user, agent == "1"));
        }

        return sources;
    }

    /// <summary>
    ///     Versions read in the publisher's index page (directory links "9/", "24.04/", "trixie/"), most recent first,
    ///     <paramref name="keep" /> at most: Debian by known codename, Ubuntu in LTS ("24.04", even year), the others in major version.
    /// </summary>
    public static IReadOnlyList<ReadyImageVersion> ParseVersions(ReadyImageSource source, string? html, int keep)
    {
        ArgumentNullException.ThrowIfNull(source);
        var folders = DirectoryLinkRegex().Matches(html ?? "").Select(m => m.Groups["d"].Value).Distinct(StringComparer.Ordinal).ToList();
        var codenames = source.ImagePath.Contains("{c}", StringComparison.Ordinal);
        var versions = new List<ReadyImageVersion>();
        foreach (var folder in folders)
        {
            if (codenames)
            {
                if (_DebianCodenames.TryGetValue(folder, out var number))
                    versions.Add(new ReadyImageVersion(source, number, folder));
            }
            else if (MajorRegex().IsMatch(folder) && int.Parse(folder, CultureInfo.InvariantCulture) >= 8)
                versions.Add(new ReadyImageVersion(source, folder));
            else if (LtsRegex().Match(folder) is { Success: true } lts && int.Parse(lts.Groups["y"].Value, CultureInfo.InvariantCulture) % 2 == 0)
                versions.Add(new ReadyImageVersion(source, folder));
        }

        return [.. versions.OrderByDescending(v => Version.Parse(v.Version.Contains('.', StringComparison.Ordinal) ? v.Version : v.Version + ".0")).Take(Math.Max(1, keep))];
    }

    /// <summary>
    ///     Checksum of a file in an official checksum file: "hash  nom" (SHA256SUMS, SHA512SUMS) or "SHA256 (nom) = hash" (CHECKSUM);
    ///     algorithm from the length (64: sha256, 128: sha512); null if the file is not there.
    /// </summary>
    public static (string Algorithm, string Hash)? FindChecksum(string? text, string fileName)
    {
        foreach (var line in (text ?? "").Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var match = GnuSumRegex().Match(line);
            if (!match.Success)
                match = BsdSumRegex().Match(line);
            if (match.Success && match.Groups["f"].Value == fileName)
            {
                var hash = match.Groups["h"].Value.ToLowerInvariant();
                return (hash.Length == 64 ? "sha256" : "sha512", hash);
            }
        }

        return null;
    }

    /// <summary>Template name: "tpl-debian-13", "tpl-ubuntu-2404" (63 characters at most, lowercase, digits and dashes).</summary>
    public static string TemplateName(string os, string version)
    {
        var name = $"tpl-{Slug(os)}-{Slug(version.Replace(".", "", StringComparison.Ordinal))}".TrimEnd('-');
        return name.Length > 63 ? name[..63] : name;
    }

    /// <summary>
    ///     Name from the system read by the agent (get-osinfo): Windows Server → "tpl-win2022", Linux → "tpl-debian-12"; without a reading,
    ///     from the VM name ("tpl-web-legacy").
    /// </summary>
    public static string NameFromOs(string? id, string? versionId, string? prettyName, string vmName)
    {
        if (WindowsYear(prettyName) is { } year)
            return $"tpl-win{year}";
        if (!string.IsNullOrWhiteSpace(id) && !string.IsNullOrWhiteSpace(versionId) && id != "mswindows")
            return TemplateName(id, id is "debian" or "rhel" or "almalinux" or "rocky" ? versionId.Split('.')[0] : versionId);
        return $"tpl-{Slug(vmName)}".TrimEnd('-');
    }

    /// <summary>Name of a Windows template from its ISO ("…SERVER_2025…" → "tpl-win2025"); "tpl-windows" without a year.</summary>
    public static string WindowsNameFromIso(string iso) => WindowsYear(iso) is { } year ? $"tpl-win{year}" : "tpl-windows";

    /// <summary>Tags of the template: those already there (";", "," or spaces) plus <see cref="Tag" />, without duplicates.</summary>
    public static IReadOnlyList<string> Tags(string? existing) =>
        [.. (existing ?? "").Split([';', ',', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Append(Tag).Distinct(StringComparer.Ordinal)];

    /// <summary>The template carries the <see cref="Tag" /> tag ("prod;pret-a-l-emploi").</summary>
    public static bool HasTag(string? tags) =>
        (tags ?? "").Split([';', ',', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Contains(Tag, StringComparer.Ordinal);

    /// <summary>Mark of the template (line of its description): "wilco-pret=debian-13;date=2026-11-05".</summary>
    public static string Mark(string source, DateOnly date) => string.Create(CultureInfo.InvariantCulture, $"wilco-pret={source};date={date:yyyy-MM-dd}");

    /// <summary>Mark of a copy made by the wizard ("wilco-pret-copie=214"): only a VM that carries it can be deleted by "Undo".</summary>
    public static string CopyMark(int sourceVmId) => string.Create(CultureInfo.InvariantCulture, $"wilco-pret-copie={sourceVmId}");

    /// <summary>Number of the source VM of a wizard copy, from its description; null if it is not one.</summary>
    public static int? CopyOf(string? description) =>
        description is not null && CopyMarkRegex().Match(description) is { Success: true } m
                                && int.TryParse(m.Groups["n"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var n)
            ? n
            : null;

    /// <summary>"Undo" refused (null: permitted): a VM marked as a wizard copy, not a template, its name retyped identically.</summary>
    public static string? UndoRefusal(string name, string? description, bool isTemplate, string confirm) =>
        CopyOf(description) is null || isTemplate ? F(Messages.Ready_Error_NotCopy, name)
        : !string.Equals(confirm.Trim(), name, StringComparison.Ordinal) ? Messages.Ready_Error_UndoName
        : null;

    /// <summary>
    ///     Image chosen by default: the most recent one whose image is published (date read on the site, Debian 14 "forky" listed without an image
    ///     is not taken), otherwise the first one; null without an image.
    /// </summary>
    public static ReadyImageDto? DefaultImage(IReadOnlyList<ReadyImageDto> images)
    {
        ArgumentNullException.ThrowIfNull(images);
        return images.FirstOrDefault(i => i.Published is not null) ?? (images.Count > 0 ? images[0] : null);
    }

    /// <summary>
    ///     Clone of a ready-to-use template (New VM): neither the <see cref="Tag" /> tag nor the "wilco-pret=…" mark of the template;
    ///     completes <paramref name="values" /> (requested tags kept, "delete" for what becomes empty). Nothing to remove: nothing changes.
    /// </summary>
    public static void StripFromClone(IDictionary<string, string?> values, string? cloneTags, string? cloneDescription)
    {
        ArgumentNullException.ThrowIfNull(values);
        var deletes = new List<string>();
        var tags = values.TryGetValue("tags", out var asked) ? asked : cloneTags;
        if (HasTag(tags))
        {
            var rest = Tags(tags).Where(t => t != Tag).ToList();
            if (rest.Count > 0)
                values["tags"] = string.Join(';', rest);
            else
            {
                values.Remove("tags");
                deletes.Add("tags");
            }
        }

        var lines = (cloneDescription ?? "").Split('\n');
        if (lines.Any(IsMarkLine))
        {
            var kept = string.Join("\n", lines.Where(l => !IsMarkLine(l))).Trim();
            if (kept.Length > 0)
                values["description"] = kept;
            else
                deletes.Add("description");
        }

        if (deletes.Count > 0)
            values["delete"] = string.Join(',', (values.TryGetValue("delete", out var existing) && existing is { Length: > 0 } ? existing.Split(',') : []).Concat(deletes));
    }

    /// <summary>
    ///     Template note ("clones essai-*. "): never kept on the clone, the new VM is born without a note. To be called after
    ///     <see cref="StripFromClone" />; no effect when the clone has no note.
    /// </summary>
    public static void DropTemplateNote(IDictionary<string, string?> values, string? cloneDescription)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (string.IsNullOrWhiteSpace(cloneDescription))
            return;
        values.Remove("description");
        var existing = values.TryGetValue("delete", out var current) && current is { Length: > 0 } ? current.Split(',') : [];
        if (!existing.Contains("description", StringComparer.Ordinal))
            values["delete"] = string.Join(',', existing.Append("description"));
    }

    private static bool IsMarkLine(string line) =>
        line.StartsWith("wilco-pret=", StringComparison.Ordinal) || line.StartsWith("wilco-pret-copie=", StringComparison.Ordinal);

    /// <summary>Public key offered by default: the team's default key, otherwise the first of the team, otherwise the first of mine; null without a
    /// key.</summary>
    public static string? DefaultKey(IEnumerable<(string Line, bool Default)> team, IEnumerable<string> mine)
    {
        var keys = team.ToList();
        return keys.FirstOrDefault(k => k.Default).Line ?? keys.Select(k => k.Line).FirstOrDefault() ?? mine.FirstOrDefault();
    }

    /// <summary>GB to add to the imported disk to reach <paramref name="targetGb" /> (rounded up to the next GB); null if it is already there.</summary>
    public static int? GrowGb(long currentBytes, int targetGb)
    {
        var current = (int)Math.Ceiling(currentBytes / (double)(1L << 30));
        return targetGb > current ? targetGb - current : null;
    }

    /// <summary>Description with the mark: a mark already there is replaced, the rest is kept.</summary>
    public static string Describe(string? description, string mark)
    {
        var lines = (description ?? "").Split('\n').Where(l => !l.StartsWith("wilco-pret=", StringComparison.Ordinal) && !l.StartsWith("wilco-pret-copie=", StringComparison.Ordinal) && l.Trim().Length > 0);
        return string.Join("\n", lines.Append(mark));
    }

    /// <summary>
    ///     Network card plugged or unplugged ("virtio=…,bridge=vmbr0,link_down=1"): a copy starts unplugged to be cleaned
    ///     without taking the address of the source VM.
    /// </summary>
    public static string LinkDown(string net, bool down)
    {
        var parts = net.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Where(p => !p.StartsWith("link_down=", StringComparison.Ordinal));
        return string.Join(',', down ? parts.Append("link_down=1") : parts);
    }

    /// <summary>
    ///     Cards to plug back at the end of the wizard: those it unplugged itself. Source VM without copy: none (it unplugged
    ///     nothing); copy: those plugged on the source VM; VM created by the wizard (no source): all the unplugged ones.
    /// </summary>
    public static IReadOnlyList<string> NicsToReplug(IReadOnlyDictionary<string, string> config, IReadOnlyDictionary<string, string>? source, bool fromVm,
        bool copy)
    {
        ArgumentNullException.ThrowIfNull(config);
        if (fromVm && !copy)
            return [];
        return [.. Nics(config).Where(n => IsDown(n.Value) && !(fromVm && (source is null || !source.TryGetValue(n.Key, out var before) || IsDown(before))))
            .Select(n => n.Key)];

        static bool IsDown(string net) => net.Contains("link_down=1", StringComparison.Ordinal);
    }

    /// <summary>Network cards of a configuration (net0…net31).</summary>
    public static IReadOnlyList<KeyValuePair<string, string>> Nics(IReadOnlyDictionary<string, string> config) =>
        [.. config.Where(kv => NicKeyRegex().IsMatch(kv.Key)).OrderBy(kv => kv.Key, StringComparer.Ordinal)];

    /// <summary>Bridge of the first card ("bridge=vmbr0"), null without a card.</summary>
    public static string? Bridge(IReadOnlyDictionary<string, string> config) =>
        Nics(config).Select(kv => BridgeRegex().Match(kv.Value)).FirstOrDefault(m => m.Success)?.Groups["b"].Value;

    /// <summary>
    ///     Cleanup of a Linux VM through the agent (copy, network unplugged): cloud-init present (otherwise code 3), no static address written
    ///     in /etc/network/interfaces, NetworkManager or netplan outside cloud-init (otherwise code 4, the file on the output), then
    ///     NetworkManager profiles written by cloud-init removed (their address would stay in the template), "cloud-init clean", machine-id emptied and
    ///     host SSH keys erased.
    /// </summary>
    public const string CleanCommand =
        "command -v cloud-init >/dev/null 2>&1 || exit 3; "
        + "f=$(grep -lEs '^[[:space:]]*iface[[:space:]]+[^[:space:]]+[[:space:]]+inet6?[[:space:]]+static' /etc/network/interfaces /etc/network/interfaces.d/* | grep -v cloud-init | head -n1); "
        + "[ -z \"$f\" ] && f=$(grep -ls 'method=manual' /etc/NetworkManager/system-connections/* | grep -v cloud-init | head -n1); "
        + "[ -z \"$f\" ] && f=$(grep -lEs '^[[:space:]]*addresses:' /etc/netplan/*.yaml | grep -v cloud-init | head -n1); "
        + "[ -n \"$f\" ] && { echo \"$f\"; exit 4; }; "
        + "rm -f /etc/NetworkManager/system-connections/cloud-init-*; "
        + "cloud-init clean --logs --machine-id >/dev/null 2>&1 || cloud-init clean --logs; "
        + "truncate -s 0 /etc/machine-id; rm -f /var/lib/dbus/machine-id /etc/ssh/ssh_host_*; sync; echo ok";

    /// <summary>Command to install the agent in a Linux VM ("by hand" action).</summary>
    public const string AgentInstallCommand = "sudo apt install -y qemu-guest-agent || sudo dnf install -y qemu-guest-agent; sudo systemctl enable --now qemu-guest-agent";

    /// <summary>Reason for a refused cleanup according to its code (3: no cloud-init, 4: static address in the given file); null if it succeeded.</summary>
    public static string? CleanRefusal(int? exitCode, string output, string vmName) => exitCode switch
    {
        0 => null,
        3 => F(Messages.Ready_Error_NoCloudInit, vmName),
        4 => F(Messages.Ready_Error_StaticAddress, vmName, output.Trim().Split('\n')[0]),
        _ => F(Messages.Ready_Error_CleanFailed, vmName, exitCode?.ToString(CultureInfo.InvariantCulture) ?? "?", output.Trim())
    };

    /// <summary>Reason of a failed cleanup that its signature does not allow again: the step cannot be retried. <paramref name="sourceId" />: the VM prepared, or copied.</summary>
    public static string CleanedOnce(string reason, int vmId, string name, int sourceId) =>
        vmId == sourceId ? F(Messages.Ready_Error_CleanedOnce_Vm, reason, name) : F(Messages.Ready_Error_CleanedOnce_Copy, reason, name, vmId);

    /// <summary>Job steps according to the source (Windows from an ISO: unattended installation).</summary>
    public static IReadOnlyList<ReadyStepKind> Plan(ReadyPlanInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var steps = new List<ReadyStepKind>();
        switch (input.Source)
        {
            case ReadyTemplateSource.CloudImage:
                steps.AddRange([input.ImagePresent ? ReadyStepKind.Reuse : ReadyStepKind.Download, ReadyStepKind.Create, ReadyStepKind.Drives, ReadyStepKind.User]);
                if (input.Agent == ReadyAgentMode.Snippet)
                    steps.Add(ReadyStepKind.Snippet);
                break;
            case ReadyTemplateSource.Vm when input.Windows:
                if (input.Copy)
                    steps.Add(ReadyStepKind.Clone);
                steps.Add(ReadyStepKind.Drives);
                if (input.Copy)
                    steps.Add(ReadyStepKind.Start);
                steps.Add(ReadyStepKind.Manual);
                break;
            case ReadyTemplateSource.Vm:
                if (input.Copy)
                    steps.Add(ReadyStepKind.Clone);
                steps.AddRange([ReadyStepKind.Drives, ReadyStepKind.User, ReadyStepKind.Clean, ReadyStepKind.Stop]);
                break;
            case ReadyTemplateSource.WindowsIso:
                if (!input.DriversPresent)
                    steps.Add(ReadyStepKind.Virtio);
                steps.AddRange([ReadyStepKind.Answer, ReadyStepKind.CreateWindows, ReadyStepKind.Install, ReadyStepKind.Eject]);
                break;
        }

        steps.AddRange([ReadyStepKind.Convert, ReadyStepKind.Tag]);
        if (input.Source == ReadyTemplateSource.WindowsIso)
            steps.Add(ReadyStepKind.AnswerCleanup);
        return steps;
    }

    /// <summary>Agent of an image: included, set by snippet (storage ready on the node), absent if chosen, otherwise impossible (null).</summary>
    public static ReadyAgentMode? ImageAgent(bool included, bool snippetReady, bool noAgent) =>
        included ? ReadyAgentMode.Included : snippetReady ? ReadyAgentMode.Snippet : noAgent ? ReadyAgentMode.None : null;

    /// <summary>Checks of an official image.</summary>
    public static IReadOnlyList<ReadyCheckDto> ImageChecks(string label, string storage, ReadyAgentMode? agent, string node, int diskGb)
    {
        var agentCheck = agent switch
        {
            ReadyAgentMode.Included => Check(Messages.Ready_Check_Agent, Messages.Ready_Agent_Included, ReadyCheckVerdict.Ok),
            ReadyAgentMode.Snippet => Check(Messages.Ready_Check_Agent, F(Messages.Ready_Agent_Snippet, label), ReadyCheckVerdict.Wilco),
            ReadyAgentMode.None => Check(Messages.Ready_Check_Agent, Messages.Ready_Agent_Skipped, ReadyCheckVerdict.Ok),
            _ => Check(Messages.Ready_Check_Agent, F(Messages.Ready_Agent_NoSnippet, label, node), ReadyCheckVerdict.Impossible)
        };
        return
        [
            Check(Messages.Ready_Check_Drive, F(Messages.Ready_Drive_Add, "ide2", storage), ReadyCheckVerdict.Wilco),
            agentCheck,
            Check(Messages.Ready_Check_Serial, Messages.Ready_Serial_Add, ReadyCheckVerdict.Wilco),
            Check(Messages.Ready_Check_Disk, F(Messages.Ready_Disk_Grow, diskGb), ReadyCheckVerdict.Wilco),
            Check(Messages.Ready_Check_Network, Messages.Ready_Network_Image, ReadyCheckVerdict.Ok),
            Check(Messages.Ready_Check_Identity, Messages.Ready_Identity_Image, ReadyCheckVerdict.Ok),
            Check(Messages.Ready_Check_CloudInit, Messages.Ready_CloudInit_Image, ReadyCheckVerdict.Ok)
        ];
    }

    /// <summary>Checks of an existing VM.</summary>
    public static IReadOnlyList<ReadyCheckDto> VmChecks(ReadyVmFacts vm, string cloudbaseUrl)
    {
        ArgumentNullException.ThrowIfNull(vm);
        var checks = new List<ReadyCheckDto>();
        var disk = vm.Disk is null
            ? Check(Messages.Ready_Check_Disk, Messages.Ready_Disk_None, ReadyCheckVerdict.Impossible)
            : Check(Messages.Ready_Check_Disk, F(Messages.Ready_Disk_Keep, vm.Disk, vm.DiskBytes / (1L << 30), vm.DiskStorage ?? ""), ReadyCheckVerdict.Ok);
        var drive = vm.CloudInitDrive
            ? Check(Messages.Ready_Check_Drive, Messages.Ready_Drive_Present, ReadyCheckVerdict.Ok)
            : Check(Messages.Ready_Check_Drive, F(Messages.Ready_Drive_Add, "ide2", vm.DiskStorage ?? ""), ReadyCheckVerdict.Wilco);
        if (vm.Windows)
        {
            checks.Add(vm.AgentAnswers
                ? Check(Messages.Ready_Check_Agent, F(Messages.Ready_Agent_Present, vm.OsName ?? vm.Name), ReadyCheckVerdict.Ok)
                : Check(Messages.Ready_Check_Agent, Messages.Ready_Agent_WindowsMissing, ReadyCheckVerdict.Manual, "virtio-win-guest-tools.exe"));
            checks.Add(Check(Messages.Ready_Check_Cloudbase, F(Messages.Ready_Cloudbase_Manual, vm.Copy ? Messages.Ready_TheCopy : vm.Name), ReadyCheckVerdict.Manual,
                cloudbaseUrl));
            checks.Add(Check(Messages.Ready_Check_Sysprep, Messages.Ready_Sysprep_Manual, ReadyCheckVerdict.Manual));
            checks.Add(drive);
            checks.Add(disk);
            checks.Add(Check(Messages.Ready_Check_Network, vm.Copy ? Messages.Ready_Network_WindowsCopy : F(Messages.Ready_Network_Bridge, vm.Bridge ?? "—"),
                ReadyCheckVerdict.Ok));
            return checks;
        }

        checks.Add(vm.AgentAnswers
            ? Check(Messages.Ready_Check_Agent, F(Messages.Ready_Agent_Present, vm.OsName ?? vm.Name), ReadyCheckVerdict.Ok)
            : vm.Running
                ? Check(Messages.Ready_Check_Agent, Messages.Ready_Agent_Silent, ReadyCheckVerdict.Manual, AgentInstallCommand)
                : Check(Messages.Ready_Check_Agent, Messages.Ready_Agent_Stopped, ReadyCheckVerdict.Wilco));
        checks.Add(Check(Messages.Ready_Check_CloudInit, Messages.Ready_CloudInit_Vm, ReadyCheckVerdict.Wilco));
        checks.Add(drive);
        checks.Add(vm.SerialConsole
            ? Check(Messages.Ready_Check_Serial, Messages.Ready_Serial_Present, ReadyCheckVerdict.Ok)
            : Check(Messages.Ready_Check_Serial, Messages.Ready_Serial_Add, ReadyCheckVerdict.Wilco));
        checks.Add(disk);
        checks.Add(Check(Messages.Ready_Check_Network, F(Messages.Ready_Network_Vm, vm.Bridge ?? "—"), ReadyCheckVerdict.Wilco));
        checks.Add(Check(Messages.Ready_Check_Identity, vm.Copy ? Messages.Ready_Identity_Copy : Messages.Ready_Identity_Vm, ReadyCheckVerdict.Wilco));
        return checks;
    }

    /// <summary>Checks of a Windows installation from an ISO (unattended installation).</summary>
    public static IReadOnlyList<ReadyCheckDto> WindowsIsoChecks(string iso, bool driversPresent, string storage, int diskGb, string? productKey, int edition)
    {
        var key = !string.IsNullOrWhiteSpace(productKey)
            ? Check(Messages.Ready_Check_ProductKey, Messages.Ready_Key_Given, ReadyCheckVerdict.Ok)
            : WindowsKmsKeys.IsEvaluation(iso)
                ? Check(Messages.Ready_Check_ProductKey, Messages.Ready_Key_Eval, ReadyCheckVerdict.Ok)
                : WindowsKmsKeys.For(iso, edition) is not null
                    ? Check(Messages.Ready_Check_ProductKey, F(Messages.Ready_Key_Kms, WindowsKmsKeys.IsDatacenter(edition) ? "Datacenter" : "Standard"), ReadyCheckVerdict.Ok)
                    : Check(Messages.Ready_Check_ProductKey, Messages.Ready_Key_Missing, ReadyCheckVerdict.Manual);
        return
        [
            Check(Messages.Ready_Check_WindowsIso, $"{IsoRulesName(iso)} ({LocaleFromIso(iso)})", ReadyCheckVerdict.Ok),
            driversPresent
                ? Check(Messages.Ready_Check_Drivers, Messages.Ready_Drivers_Present, ReadyCheckVerdict.Ok)
                : Check(Messages.Ready_Check_Drivers, Messages.Ready_Drivers_Download, ReadyCheckVerdict.Wilco),
            Check(Messages.Ready_Check_Answer, Messages.Ready_Answer_Wilco, ReadyCheckVerdict.Wilco),
            Check(Messages.Ready_Check_Agent, Messages.Ready_Agent_WindowsSetup, ReadyCheckVerdict.Wilco),
            Check(Messages.Ready_Check_Cloudbase, Messages.Ready_Cloudbase_Setup, ReadyCheckVerdict.Wilco),
            Check(Messages.Ready_Check_Sysprep, Messages.Ready_Sysprep_Setup, ReadyCheckVerdict.Wilco),
            Check(Messages.Ready_Check_Disk, F(Messages.Ready_Disk_New, diskGb, storage), ReadyCheckVerdict.Wilco),
            key
        ];
    }

    /// <summary>"Next" blocked: an impossible check, or by hand outside existing Windows (there, the job waits for the action).</summary>
    public static bool Blocked(IEnumerable<ReadyCheckDto> checks, bool windowsVm) =>
        checks.Any(c => c.Verdict == ReadyCheckVerdict.Impossible || (c.Verdict == ReadyCheckVerdict.Manual && !windowsVm));

    /// <summary>Answer ISO written by wilco ("cephfs:iso/wilco-answer-109.iso"): it carries the administrator password.</summary>
    public static bool IsAnswerIso(string volId) => AnswerIsoRegex().IsMatch(volId);

    /// <summary>
    ///     Answer ISOs left on a storage (job cut by an API restart): older than <paramref name="maxAge" />
    ///     (beyond the longest installation), never one without a date (it may be that of a running job).
    /// </summary>
    public static IReadOnlyList<string> StaleAnswerIsos(IEnumerable<(string VolId, long? CTime)> content, DateTimeOffset now, TimeSpan maxAge) =>
        [.. content.Where(c => IsAnswerIso(c.VolId) && c.CTime is { } t && now - DateTimeOffset.FromUnixTimeSeconds(t) > maxAge).Select(c => c.VolId).Distinct(StringComparer.Ordinal)];

    /// <summary>
    ///     Language of the Windows ISO from its name: "…_x64FRE_fr-fr.iso", "fr-fr_windows_server…", "fr_windows_server…" (MSDN) or
    ///     "…_64Bit_French_DC_STD…" (volume licenses) → French; American English otherwise. The language must be that of the ISO: otherwise
    ///     the installation cannot apply the language of the answer and stops at its first screen.
    /// </summary>
    public static string LocaleFromIso(string iso)
    {
        var name = IsoRulesName(iso);
        if (LocaleRegex().Match(name) is { Success: true } m)
            return $"{m.Groups["l"].Value.ToLowerInvariant()}-{m.Groups["r"].Value.ToUpperInvariant()}";
        if (MsdnLocaleRegex().Match(name) is { Success: true } msdn)
            return msdn.Groups["r"].Success
                ? $"{msdn.Groups["l"].Value.ToLowerInvariant()}-{msdn.Groups["r"].Value.ToUpperInvariant()}"
                : Locale(_Languages.GetValueOrDefault(msdn.Groups["l"].Value.ToLowerInvariant(), "en-us"));
        return LanguageNameRegex().Match(name) is { Success: true } v && _Languages.TryGetValue(v.Groups["n"].Value.ToLowerInvariant(), out var locale)
            ? Locale(locale)
            : "en-US";

        static string Locale(string code) => code[..3] + code[3..].ToUpperInvariant();
    }

    // Language of a volume license ISO ("French") or of a two-letter MSDN prefix ("fr") → Windows language (region uppercased
    // by Locale).
    private static readonly Dictionary<string, string> _Languages = new(StringComparer.Ordinal)
    {
        ["english"] = "en-us", ["englishinternational"] = "en-gb", ["french"] = "fr-fr", ["german"] = "de-de", ["spanish"] = "es-es",
        ["italian"] = "it-it", ["dutch"] = "nl-nl", ["portuguese"] = "pt-pt", ["brazilian"] = "pt-br", ["japanese"] = "ja-jp", ["korean"] = "ko-kr",
        ["chnsimp"] = "zh-cn", ["chntrad"] = "zh-tw", ["russian"] = "ru-ru", ["polish"] = "pl-pl", ["swedish"] = "sv-se", ["turkish"] = "tr-tr",
        ["czech"] = "cs-cz", ["hungarian"] = "hu-hu",
        ["en"] = "en-us", ["fr"] = "fr-fr", ["de"] = "de-de", ["es"] = "es-es", ["it"] = "it-it", ["nl"] = "nl-nl", ["pt"] = "pt-br", ["ja"] = "ja-jp",
        ["ko"] = "ko-kr", ["ru"] = "ru-ru", ["pl"] = "pl-pl", ["sv"] = "sv-se", ["tr"] = "tr-tr", ["cs"] = "cs-cz", ["hu"] = "hu-hu"
    };

    /// <summary>Administrator password accepted by Windows (at least 8 characters, uppercase, lowercase, digit; 127 at most).</summary>
    public static bool StrongPassword(string? password) =>
        password is { Length: >= 8 and <= 127 } p && p.Any(char.IsUpper) && p.Any(char.IsLower) && p.Any(char.IsDigit);

    /// <summary>Product key "XXXXX-XXXXX-XXXXX-XXXXX-XXXXX" (empty accepted: evaluation ISO or public KMS key of the edition).</summary>
    public static bool ValidProductKey(string? key) => string.IsNullOrWhiteSpace(key) || ProductKeyRegex().IsMatch(key.Trim());

    /// <summary>Storage to keep when the offered list changes (node, source): the current choice if still there, otherwise the first one, otherwise
    /// nothing.</summary>
    public static string PickStorage(IEnumerable<string> offered, string current)
    {
        ArgumentNullException.ThrowIfNull(offered);
        var list = offered.ToList();
        return list.Contains(current, StringComparer.Ordinal) ? current : list.FirstOrDefault() ?? "";
    }

    /// <summary>Name field when the source changes: cleared if it is still the one the wizard had offered (the new choice offers another), kept if
    /// typed.</summary>
    public static string ClearProposedName(string name, string? proposed) => proposed is not null && name == proposed ? "" : name;

    /// <summary>
    ///     Refusal of a deletion of an answer ISO by the background purge: only the arming refusal (production not armed) is retained, to be
    ///     audited only once; any other (transient) failure is retried at the next pass, the ISO contains the administrator password.
    /// </summary>
    public static bool RemembersPurgeRefusal(string? code) => code == ApiErrorCodes.DatacenterLocked;

    private static string IsoRulesName(string volume) => volume[(volume.LastIndexOf('/') + 1)..];

    private static ReadyCheckDto Check(string label, string detail, ReadyCheckVerdict verdict, string? command = null) =>
        new() { Label = label, Detail = detail, Verdict = verdict, Command = command };

    private static string? WindowsYear(string? text)
    {
        if (text is null || !(text.Contains("win", StringComparison.OrdinalIgnoreCase) || text.Contains("server", StringComparison.OrdinalIgnoreCase)))
            return null;
        var match = YearRegex().Match(text);
        return match.Success ? match.Value : null;
    }

    private static string Slug(string text) => SlugRegex().Replace(text.ToLowerInvariant(), "-").Trim('-');

    [GeneratedRegex(@"href=""(?:\./)?(?<d>[A-Za-z0-9._-]+)/""", RegexOptions.CultureInvariant)]
    private static partial Regex DirectoryLinkRegex();

    [GeneratedRegex(@"^\d{1,2}$", RegexOptions.CultureInvariant)]
    private static partial Regex MajorRegex();

    [GeneratedRegex(@"^(?<y>\d{2})\.04$", RegexOptions.CultureInvariant)]
    private static partial Regex LtsRegex();

    [GeneratedRegex(@"^(?<h>[0-9a-fA-F]{64}|[0-9a-fA-F]{128})\s+\*?(?<f>\S+)$", RegexOptions.CultureInvariant)]
    private static partial Regex GnuSumRegex();

    [GeneratedRegex(@"^SHA(256|512) \((?<f>[^)]+)\) = (?<h>[0-9a-fA-F]{64}|[0-9a-fA-F]{128})$", RegexOptions.CultureInvariant)]
    private static partial Regex BsdSumRegex();

    [GeneratedRegex(@"^[a-z][a-z0-9]{1,15}\z", RegexOptions.CultureInvariant)]
    private static partial Regex FamilyRegex();

    [GeneratedRegex(@"^[a-z_][a-z0-9_-]{0,31}\z", RegexOptions.CultureInvariant)]
    private static partial Regex UserRegex();

    [GeneratedRegex(@"(?:^|\n)wilco-pret-copie=(?<n>\d+)", RegexOptions.CultureInvariant)]
    private static partial Regex CopyMarkRegex();

    [GeneratedRegex(@"^net\d+$", RegexOptions.CultureInvariant)]
    private static partial Regex NicKeyRegex();

    [GeneratedRegex(@"(?:^|,)bridge=(?<b>[^,]+)", RegexOptions.CultureInvariant)]
    private static partial Regex BridgeRegex();

    [GeneratedRegex(@"20(16|19|22|25)", RegexOptions.CultureInvariant)]
    private static partial Regex YearRegex();

    [GeneratedRegex(@"[^a-z0-9]+", RegexOptions.CultureInvariant)]
    private static partial Regex SlugRegex();

    [GeneratedRegex(@"_(?<l>[a-zA-Z]{2})-(?<r>[a-zA-Z]{2})(?:[_.]|$)", RegexOptions.CultureInvariant)]
    private static partial Regex LocaleRegex();

    [GeneratedRegex(@":iso/wilco-answer-[0-9]+\.iso$", RegexOptions.CultureInvariant)]
    private static partial Regex AnswerIsoRegex();

    [GeneratedRegex(@"^(?<l>[a-zA-Z]{2})(?:-(?<r>[a-zA-Z]{2}))?_win", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex MsdnLocaleRegex();

    [GeneratedRegex(@"(?:^|_)(?<n>English(?:International)?|French|German|Spanish|Italian|Dutch|Portuguese|Brazilian|Japanese|Korean|ChnSimp|ChnTrad|Russian|Polish|Swedish|Turkish|Czech|Hungarian)(?:_|\.|$)",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex LanguageNameRegex();

    [GeneratedRegex(@"^[A-Za-z0-9]{5}(-[A-Za-z0-9]{5}){4}\z", RegexOptions.CultureInvariant)]
    private static partial Regex ProductKeyRegex();
}
