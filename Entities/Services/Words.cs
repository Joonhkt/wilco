using System.Globalization;

namespace Entities.Services;

/// <summary>
///     Number agreement (no more "(s)"): "1 task", "3 tasks"; 0 and 1 singular in French, 0 plural
///     in English ("0 tasks").
/// </summary>
public static class Words
{
    /// <summary>The number and the agreed word: <paramref name="singular" /> for 1 (and 0 in French), <paramref name="plural" /> otherwise.</summary>
    public static string N(long count, string singular, string plural) =>
        $"{count.ToString(CultureInfo.CurrentCulture)} {Of(count, singular, plural)}";

    /// <summary>The word alone, agreed with the number.</summary>
    public static string Of(long count, string singular, string plural) =>
        Math.Abs(count) > 1 || (count == 0 && Entities.Localization.Text.IsEnglish) ? plural : singular;

    /// <summary>
    ///     Agreed pair of messages (resx <c>_One</c> / <c>_Many</c>, <c>Text.T</c>): the text chosen by <see cref="Of" />, formatted with
    ///     the number as {0} ("0 alerte", "3 alertes").
    /// </summary>
    public static string Format(long count, string oneFormat, string manyFormat) =>
        string.Format(CultureInfo.CurrentCulture, Of(count, oneFormat, manyFormat), count);

    /// <summary>"Label: value" with the colon of the language ("pve2 : RAM insuffisante", "pve2: not enough RAM").</summary>
    public static string Labeled(object? label, object? value) =>
        string.Format(CultureInfo.CurrentCulture, Entities.Resources.Messages.Words_Labeled, label, value);

    /// <summary>Separator of a list of reasons, with the spacing of the language: "a ; b", "a; b".</summary>
    public static string Semicolon => Entities.Resources.Messages.Words_Semicolon;

    /// <summary>
    ///     Detail of a failure in the audit log: the detail of the action then the reason, separated like a list of reasons ("a ; raison" in
    ///     French, "a; raison" in English); the reason alone without a detail.
    /// </summary>
    public static string Failure(string? details, string reason) => string.IsNullOrEmpty(details) ? reason : details + Semicolon + reason;

    /// <summary>Quotation marks glued to what they quote (non-breaking space): « never ends up alone at the end of a line.</summary>
    public static string TightQuotes(string text) =>
        text.Replace("« ", "«\u00A0", StringComparison.Ordinal).Replace(" »", "\u00A0»", StringComparison.Ordinal);

    /// <summary>Enumeration: "a and b", "a, b and c"; beyond <paramref name="max" /> names, "a, b, c and 2 others".</summary>
    public static string List(IReadOnlyList<string> names, int max = 3)
    {
        ArgumentNullException.ThrowIfNull(names);
        var limit = Math.Max(1, max);
        var and = $" {Entities.Resources.Messages.Words_And} ";
        if (names.Count > limit)
            return string.Join(", ", names.Take(limit)) + and + N(names.Count - limit, Entities.Resources.Messages.Words_Other, Entities.Resources.Messages.Words_Others);
        return names.Count <= 1 ? string.Concat(names) : string.Join(", ", names.SkipLast(1)) + and + names[^1];
    }
}
