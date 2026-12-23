using System.Globalization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     MCP tools "Writes: settings and common": notification rule merged with the current rule, sending systems and probes to migrate
///     written as text, preview of "Empty the bin". Nothing is written here: the tools call the services of the screen.
/// </summary>
public static partial class InfraMcpRules
{
    /// <summary>Rule to save: the current one, and on top what is given; <paramref name="defaultThreshold" /> restores the default threshold.</summary>
    public static NotificationRuleDto MergeNotificationRule(NotificationRuleDto current, bool? health, bool? report, bool? immediate,
        IReadOnlyList<IntegrationType>? systems, IReadOnlyList<string>? webhooks, int? threshold, bool defaultThreshold)
    {
        ArgumentNullException.ThrowIfNull(current);
        return current with
        {
            Health = health ?? current.Health,
            Report = report ?? current.Report,
            Immediate = immediate ?? current.Immediate,
            Systems = systems ?? current.Systems,
            Webhooks = webhooks ?? current.Webhooks,
            Threshold = defaultThreshold ? null : threshold ?? current.Threshold
        };
    }

    /// <summary>Sending systems written as text ("Smtp", "Teams", "Odoo"); null and the readable refusal if one is not one of them.</summary>
    public static (IReadOnlyList<IntegrationType>? Systems, string? Error) NotificationSystems(IEnumerable<string>? names)
    {
        var allowed = new[] { IntegrationType.Smtp, IntegrationType.Teams, IntegrationType.Odoo };
        var list = new List<IntegrationType>();
        foreach (var raw in names ?? [])
        {
            var text = (raw ?? "").Trim();
            if (text.Length == 0)
                continue;
            var found = allowed.Cast<IntegrationType?>().FirstOrDefault(a => string.Equals(a.ToString(), text, StringComparison.OrdinalIgnoreCase));
            if (found is not { } system)
                return (null, string.Format(C, Messages.Mcp_EcrReglages_SystemInvalid, text, string.Join(", ", allowed)));
            if (!list.Contains(system))
                list.Add(system);
        }

        return (list, null);
    }

    /// <summary>Uptime Kuma probes to write into Gatus, written "12:acme" (probe number, customer code); null and the readable refusal if a line is unreadable.</summary>
    public static (IReadOnlyList<ProbeMigrationChoice>? Items, string? Error) ProbeMigrationItems(IEnumerable<string>? lines)
    {
        var list = new List<ProbeMigrationChoice>();
        foreach (var raw in lines ?? [])
        {
            var text = (raw ?? "").Trim();
            var colon = text.IndexOf(':', StringComparison.Ordinal);
            if (colon <= 0 || colon == text.Length - 1 || !int.TryParse(text[..colon].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var monitor))
                return (null, string.Format(C, Messages.Mcp_EcrReglages_MigrationInvalid, text));
            list.Add(new ProbeMigrationChoice(monitor, text[(colon + 1)..].Trim()));
        }

        return (list, null);
    }

    /// <summary>Preview identifier of "Empty the bin": derived from the items the person sees, it changes as soon as an item is added, restored or erased.</summary>
    public static string TrashPreviewId(IEnumerable<TrashItemDto> items) =>
        McpPreviewRules.Id("empty_trash", "", items.Select(i => i.Id.ToString(CultureInfo.InvariantCulture)), null, false);

    /// <summary>Preview of "Empty the bin": what would be erased for good, and the identifier to give back to do it.</summary>
    public static string TrashPreview(IReadOnlyList<TrashItemDto> items, int limit)
    {
        ArgumentNullException.ThrowIfNull(items);
        return string.Format(C, Messages.Mcp_EcrReglages_TrashPreview, items.Count, TrashPreviewId(items)) + Environment.NewLine + Lines(items, i => Inline(i, 0), limit);
    }
}
