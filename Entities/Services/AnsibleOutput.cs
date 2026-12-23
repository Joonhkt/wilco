using System.Text.Json;

namespace Entities.Services;

/// <summary>
///     Pure core for reading the log of a Semaphore task (ansible-playbook output): a command output displayed by
///     <c>debug: var=out.stdout_lines</c> arrives as JSON strings (""acme-ipsec: #12, ESTABLISHED, …","), returned here as plain text; a
///     block framed by two markers ("BEGIN firewall-rules" … "END firewall-rules") is extracted as is.
/// </summary>
public static class AnsibleOutput
{
    /// <summary>
    ///     A log line as plain text: a JSON string from a list (quotes, trailing comma, escapes) is decoded; any
    ///     other line is returned as is, without leading and trailing spaces.
    /// </summary>
    public static string Clean(string? line)
    {
        var text = (line ?? "").Trim();
        if (text.Length < 2 || text[0] != '"')
            return text;
        var end = text.EndsWith("\",", StringComparison.Ordinal) ? text.Length - 2 : text.EndsWith('"') ? text.Length - 1 : -1;
        if (end <= 0)
            return text;
        var quoted = text[..(end + 1)];
        try
        {
            return (JsonSerializer.Deserialize<string>(quoted) ?? "").Trim();
        }
        catch (JsonException)
        {
            return text[1..end].Trim();
        }
    }

    /// <summary>All the lines as plain text (see <see cref="Clean" />).</summary>
    public static IReadOnlyList<string> CleanAll(IEnumerable<string> lines) => [.. lines.Select(Clean)];

    /// <summary>
    ///     Lines (plain text, empty ones included) between the start marker and the end marker, searched within the line regardless of
    ///     case; null if the start marker does not appear. Several blocks: the last one (the latest run wins).
    /// </summary>
    public static IReadOnlyList<string>? Between(IEnumerable<string> lines, string begin, string end)
    {
        List<string>? current = null;
        List<string>? last = null;
        foreach (var raw in lines)
        {
            if (raw.Contains(begin, StringComparison.OrdinalIgnoreCase))
            {
                current = [];
                continue;
            }

            if (current is null)
                continue;
            if (raw.Contains(end, StringComparison.OrdinalIgnoreCase))
            {
                last = current;
                current = null;
                continue;
            }

            current.Add(Clean(raw));
        }

        // Block without an end marker (truncated log): what was read.
        return last ?? current;
    }
}
