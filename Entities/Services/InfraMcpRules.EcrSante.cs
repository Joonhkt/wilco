using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     MCP tools "Writes: Health, reports": reading of the report email layout given as JSON (that of the API) and text of its preview
///     (subject, then the body without tags), never raw HTML. Nothing is written here: the tools call the services of the screen.
/// </summary>
public static partial class InfraMcpRules
{
    private static readonly JsonSerializerOptions _LayoutJson = new(JsonSerializerDefaults.Web)
    {
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
    };

    [GeneratedRegex("<(script|style|head)[^>]*>.*?</\\1\\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex HiddenHtml();

    [GeneratedRegex("<\\s*(br|/p|/div|/tr|/h[1-6]|/li|/table)\\b[^>]*>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex HtmlBreak();

    [GeneratedRegex("<[^>]*>", RegexOptions.CultureInvariant)]
    private static partial Regex HtmlTag();

    [GeneratedRegex("[ \\t\\u00A0]+", RegexOptions.CultureInvariant)]
    private static partial Regex Blanks();

    /// <summary>Report email layout written as JSON (blocks and keywords, like the body of PUT /api/report-mail); null and the readable refusal otherwise.</summary>
    public static (ReportLayoutDto? Layout, string? Error) ReportLayout(string? json)
    {
        try
        {
            return JsonSerializer.Deserialize<ReportLayoutDto>(json ?? "", _LayoutJson) is { } layout
                ? (layout, null)
                : (null, string.Format(C, Messages.Mcp_EcrSante_LayoutInvalid, "null"));
        }
        catch (JsonException ex)
        {
            return (null, string.Format(C, Messages.Mcp_EcrSante_LayoutInvalid, ex.Message));
        }
    }

    /// <summary>Preview of the report email: the subject, then the body as text (tags removed, one line per paragraph), cut at the line limit.</summary>
    public static string ReportPreview(ReportPreviewDto preview, int limit)
    {
        ArgumentNullException.ThrowIfNull(preview);
        var text = HtmlBreak().Replace(HiddenHtml().Replace(preview.Html, ""), "\n");
        var lines = WebUtility.HtmlDecode(HtmlTag().Replace(text, " "))
            .Split('\n')
            .Select(l => Blanks().Replace(l, " ").Trim())
            .Where(l => l.Length > 0)
            .ToList();
        return Words.Labeled(Messages.Mcp_EcrSante_Subject, preview.Subject) + Environment.NewLine + Lines(lines, l => l, limit);
    }
}
