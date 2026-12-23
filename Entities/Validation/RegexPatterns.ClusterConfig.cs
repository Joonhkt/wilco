using System.Text.RegularExpressions;

namespace Entities.Validation;

internal static partial class RegexPatterns
{
    /// <summary>Proxmox identifier ("pve-configid") of an HA group or rule, of a scheduled backup: leading letter, 2 to 40 characters.</summary>
    [GeneratedRegex("^[A-Za-z][A-Za-z0-9_-]{1,39}\\z")]
    internal static partial Regex ConfigId();

    /// <summary>HA resource: "vm:101" or "ct:200".</summary>
    [GeneratedRegex(@"^(?:vm|ct):[1-9][0-9]{2,8}\z")]
    internal static partial Regex HaSid();

    /// <summary>Days of a Proxmox calendar: "mon", "mon..fri", "sat,sun", "mon..wed,fri".</summary>
    [GeneratedRegex("^(?:mon|tue|wed|thu|fri|sat|sun)(?:\\.\\.(?:mon|tue|wed|thu|fri|sat|sun))?(?:,(?:mon|tue|wed|thu|fri|sat|sun)(?:\\.\\.(?:mon|tue|wed|thu|fri|sat|sun))?)*\\z")]
    internal static partial Regex CalendarWeekdays();

    /// <summary>A part of a Proxmox calendar (hour, minute, day…): "*", "5", "8..17", "*/15", "0/2", "1,15".</summary>
    [GeneratedRegex(@"^(?:\*|[0-9]{1,4}(?:\.\.[0-9]{1,4})?)(?:/[1-9][0-9]{0,3})?(?:,(?:\*|[0-9]{1,4}(?:\.\.[0-9]{1,4})?)(?:/[1-9][0-9]{0,3})?)*\z")]
    internal static partial Regex CalendarPart();

    /// <summary>MAC prefix of new cards (Proxmox "mac_prefix"): first byte even, 1 to 3 bytes.</summary>
    [GeneratedRegex("^[0-9a-f][02468ace](?::[0-9a-f]{2}){0,2}:?\\z", RegexOptions.IgnoreCase)]
    internal static partial Regex MacPrefix();

    /// <summary>"http_proxy" of datacenter.cfg: "http://hôte[:port][/…]" (or "http://***@hôte": the credential masked on reading, never typed), without space, comma or semicolon.</summary>
    [GeneratedRegex("^http://(?:\\*\\*\\*@)?[A-Za-z0-9.-]+(?::[0-9]{1,5})?(?:/[^\\s,;]*)?\\z")]
    internal static partial Regex HttpProxy();

    /// <summary>Word of a Proxmox property (scheduler "basic", "static"…): kept as is, without comma or equals sign.</summary>
    [GeneratedRegex("^[a-z][a-z0-9-]{0,31}\\z")]
    internal static partial Regex OptionWord();

    /// <summary>"color-map" of tag-style: "tag:FFFFFF[:000000]" separated by ";".</summary>
    [GeneratedRegex("^[A-Za-z0-9_+.-]+:[0-9A-Fa-f]{6}(?::[0-9A-Fa-f]{6})?(?:;[A-Za-z0-9_+.-]+:[0-9A-Fa-f]{6}(?::[0-9A-Fa-f]{6})?)*\\z")]
    internal static partial Regex TagColorMap();
}
