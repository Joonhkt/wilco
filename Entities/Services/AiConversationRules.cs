using Entities.Models;

namespace Entities.Services;

/// <summary>An alert cause in the Conversations tab: the most recent of its conversations, and all those it groups.</summary>
public sealed record ConversationGroup(AiConversationSummaryDto Latest, IReadOnlyList<long> Ids)
{
    /// <summary>Number of conversations merged (1: only one).</summary>
    public int Count => Ids.Count;
}

/// <summary>"Conversations" tab of the Tasks page (pure core, tested): one row per cause, not one per repeated "Explain".</summary>
public static class AiConversationRules
{
    /// <summary>
    ///     Conversations with the same subject, same kind, same object and same datacenter merged into one ("Storage full" asked three times: one
    ///     row, "× 3"); the most recent one gives the row, most recent first.
    /// </summary>
    public static IReadOnlyList<ConversationGroup> ByCause(IEnumerable<AiConversationSummaryDto> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        return [.. rows
            .GroupBy(r => (Key(r.Subject), Key(r.Kind), Key(r.TargetName), Key(r.DatacenterName)))
            .Select(g => g.OrderByDescending(r => r.CreatedAt).ToList())
            .Select(sorted => new ConversationGroup(sorted[0], [.. sorted.Select(r => r.Id)]))
            .OrderByDescending(g => g.Latest.CreatedAt)];
    }

    private static string Key(string? value) => (value ?? "").Trim().ToLowerInvariant();
}
