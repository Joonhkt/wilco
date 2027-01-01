using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;

namespace Entities.Services;

/// <summary>
///     Error text that comes from Proxmox or PBS (refusal, end of a task, error output of a command): made short where it enters the
///     application, once, with its cause kept.
/// </summary>
public static partial class ErrorText
{
    /// <summary>Longest text of <see cref="Short" />, mark of the cut included.</summary>
    public const int MaxLength = 800;

    /// <summary>What stands for a removed part.</summary>
    public const string Cut = "[…]";

    /// <summary>A quoted block or form is a configuration from this many settings.</summary>
    private const int MinSettings = 5;

    /// <summary><see cref="Clean" />, then the middle removed from a text that is too long: the cause is at its start or at its end.</summary>
    [return: NotNullIfNotNull(nameof(text))]
    public static string? Short(string? text)
    {
        var clean = Clean(text);
        if (clean is null || clean.Length <= MaxLength)
            return clean;
        var half = (MaxLength - Cut.Length - 2) / 2;
        var end = clean.Length - half;
        if (char.IsLowSurrogate(clean[end]))
            end++;
        return $"{TextRules.Cut(clean, half)} {Cut} {clean[end..]}";
    }

    /// <summary>The text without the configuration of a VM or container, nor what <see cref="AiExplainRules.RedactSecrets" /> hides.</summary>
    [return: NotNullIfNotNull(nameof(text))]
    public static string? Clean(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return text;
        var result = TunnelCommandRegex().Replace(text, m => CommandNameRegex().Match(m.Value) is { Success: true } name ? name.Groups[1].Value : Cut);
        result = AiExplainRules.RedactSecrets(result);
        result = SettingLinesRegex().Replace(result, Cut);
        result = BlockRegex().Replace(result, m => SettingNameRegex().Count(m.Value) >= MinSettings ? $"{{{Cut}}}" : m.Value);
        return SettingOptionsRegex().Replace(result, Cut);
    }

    // Settings of a VM or container (qm.conf, pct.conf).
    private const string Setting =
        @"(?:acpi|affinity|agent|arch|args|audio\d|balloon|bios|boot|bootdisk|cdrom|cicustom|cipassword|citype|ciupgrade|ciuser|cmode|console|cores|cpu|cpulimit|cpuunits|description|digest|efidisk\d|features|hookscript|hostname|hostpci\d+|hotplug|hugepages|ide\d|ipconfig\d+|kvm|lock|machine|memory|meta|mp\d+|name|nameserver|net\d+|numa\d*|onboot|ostype|parallel\d|parent|protection|reboot|rng\d|rootfs|sata\d|scsi\d+|scsihw|searchdomain|serial\d|shares|smbios1|snaptime|sockets|ssh-public-keys|sshkeys|startup|swap|tablet|tags|template|timezone|tpmstate\d|tty|unprivileged|unused\d+|usb\d+|vcpus|vga|virtio\d+|vmgenid|vmstate|vmstatestorage|watchdog)";

    // Line break, real or written "\n" (JSON, possibly twice).
    private const string Break = @"(?:\r?\n|(?:\\+r)?\\+n)";
    private const string RestOfLine = @"(?:(?!\\+n)[^\r\n])*";

    // Command quoted by Proxmox with its content ("tunnel command '{"cmd":"config",…}' failed - cause").
    [GeneratedRegex(@"(?<=command ')\{.*?\}(?='(?:[\s:,]|\z))", RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex TunnelCommandRegex();

    [GeneratedRegex(@"\\*""cmd\\*""\s*:\s*\\*""([\w-]+)", RegexOptions.CultureInvariant)]
    private static partial Regex CommandNameRegex();

    // At least five settings, one per line; between them, notes, sections of snapshots and settings of another version. What follows the last one stays.
    [GeneratedRegex(@"(?:(?<![\w-])|(?<=\\n))(?:" + Setting + ":[ \t]" + RestOfLine + Break + "(?:(?!" + Setting + @":)(?:[a-z][\w-]*:[ \t]" + RestOfLine
                    + "|#" + RestOfLine + @"|\[[^\]\r\n]*\]|)" + Break + "){0,200}){4,}" + Setting + @":[ \t](?:(?!\\+n)[^\r\n""'}])*", RegexOptions.CultureInvariant)]
    private static partial Regex SettingLinesRegex();

    // JSON object or Perl dictionary, never the list of the refused fields.
    [GeneratedRegex(@"(?<!""errors"":\s*)\{[^{}]*\}", RegexOptions.CultureInvariant)]
    private static partial Regex BlockRegex();

    [GeneratedRegex(@"(?<![\w-])" + Setting + @"\\*[""']?\s*(?:=>|:)", RegexOptions.CultureInvariant)]
    private static partial Regex SettingNameRegex();

    // Options of a command ("qm create 100 --memory 2048 …") or fields of a form ("memory=2048&…").
    [GeneratedRegex("(?:(?<![\\w-])--?" + Setting + "[ \t=]+(?:'[^'\r\n]*'|\"[^\"\r\n]*\"|[^\\s'\"]+)[ \t]*){5,}|(?<![\\w-])(?:" + Setting + "=[^&\\s'\"]*&){4,}" + Setting + "=[^&\\s'\"]*",
        RegexOptions.CultureInvariant)]
    private static partial Regex SettingOptionsRegex();
}
