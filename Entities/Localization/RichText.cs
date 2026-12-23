using System.Net;
using System.Text.RegularExpressions;

namespace Entities.Localization;

/// <summary>
///     Sentence translated as a whole with its bold words: "Pour **{0} de plus** : {1}" rather than three pieces, since word order
///     changes from one language to another. The text (values included) is escaped, then "**…**" becomes &lt;strong&gt;.
/// </summary>
public static partial class RichText
{
    public static string Html(string text) =>
        Bold().Replace(WebUtility.HtmlEncode(text ?? ""), "<strong>$1</strong>");

    [GeneratedRegex(@"\*\*(.+?)\*\*")]
    private static partial Regex Bold();
}
