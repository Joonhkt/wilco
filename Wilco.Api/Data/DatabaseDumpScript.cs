using System.Globalization;
using System.Text.RegularExpressions;

namespace Wilco.Api.Data;

/// <summary>What the data script of a dump announces: the rows of a table, or the last value of a sequence.</summary>
internal abstract record DumpItem;

/// <summary>Rows of a table of the <c>public</c> schema that follow (<see cref="DatabaseDumpScript.NextRowAsync" />); null table: another schema.</summary>
internal sealed record DumpRows(string? Table, IReadOnlyList<string> Columns) : DumpItem;

internal sealed record DumpSequence(string Name, long Value, bool Called) : DumpItem;

/// <summary>
///     Reads the data script written by <c>pg_restore --data-only</c> as data: only the announcements of rows and of sequence values are
///     recognised, everything else in the file is ignored. No statement of the file is ever sent to the database.
/// </summary>
internal sealed partial class DatabaseDumpScript(TextReader script)
{
    private const string Encoding = "SET client_encoding = ";
    private const string EndOfRows = "\\.";

    private bool _InRows;

    /// <summary>Next announcement; the rows left unread of the previous table are skipped. Null: end of the script.</summary>
    public async Task<DumpItem?> NextAsync(CancellationToken ct)
    {
        while (await NextRowAsync(ct) is not null)
        {
            // Rows of a table the caller does not want.
        }

        while (await script.ReadLineAsync(ct) is { } line)
        {
            if (line.StartsWith(Encoding, StringComparison.Ordinal) && line != Encoding + "'UTF8';")
                throw new InvalidDataException(line);
            if (RowsPattern().Match(line) is { Success: true } rows)
            {
                _InRows = true;
                return new DumpRows(rows.Groups["table"] is { Success: true } table ? Unquote(table.Value) : null,
                    [.. rows.Groups["columns"].Value.Split(", ", StringSplitOptions.RemoveEmptyEntries).Select(Unquote)]);
            }

            if (SequencePattern().Match(line) is { Success: true } sequence
                && long.TryParse(sequence.Groups["value"].Value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value))
                return new DumpSequence(Unquote(sequence.Groups["name"].Value), value, sequence.Groups["called"].Value == "true");
        }

        return null;
    }

    /// <summary>Next row of the announced table, in the text format of <c>COPY</c>; null: no more rows.</summary>
    public async Task<string?> NextRowAsync(CancellationToken ct)
    {
        if (!_InRows)
            return null;
        var line = await script.ReadLineAsync(ct) ?? throw new EndOfStreamException();
        if (line != EndOfRows)
            return line;
        _InRows = false;
        return null;
    }

    private static string Unquote(string name) => name is ['"', .. var inside, '"'] ? inside.Replace("\"\"", "\"", StringComparison.Ordinal) : name;

    [GeneratedRegex("""^COPY (?:public\.(?<table>"(?:[^"]|"")+"|[^\s".]+) \((?<columns>.*)\)|.*) FROM stdin;$""", RegexOptions.CultureInvariant)]
    private static partial Regex RowsPattern();

    [GeneratedRegex("""^SELECT pg_catalog\.setval\('public\.(?<name>[^']+)', (?<value>-?\d+), (?<called>true|false)\);$""", RegexOptions.CultureInvariant)]
    private static partial Regex SequencePattern();
}
