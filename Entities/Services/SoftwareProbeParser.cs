using System.Globalization;

namespace Entities.Services;

/// <summary>System read in the VM (/etc/os-release, or Win32_OperatingSystem): identifier ("ubuntu", "windows"), version, full name.</summary>
public sealed record GuestOsRelease(string Id, string Version, string Pretty);

/// <summary>A version line read in the VM: the tool ("nginx", "php", "dotnet") and what it answered.</summary>
public sealed record ProbeVersion(string Tool, string Text);

/// <summary>An HTTP header returned by a site of the VM (Server, X-Powered-By, X-AspNet-Version), or its generator tag (Name = "generator").</summary>
public sealed record HttpExposure(int Port, string Name, string Value);

/// <summary>A site of a CMS read on disk: folder, version (WordPress: wp-includes/version.php).</summary>
public sealed record CmsSite(string Cms, string Path, string Version);

/// <summary>
///     An installed package: name, version; source package and its version (dpkg: base of the vulnerabilities of a Debian or Ubuntu distribution; rpm:
///     the .src.rpm), null if they are unknown.
/// </summary>
public sealed record InstalledPackage(string Name, string Version, string? Source = null, string? SourceVersion = null);

/// <summary>
///     What "listen" (script of the SSH key) reads of the software of a VM: system, running programs, versions, headers of the
///     sites, CMS, installed packages and the tool that holds them ("dpkg", "rpm", "windows"), running Windows services.
/// </summary>
public sealed record GuestSoftwareRead(
    GuestOsRelease? Os,
    IReadOnlySet<string> Processes,
    IReadOnlyList<ProbeVersion> Versions,
    IReadOnlyList<HttpExposure> Exposures,
    IReadOnlyList<CmsSite> Sites,
    string? Manager,
    IReadOnlyList<InstalledPackage> Packages,
    IReadOnlySet<string> Services)
{
    /// <summary>
    ///     Security context of the script in the VM (/proc/self/attr/current: "system_u:system_r:virt_qemu_ga_t:s0" when
    ///     SELinux confines the QEMU agent), null if it is not read.
    /// </summary>
    public string? Context { get; init; }

    /// <summary>
    ///     SELinux mode in the VM (/sys/fs/selinux/enforce: "1" = enforcing, "0" = permissive), null if it is not read:
    ///     in permissive mode the domain of the QEMU agent remains "virt_qemu_ga_t" but nothing is refused.
    /// </summary>
    public bool? Enforcing { get; init; }

    /// <summary>Error of the package tool ("rpm 1 error: …"), null without error.</summary>
    public string? PackageError { get; init; }

    /// <summary>Exact Windows build ("winver="), null if it is not read.</summary>
    public WindowsBuild? Windows { get; init; }

    /// <summary>Installed KBs (Get-HotFix: "KB5041160").</summary>
    public IReadOnlySet<string> HotFixes { get; init; } = new HashSet<string>();

    public static GuestSoftwareRead Empty { get; } = new(null, new HashSet<string>(), [], [], [], null, [], new HashSet<string>());
}

/// <summary>
///     Lines of "listen" about software: "os=id|version|name", "proc=program", "ver=tool answer",
///     "hdr=port Header: value", "gen=port content", "wp=folder version", "pkgs=tool", "pkg=name|version|source|source version"
///     (Windows: "svc=service"); "ctx=context", "pkgerr=tool code message", apk packages;
///     "winver=build|UBR|version|installation|edition|name|architecture", "kb=KB…" (Windows). An unreadable line is ignored;
///     none of these lines: earlier script, nothing read (null). Pure core, tested.
/// </summary>
public static class SoftwareProbeParser
{
    /// <summary>Retained headers: those that tell the engine and its version.</summary>
    private static readonly HashSet<string> _Headers = new(StringComparer.OrdinalIgnoreCase) { "Server", "X-Powered-By", "X-AspNet-Version", "X-AspNetMvc-Version" };

    private const int MaxValue = 200;

    public static GuestSoftwareRead? Parse(string? text)
    {
        GuestOsRelease? os = null;
        var processes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var services = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var versions = new List<ProbeVersion>();
        var exposures = new List<HttpExposure>();
        var sites = new List<CmsSite>();
        var packages = new List<InstalledPackage>();
        string? manager = null;
        string? context = null;
        bool? enforcing = null;
        string? packageError = null;
        WindowsBuild? windows = null;
        var hotFixes = new HashSet<string>(StringComparer.Ordinal);
        var seen = false;
        // These lines come from the VM: a character that the database refuses would lose the reading of all the others.
        foreach (var raw in TextRules.Storable(text ?? "").Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            var equal = line.IndexOf('=', StringComparison.Ordinal);
            if (equal <= 0)
                continue;
            var value = line[(equal + 1)..];
            switch (line[..equal])
            {
                case "os" when value.Split('|', 3) is [var id, var version, var pretty] && id.Trim().Length > 0:
                    os = new GuestOsRelease(id.Trim().Trim('"').ToLowerInvariant(), version.Trim().Trim('"'), Clip(pretty.Trim().Trim('"')));
                    seen = true;
                    break;
                case "proc" when value.Trim() is { Length: > 0 } name:
                    processes.Add(name);
                    seen = true;
                    break;
                case "svc" when value.Trim() is { Length: > 0 } service:
                    services.Add(service);
                    seen = true;
                    break;
                case "ver" when value.Split(' ', 2, StringSplitOptions.TrimEntries) is [var tool, var answer] && tool.Length > 0 && answer.Length > 0:
                    versions.Add(new ProbeVersion(tool.ToLowerInvariant(), Clip(answer)));
                    seen = true;
                    break;
                case "hdr" when Exposure(value) is { } exposure:
                    exposures.Add(exposure);
                    break;
                case "gen" when value.Split(' ', 2, StringSplitOptions.TrimEntries) is [var port, var content] && Port(port) is { } p && content.Length > 0:
                    exposures.Add(new HttpExposure(p, "generator", Clip(content)));
                    break;
                case "wp" when value.Split(' ', 2, StringSplitOptions.TrimEntries) is [var path, var wp] && path.StartsWith('/') && wp.Length > 0
                                                                                  && char.IsAsciiDigit(wp[0]):
                    sites.Add(new CmsSite("wordpress", path, wp));
                    break;
                case "pkgs" when value.Trim() is { Length: > 0 } tool:
                    manager = tool.ToLowerInvariant();
                    seen = true;
                    break;
                case "ctx" when value.Trim() is { Length: > 0 } ctx:
                    context = Clip(ctx);
                    break;
                case "enf" when value.Trim() is "0" or "1":
                    enforcing = value.Trim() == "1";
                    break;
                case "pkgerr" when value.Trim() is { Length: > 0 } error:
                    packageError = Clip(error);
                    seen = true;
                    break;
                case "winver" when MsrcRules.ParseBuild(value) is { } build:
                    windows = build;
                    seen = true;
                    break;
                case "kb" when MsrcRules.HotFix(value) is { } kb:
                    hotFixes.Add(kb);
                    break;
                case "pkg" when Package(value) is { } package:
                    packages.Add(package);
                    seen = true;
                    break;
            }
        }

        if (!seen)
            return null;
        return new GuestSoftwareRead(os, processes, versions, [.. exposures.Distinct()], [.. sites.DistinctBy(s => s.Path)], manager,
            [.. packages.DistinctBy(p => p.Name, StringComparer.Ordinal).OrderBy(p => p.Name, StringComparer.Ordinal)], services)
        {
            Context = context, Enforcing = enforcing, PackageError = packageError, Windows = windows, HotFixes = hotFixes
        };
    }

    /// <summary>"443 Server: nginx/1.18.0 (Ubuntu)": port, retained header, value.</summary>
    private static HttpExposure? Exposure(string value)
    {
        var parts = value.Split(' ', 2, StringSplitOptions.TrimEntries);
        if (parts.Length < 2 || Port(parts[0]) is not { } port)
            return null;
        var colon = parts[1].IndexOf(':', StringComparison.Ordinal);
        if (colon <= 0)
            return null;
        var name = parts[1][..colon].Trim();
        var header = parts[1][(colon + 1)..].Trim();
        return _Headers.Contains(name) && header.Length > 0 ? new HttpExposure(port, Canonical(name), Clip(header)) : null;
    }

    private static string Canonical(string header) => _Headers.First(h => string.Equals(h, header, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    ///     "name|version|source|source version" (dpkg), "name|epoch:version-release|.src.rpm file|" (rpm), "display name|version||"
    ///     (Windows), "name|version|origin|version" (apk). Empty or "(none)" source: that of the name; a .src.rpm gives its name
    ///     ("nginx-1.20.1-14.el9.src.rpm" → "nginx"). The GPG keys of the repository ("gpg-pubkey") are not packages.
    /// </summary>
    private static InstalledPackage? Package(string value)
    {
        var fields = value.Split('|');
        if (fields.Length < 2 || fields[0].Trim() is not { Length: > 0 } name || fields[1].Trim() is not { Length: > 0 } version || name == "gpg-pubkey")
            return null;
        var source = fields.Length > 2 && fields[2].Trim() is var s && s != "(none)" ? s : "";
        var sourceVersion = fields.Length > 3 ? fields[3].Trim() : "";
        if (source.EndsWith(".src.rpm", StringComparison.Ordinal))
        {
            source = SourceRpmName(source);
            sourceVersion = version;
        }

        return new InstalledPackage(Clip(name), Clip(version), source.Length > 0 ? Clip(source) : null, sourceVersion.Length > 0 ? Clip(sourceVersion) : null);
    }

    /// <summary>"openssl-3.0.7-27.el9.src.rpm" → "openssl": the name before the last two hyphens (version, release).</summary>
    public static string SourceRpmName(string file)
    {
        ArgumentNullException.ThrowIfNull(file);
        var stem = file.EndsWith(".src.rpm", StringComparison.Ordinal) ? file[..^8] : file;
        var release = stem.LastIndexOf('-');
        var version = release > 0 ? stem.LastIndexOf('-', release - 1) : -1;
        return version > 0 ? stem[..version] : stem;
    }

    private static int? Port(string text) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var port) && port is >= 1 and <= 65535 ? port : null;

    private static string Clip(string text) => TextRules.Cut(text, MaxValue);
}
