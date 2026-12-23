using System.Text.Json;
using System.Text.RegularExpressions;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     "Proxmox alerts" (Settings › Notifications, pure core): the native Proxmox alerts (isolated node, updates,
///     backups, replication) leave through the host relay (<c>sendmail</c> target) to a read address, instead of root@host. wilco sets
///     a target and an "all" rule, under its name, and nothing else; no wilco secret (SMTP account) is written into Proxmox. State read
///     from GET /cluster/notifications/endpoints/sendmail and /cluster/notifications/matchers.
/// </summary>
public static partial class ProxmoxAlertsRules
{
    /// <summary>Name of the target and the rule in Proxmox (fixed: it does not follow the displayed name of the tool).</summary>
    public const string Name = "wilco";

    /// <summary>All Proxmox severities: the rule lets everything through.</summary>
    public const string Severities = "info,notice,warning,error,unknown";

    /// <summary>Comment set in Proxmox, for whoever reads Datacenter › Notifications.</summary>
    public const string Comment = "Pose par wilco : alertes de Proxmox vers le mail de l'equipe";

    /// <summary>Invalid address (short message); null if it is valid.</summary>
    public static string? Address(string? value) =>
        string.IsNullOrWhiteSpace(value) || value.Trim().Length > 254 || !MailRegex().IsMatch(value.Trim()) ? Messages.ProxmoxAlerts_Address : null;

    /// <summary>Fields of the sendmail target: the name at creation only (it is in the address of a PUT), the address, the comment.</summary>
    public static IReadOnlyList<KeyValuePair<string, string?>> TargetForm(string address, bool create)
    {
        ArgumentNullException.ThrowIfNull(address);
        var form = new List<KeyValuePair<string, string?>>();
        if (create)
            form.Add(new("name", Name));
        form.Add(new("mailto", address.Trim()));
        form.Add(new("comment", Comment));
        if (!create)
            form.Add(new("delete", "disable"));
        return form;
    }

    /// <summary>Fields of the rule: all severities, to the wilco target only.</summary>
    public static IReadOnlyList<KeyValuePair<string, string?>> MatcherForm(bool create)
    {
        var form = new List<KeyValuePair<string, string?>>();
        if (create)
            form.Add(new("name", Name));
        form.Add(new("target", Name));
        form.Add(new("mode", "all"));
        form.Add(new("match-severity", Severities));
        form.Add(new("comment", Comment));
        if (!create)
            form.Add(new("delete", "disable"));
        return form;
    }

    /// <summary>The wilco target or rule exists in the list read (an object whose "name" is <see cref="Name" />).</summary>
    public static bool Exists(JsonElement list) => Find(list) is not null;

    /// <summary>
    ///     State read: active when the wilco target (not disabled) and its rule (not disabled, which targets it) exist; the address of the target
    ///     (first of "mailto"), even if the rule is missing.
    /// </summary>
    public static (bool Enabled, string? MailTo) State(JsonElement targets, JsonElement matchers)
    {
        var target = Find(targets);
        var matcher = Find(matchers);
        var mailTo = target is { } t && t.TryGetProperty("mailto", out var m)
            ? m.ValueKind switch
            {
                JsonValueKind.Array => m.EnumerateArray().Select(a => a.GetString()).FirstOrDefault(a => !string.IsNullOrWhiteSpace(a)),
                JsonValueKind.String => m.GetString()?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault(),
                _ => null
            }
            : null;
        var enabled = target is { } tt && !Disabled(tt) && matcher is { } mm && !Disabled(mm) && Targets(mm).Contains(Name, StringComparer.Ordinal);
        return (enabled, mailTo);
    }

    private static JsonElement? Find(JsonElement list) =>
        list.ValueKind != JsonValueKind.Array
            ? null
            : list.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.Object && e.TryGetProperty("name", out var n) && n.GetString() == Name)
                .Select(e => (JsonElement?)e).FirstOrDefault();

    private static bool Disabled(JsonElement item) =>
        item.TryGetProperty("disable", out var d) && (d.ValueKind == JsonValueKind.True || (d.ValueKind == JsonValueKind.Number && d.TryGetInt32(out var v) && v != 0)
                                                     || (d.ValueKind == JsonValueKind.String && d.GetString() is "1" or "true"));

    private static IEnumerable<string> Targets(JsonElement matcher) =>
        !matcher.TryGetProperty("target", out var t) ? []
        : t.ValueKind == JsonValueKind.Array ? t.EnumerateArray().Select(a => a.GetString() ?? "")
        : t.ValueKind == JsonValueKind.String ? (t.GetString() ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        : [];

    /// <summary>Offered address: the first of the recipients of the wilco mail setup; empty without mail configured.</summary>
    public static string DefaultAddress(IEnumerable<string>? itRecipients) =>
        (itRecipients ?? []).Select(r => r.Trim()).FirstOrDefault(r => Address(r) is null) ?? "";

    /// <summary>Audit text: the address and the outcome of the test, never a secret.</summary>
    public static string Describe(string address, bool? testSent, string? testError) =>
        testSent is null ? address.Trim()
        : testError is null ? $"{address.Trim()} ; {Messages.ProxmoxAlerts_TestSent}"
        : $"{address.Trim()} ; {string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.ProxmoxAlerts_TestFailed, testError)}";

    [GeneratedRegex(@"^[^@\s,;""<>]{1,64}@[A-Za-z0-9]([A-Za-z0-9.-]{0,251}[A-Za-z0-9])?\.[A-Za-z]{2,}$", RegexOptions.CultureInvariant)]
    private static partial Regex MailRegex();
}
