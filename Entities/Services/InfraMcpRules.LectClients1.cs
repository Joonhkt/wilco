using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     MCP tools "Reads: Customers, portal, registry and partners": the text of what the screens of the Customers space read. Same rendering
///     as <see cref="Describe" /> (one "key: value" line per fact, never JSON), with in addition the names that mean a token, an invitation
///     or the raw JSON of deployment rules: never written. The tracking of a Semaphore task is returned line by line (the last ones), a
///     password or token that a line would write is masked.
/// </summary>
public static partial class InfraMcpRules
{
    /// <summary>Text returned in place of a task output value that looks like a secret.</summary>
    public const string ClientMasked = "***";

    [GeneratedRegex("token|invit|rulesjson|connectionstring", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ClientHiddenNames();

    [GeneratedRegex(@"(?<name>(?:mot\s*de\s*passe|mdp|pass(?:e|word|wd)?|pwd|secret|token|api[_-]?key|private[_-]?key|credential)s?[""']?\s*[:=]\s*[""']?)[^\s""',;}]+",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ClientSecretValue();

    [GeneratedRegex(@"(?<scheme>[a-z][a-z0-9+.-]*://[^\s:/@]+:)[^\s@/]+@", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ClientUrlPassword();

    [GeneratedRegex(@"\b(?:Bearer|Basic)\s+[A-Za-z0-9._~+/=-]{8,}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ClientAuthHeader();

    /// <summary>A field with this name is never written in a response of the Customers space (secret, token, invitation, raw JSON).</summary>
    public static bool IsHiddenClientField(string name) => SecretName().IsMatch(name) || ClientHiddenNames().IsMatch(name);

    /// <summary>Text of a response of the Customers space (page, checks, alerts, registry…): <see cref="Describe" /> without the hidden names.</summary>
    public static string ClientsText(object? value, int limit) => Describe(value, limit, hidden: ClientHiddenNames());

    /// <summary>
    ///     A customer's task: its facts, what it asked for (secrets are already masked by the service), then the last lines of its tracking
    ///     (at most <paramref name="limit" />), a password or token written in a line masked.
    /// </summary>
    public static string ClientRunText(ClientRunDetailDto detail, int limit)
    {
        ArgumentNullException.ThrowIfNull(detail);
        var text = new StringBuilder(ClientsText(detail.Run, limit));
        if (!string.IsNullOrWhiteSpace(detail.Error))
            text.AppendLine().Append(Words.Labeled(DescribeLabel(nameof(detail.Error)), MaskClientOutput(detail.Error)));
        if (detail.Output.Count == 0)
            return text.ToString();
        var shown = detail.Output.Skip(Math.Max(0, detail.Output.Count - limit)).ToList();
        text.AppendLine().Append(Words.Labeled($"{DescribeLabel(nameof(detail.Output))} ({detail.Output.Count})", ""));
        if (detail.Output.Count > shown.Count)
            text.AppendLine().Append(string.Format(CultureInfo.CurrentCulture, Messages.Mcp_List_More, detail.Output.Count - shown.Count));
        foreach (var line in shown)
            text.AppendLine().Append("- ").Append(DisplayFormat.DateTime(line.Time)).Append(' ').Append(MaskClientOutput(line.Output.TrimEnd()));
        return text.ToString();
    }

    /// <summary>A tracking line without what looks like a secret: "mot de passe : x", "token=x", "https://u:x@hôte", "Bearer x".</summary>
    public static string MaskClientOutput(string? line)
    {
        if (string.IsNullOrEmpty(line))
            return "";
        var masked = ClientSecretValue().Replace(line, m => m.Groups["name"].Value + ClientMasked);
        masked = ClientUrlPassword().Replace(masked, m => m.Groups["scheme"].Value + ClientMasked + "@");
        return ClientAuthHeader().Replace(masked, ClientMasked);
    }

    /// <summary>
    ///     Values of an operation's parameters typed as "name=value" text (one per array entry); an unreadable entry is returned in
    ///     <paramref name="problem" /> by its number (never by its text: a value is never repeated).
    /// </summary>
    public static IReadOnlyDictionary<string, string?> ParseClientValues(IEnumerable<string>? entries, out string? problem)
    {
        problem = null;
        var values = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var number = 0;
        foreach (var entry in entries ?? [])
        {
            number++;
            var at = entry.IndexOf('=', StringComparison.Ordinal);
            if (at <= 0)
            {
                // The entry number only: a value without a name could be a secret.
                problem = string.Format(CultureInfo.CurrentCulture, Messages.Mcp_Lect_ClientValueFormat, number);
                return new Dictionary<string, string?>();
            }

            values[entry[..at].Trim()] = entry[(at + 1)..];
        }

        return values;
    }
}
