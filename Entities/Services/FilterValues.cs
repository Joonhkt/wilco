namespace Entities.Services;

/// <summary>
///     Values of a multiple choice filter of the API (job history, audit log). A filter is passed there in two ways, merged
///     here: the old single-value parameter (<c>action=Start</c>, still accepted) and its list (<c>actions=Start&amp;actions=Stop</c>).
/// </summary>
public static class FilterValues
{
    /// <summary>Values of a text filter: without surrounding spaces, without empty value or duplicate (exact comparison), in the order received.</summary>
    public static IReadOnlyList<string> Merge(string? single, IEnumerable<string?>? many)
    {
        var values = new List<string>();
        foreach (var value in (many ?? []).Prepend(single))
        {
            var trimmed = value?.Trim();
            if (!string.IsNullOrEmpty(trimmed) && !values.Contains(trimmed, StringComparer.Ordinal))
                values.Add(trimmed);
        }

        return values;
    }

    /// <summary>Values of a filter on an enumeration (job state…): without duplicate, in the order received.</summary>
    public static IReadOnlyList<T> Merge<T>(T? single, IEnumerable<T>? many) where T : struct =>
        (single is { } value ? (many ?? []).Prepend(value) : many ?? []).Distinct().ToList();
}
