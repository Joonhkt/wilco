using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     Values of a Helper-Scripts script launch, already checked by the API: script (ct/&lt;Script&gt;.sh), container number and host name,
///     vCPU, RAM in MB, disk in GB, storages of the container and of the template, bridge (VNet), "ip/length" address, gateway, maximum
///     duration.
/// </summary>
public sealed record HelperScriptLaunch(
    string Script,
    int VmId,
    string Hostname,
    int Cores,
    int MemoryMb,
    int DiskGb,
    string Storage,
    string TemplateStorage,
    string Bridge,
    string Address,
    string Gateway,
    int MaxMinutes);

/// <summary>A catalog page read: LXC scripts retained and number of pages announced.</summary>
public sealed record HelperScriptPage(IReadOnlyList<HelperScriptDto> Scripts, int TotalPages);

/// <summary>
///     Helper-Scripts (pure core, tested): reading of the community-scripts catalog (PocketBase "items" format, or array), suggested
///     values, search, argument of the "helper-lxc" command of the SSH key (checked here then by the node script) and version of the
///     launched script read from its output.
/// </summary>
public static partial class HelperScriptRules
{
    /// <summary>Scripts requested per page from the catalog.</summary>
    public const int PageSize = 200;

    /// <summary>Usage shown on a card: start of the description, in characters.</summary>
    public const int UsageMaxLength = 60;

    /// <summary>Maximum duration of a script, in minutes: bound of the node script (the setting cannot go beyond).</summary>
    public const int MaxMinutesLimit = 240;

    /// <summary>Output line giving the version of the launched script (short SHA-256 fingerprint of the file of the day).</summary>
    public const string VersionAnswer = "script-sha=";

    /// <summary>Address the node takes the script from (fixed in the node script, never sent by the application).</summary>
    public const string ScriptBase = "https://raw.githubusercontent.com/community-scripts/ProxmoxVE/main/ct/";

    /// <summary>
    ///     A catalog page: PocketBase object ("items", "totalPages") or array of scripts. Only container scripts (type "lxc" or "ct") that are
    ///     not deleted, disabled or in development, with a safe file name; unreadable: none.
    /// </summary>
    public static HelperScriptPage ParsePage(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("data", out var data))
                root = data;
            var (items, pages) = root.ValueKind switch
            {
                JsonValueKind.Array => (root, 1),
                JsonValueKind.Object when root.TryGetProperty("items", out var list) && list.ValueKind == JsonValueKind.Array =>
                    (list, root.TryGetProperty("totalPages", out var total) && total.ValueKind == JsonValueKind.Number && total.TryGetInt32(out var count)
                        ? Math.Max(1, count)
                        : 1),
                _ => (default, 0)
            };
            return items.ValueKind != JsonValueKind.Array
                ? new HelperScriptPage([], 0)
                : new HelperScriptPage([.. items.EnumerateArray().Select(Parse).OfType<HelperScriptDto>()], pages);
        }
        catch (JsonException)
        {
            return new HelperScriptPage([], 0);
        }
    }

    /// <summary>Complete catalog: pages merged, one script per file name, sorted by name.</summary>
    public static IReadOnlyList<HelperScriptDto> Merge(IEnumerable<HelperScriptDto> scripts) =>
    [
        .. scripts.GroupBy(s => s.Script, StringComparer.Ordinal).Select(g => g.First())
            .OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase)
    ];

    /// <summary>Address of a page: the configured source, then page, page size, type and expanded categories (PocketBase).</summary>
    /// <summary>Valid catalog address: full https, host allowed by the outbound address guard (no loopback, link-local or cloud metadata).</summary>
    public static bool IsCatalogUrl(string? text) =>
        Uri.TryCreate((text ?? "").Trim(), UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps && uri.Host.Length > 0 && !OutboundAddressRules.IsForbiddenHost(uri.Host);

    public static string PageUrl(string source, int page)
    {
        ArgumentNullException.ThrowIfNull(source);
        var separator = source.Contains('?', StringComparison.Ordinal) ? '&' : '?';
        return string.Create(CultureInfo.InvariantCulture, $"{source.Trim()}{separator}page={page}&perPage={PageSize}&expand=type,categories");
    }

    /// <summary>Scripts whose name, file, usage or category contains each of the searched words (case-insensitive).</summary>
    public static IReadOnlyList<HelperScriptDto> Search(IReadOnlyList<HelperScriptDto> scripts, string? query)
    {
        ArgumentNullException.ThrowIfNull(scripts);
        var words = (query ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return words.Length == 0
            ? scripts
            : [.. scripts.Where(s => words.All(w => $"{s.Name} {s.Script} {s.Usage} {s.Category}".Contains(w, StringComparison.CurrentCultureIgnoreCase)))];
    }

    /// <summary>Usage: first sentence of the description, cut on a word at <see cref="UsageMaxLength" /> characters, without an ellipsis.</summary>
    public static string Usage(string? description)
    {
        var text = TextRules.Spaces().Replace(description ?? "", " ").Trim();
        var end = text.IndexOf(". ", StringComparison.Ordinal);
        if (end > 0)
            text = text[..end];
        text = text.TrimEnd('.');
        if (text.Length <= UsageMaxLength)
            return text;
        var cut = text.LastIndexOf(' ', UsageMaxLength);
        return text[..(cut > 0 ? cut : UsageMaxLength)].TrimEnd(',', ';', ':', ' ');
    }

    /// <summary>
    ///     Values suggested in the window: those of the script, brought to the rules of a New LXC (at least 1 vCPU, RAM rounded up to a
    ///     multiple of 512 MB, disk of at least <see cref="NewLxcRules.MinRootGb" /> GB).
    /// </summary>
    public static (int Cores, int MemoryMb, int DiskGb) Defaults(HelperScriptDto script)
    {
        ArgumentNullException.ThrowIfNull(script);
        var step = NewLxcRules.MemoryStepMb;
        return (Math.Max(1, script.Cores), Math.Max(step, (script.MemoryMb + step - 1) / step * step), Math.Max(NewLxcRules.MinRootGb, script.DiskGb));
    }

    /// <summary>Name suggested for the container: that of the script in lowercase, each run of other characters turned into a dash ("uptime-kuma").</summary>
    public static string Hostname(HelperScriptDto script)
    {
        ArgumentNullException.ThrowIfNull(script);
        var name = NotHostname().Replace(script.Name.ToLowerInvariant(), "-").Trim('-');
        if (name.Length > 63)
            name = name[..63].TrimEnd('-');
        return name.Length > 0 ? name : script.Script;
    }

    /// <summary>Values of the script on a card: "1 vCPU · 512 Mo · 2 Go" (RAM written as in the window: <see cref="NewLxcRules.MemoryText" />).</summary>
    public static string ResourcesText(int cores, int memoryMb, int diskGb)
    {
        var culture = CultureInfo.CurrentCulture;
        return $"{cores.ToString(culture)} vCPU · {NewLxcRules.MemoryText(memoryMb)} · {diskGb.ToString(culture)} {Localization.Text.T("Go")}";
    }

    /// <summary>
    ///     Catalog category in one or two French words ("Monitoring &amp; Analytics" → "supervision"): the first known one among the categories
    ///     of the script; unknown or absent: "divers".
    /// </summary>
    public static string Category(IEnumerable<string?> names)
    {
        ArgumentNullException.ThrowIfNull(names);
        return Localization.Text.T(names.Select(n => _Categories.GetValueOrDefault(TextRules.Spaces().Replace(n ?? "", " ").Trim())).FirstOrDefault(c => c is not null) ?? "divers");
    }

    /// <summary>community-scripts categories (script_categories) and their short label.</summary>
    private static readonly Dictionary<string, string> _Categories = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Host Management"] = "gestion de l'hôte", ["Operating Systems & Appliances"] = "système", ["Containers & Docker"] = "conteneurs",
        ["Network & Firewall"] = "réseau", ["Remote Access & VPN"] = "accès distant", ["Adblock & DNS"] = "DNS",
        ["Authentication & Security"] = "sécurité", ["Backup & Recovery"] = "sauvegarde", ["Databases"] = "base de données",
        ["Monitoring & Analytics"] = "supervision", ["Dashboards & Frontends"] = "tableaux de bord", ["Files & Downloads"] = "fichiers",
        ["Documents & Notes"] = "documents", ["Productivity & Workflows"] = "productivité", ["Communication & Community"] = "communication",
        ["Messaging & Queues"] = "messagerie", ["Media & Streaming"] = "médias", ["*Arr Suite"] = "médias", ["NVR & Cameras"] = "caméras",
        ["IoT & Smart Home"] = "domotique", ["ZigBee, Z-Wave & Matter"] = "domotique", ["Automation & Scheduling"] = "automatisation",
        ["AI / Coding & Dev-Tools"] = "développement", ["Webservers & Proxies"] = "serveur web", ["Finance & Budgeting"] = "finances",
        ["Gaming & Leisure"] = "jeux", ["Business & ERP"] = "gestion", ["Miscellaneous"] = "divers"
    };

    /// <summary>
    ///     Argument of "helper-lxc": "script:n°:nom:vcpu:ram:disque:stockage:stockage-modèle:pont:ip/longueur:passerelle:minutes"; null if a
    ///     value would fall outside what the node script accepts (nothing is sent then). The script runs the same checks again.
    /// </summary>
    public static string? Argument(HelperScriptLaunch launch)
    {
        ArgumentNullException.ThrowIfNull(launch);
        var argument = string.Create(CultureInfo.InvariantCulture,
            $"{launch.Script}:{launch.VmId}:{launch.Hostname}:{launch.Cores}:{launch.MemoryMb}:{launch.DiskGb}:{launch.Storage}:{launch.TemplateStorage}:{launch.Bridge}:{launch.Address}:{launch.Gateway}:{launch.MaxMinutes}");
        return ArgumentRegex().IsMatch(argument)
               && launch.VmId is >= 100 and <= 999_999_999 && launch.Cores is >= 1 and <= 512 && launch.MemoryMb >= 128 && launch.DiskGb >= 1
               && launch.MaxMinutes is >= 1 and <= MaxMinutesLimit
               && NodeSshRules.IsRouteTarget(launch.Address.Split('/')[0]) && NodeSshRules.IsRouteTarget(launch.Gateway)
               && int.Parse(launch.Address.Split('/')[1], CultureInfo.InvariantCulture) is >= 1 and <= 32
            ? argument
            : null;
    }

    /// <summary>On a bridge of the node: the node script takes neither DHCP nor a VLAN, so a fixed address and its gateway are required; null: given.</summary>
    public static string? BridgeRefusal(string? ip, string? gateway) =>
        string.IsNullOrWhiteSpace(ip) || ip.Trim() == "dhcp" || string.IsNullOrWhiteSpace(gateway) ? Messages.HelperScript_Bridge : null;

    /// <summary>Version of the launched script (short fingerprint of the file of the day) from its output, or null if it is not there.</summary>
    public static string? Version(string? output) =>
        (output ?? "").Split('\n', StringSplitOptions.TrimEntries).FirstOrDefault(l => l.StartsWith(VersionAnswer, StringComparison.Ordinal)) is { } line
        && VersionRegex().IsMatch(line[VersionAnswer.Length..])
            ? line[VersionAnswer.Length..]
            : null;

    /// <summary>Next catalog reading: today at the configured time (local time) if it has not passed, otherwise tomorrow.</summary>
    public static DateTimeOffset NextRun(DateTimeOffset now, int hour, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(zone);
        var local = TimeZoneInfo.ConvertTime(now, zone);
        var at = new DateTime(local.Year, local.Month, local.Day, Math.Clamp(hour, 0, 23), 0, 0, DateTimeKind.Unspecified);
        if (at <= local.DateTime)
            at = at.AddDays(1);
        return new DateTimeOffset(at, zone.GetUtcOffset(at));
    }

    /// <summary>A script of the catalog, or null if it is not a usable container.</summary>
    private static HelperScriptDto? Parse(JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object || Flag(item, "is_deleted") || Flag(item, "is_disabled") || Flag(item, "is_dev") || Flag(item, "disable"))
            return null;
        var type = JsonRead.Str(item, "type");
        if (item.TryGetProperty("expand", out var expand) && expand.ValueKind == JsonValueKind.Object && expand.TryGetProperty("type", out var expanded))
            type = JsonRead.Str(expanded, "type");
        if (type is not ("lxc" or "ct"))
            return null;
        var slug = JsonRead.Str(item, "slug") ?? "";
        var method = item.TryGetProperty("install_methods", out var methods) && methods.ValueKind == JsonValueKind.Array
            ? methods.EnumerateArray().FirstOrDefault(m => JsonRead.Str(m, "type") is null or "default")
            : default;
        // Old format: "ct/uptimekuma.sh"; otherwise the file is named after the script.
        var script = JsonRead.Str(method, "script") is { } path && ScriptPathRegex().Match(path) is { Success: true } match ? match.Groups[1].Value : slug;
        if (!ScriptRegex().IsMatch(script))
            return null;
        var resources = method.ValueKind == JsonValueKind.Object && method.TryGetProperty("resources", out var r) ? r : default;
        var os = string.Join(' ', new[] { JsonRead.Str(resources, "os"), JsonRead.Str(resources, "version") }.OfType<string>()).Trim();
        var updated = JsonRead.Str(item, "script_updated") ?? JsonRead.Str(item, "date_created");
        IEnumerable<string?> categories = expand.ValueKind == JsonValueKind.Object && expand.TryGetProperty("categories", out var list) && list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray().Select(c => JsonRead.Str(c, "name"))
            : [];
        return new HelperScriptDto
        {
            Slug = slug.Length > 0 ? slug : script, Script = script, Name = JsonRead.Str(item, "name") is { Length: > 0 } name ? name : script,
            Usage = Usage(JsonRead.Str(item, "description")), Category = Category(categories), Cores = Number(resources, "cpu") ?? 1, MemoryMb = Number(resources, "ram") ?? 1024,
            DiskGb = Number(resources, "hdd") ?? 4, Os = os.Length > 0 ? os : null,
            Updated = updated is { Length: >= 10 } ? updated[..10] : null
        };
    }

    private static bool Flag(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && (value.ValueKind == JsonValueKind.True || (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var n) && n != 0));

    private static int? Number(JsonElement item, string name)
    {
        if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty(name, out var value))
            return null;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number) && number > 0)
            return (int)Math.Ceiling(number);
        return value.ValueKind == JsonValueKind.String && int.TryParse(value.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) && parsed > 0
            ? parsed
            : null;
    }

    /// <summary>File name of a script: lowercase letters, digits, dashes (check repeated by the node script).</summary>
    [GeneratedRegex("^[a-z0-9][a-z0-9-]{0,62}\\z", RegexOptions.CultureInvariant)]
    private static partial Regex ScriptRegex();

    [GeneratedRegex(@"^ct/([a-z0-9][a-z0-9-]{0,62})\.sh\z", RegexOptions.CultureInvariant)]
    private static partial Regex ScriptPathRegex();

    [GeneratedRegex("^[0-9a-f]{12,64}$", RegexOptions.CultureInvariant)]
    private static partial Regex VersionRegex();

    [GeneratedRegex("[^a-z0-9]+", RegexOptions.CultureInvariant)]
    private static partial Regex NotHostname();

    /// <summary>Argument of "helper-lxc", as checked by the node script.</summary>
    [GeneratedRegex(@"^[a-z0-9][a-z0-9-]{0,62}:[1-9][0-9]{2,8}:[A-Za-z0-9][A-Za-z0-9.-]{0,62}:[1-9][0-9]{0,2}:[1-9][0-9]{2,6}:[1-9][0-9]{0,4}:[A-Za-z][A-Za-z0-9_.-]{0,62}:[A-Za-z][A-Za-z0-9_.-]{0,62}:[A-Za-z0-9][A-Za-z0-9_.-]{0,14}:[0-9.]{7,15}/[0-9]{1,2}:[0-9.]{7,15}:[1-9][0-9]{0,2}\z",
        RegexOptions.CultureInvariant)]
    private static partial Regex ArgumentRegex();
}
