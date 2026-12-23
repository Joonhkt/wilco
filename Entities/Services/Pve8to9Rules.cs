using System.Globalization;
using System.Text.RegularExpressions;
using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Output of "pve8to9 --full" (Proxmox checks before the 8 → 9 upgrade) read as PASS / WARN / FAIL lines: section
///     ("= CHECKING … ="), indented continuation lines joined to the previous one, colors removed, summary numbers (TOTAL, PASSED, SKIPPED,
///     WARNINGS, FAILURES); without a summary, counted on the lines. The raw text is kept too. Pure: nothing is read here.
/// </summary>
public static partial class Pve8to9Rules
{
    /// <summary>Maximum raw text lines kept.</summary>
    public const int RawMax = 400;

    public static Pve8to9ReportDto Parse(string node, IEnumerable<string> output)
    {
        ArgumentNullException.ThrowIfNull(output);
        var raw = output.Select(l => AnsiRegex().Replace(l, "").TrimEnd()).ToList();
        var lines = new List<Pve8to9LineDto>();
        var summary = new Dictionary<string, int>(StringComparer.Ordinal);
        string? section = null;
        var inSummary = false;
        foreach (var line in raw)
        {
            if (SectionRegex().Match(line) is { Success: true } header)
            {
                section = header.Groups[1].Value.Trim();
                inSummary = section.Equals("SUMMARY", StringComparison.OrdinalIgnoreCase);
                continue;
            }

            if (inSummary && SummaryRegex().Match(line) is { Success: true } count)
            {
                summary[count.Groups[1].Value.ToUpperInvariant()] = int.Parse(count.Groups[2].Value, CultureInfo.InvariantCulture);
                continue;
            }

            if (StatusRegex().Match(line) is { Success: true } status && Status(status.Groups[1].Value) is { } s)
            {
                lines.Add(new Pve8to9LineDto { Status = s, Text = status.Groups[2].Value.Trim(), Section = section });
                continue;
            }

            // Indented continuation of a message (VM list, advice): joined to the line before.
            if (line.Length > 0 && char.IsWhiteSpace(line[0]) && lines.Count > 0 && !inSummary)
                lines[^1] = lines[^1] with { Text = $"{lines[^1].Text} {line.Trim()}" };
        }

        return new Pve8to9ReportDto
        {
            Node = node, Lines = lines,
            Passed = summary.GetValueOrDefault("PASSED", lines.Count(l => l.Status == Pve8to9Status.Pass)),
            Warnings = summary.GetValueOrDefault("WARNINGS", lines.Count(l => l.Status == Pve8to9Status.Warn)),
            Failures = summary.GetValueOrDefault("FAILURES", lines.Count(l => l.Status == Pve8to9Status.Fail)),
            Skipped = summary.GetValueOrDefault("SKIPPED", lines.Count(l => l.Status == Pve8to9Status.Skip)),
            Raw = raw.Count <= RawMax ? raw : [.. raw.Take(RawMax)]
        };
    }

    /// <summary>
    ///     The result allows launching: read without error, at least one line, no FAIL (line or summary). A WARN does not block (shown).
    /// </summary>
    public static bool Passes(Pve8to9ReportDto? report) =>
        report is { Error: null } && report.Lines.Count > 0 && report.Failures == 0 && report.Lines.All(l => l.Status != Pve8to9Status.Fail);

    private static Pve8to9Status? Status(string word) => word.ToUpperInvariant() switch
    {
        "PASS" => Pve8to9Status.Pass,
        "INFO" => Pve8to9Status.Info,
        "NOTICE" => Pve8to9Status.Notice,
        "SKIP" => Pve8to9Status.Skip,
        "WARN" or "WARNING" => Pve8to9Status.Warn,
        "FAIL" or "FAILURE" => Pve8to9Status.Fail,
        _ => null
    };

    [GeneratedRegex(@"\x1B\[[0-9;]*[A-Za-z]")]
    private static partial Regex AnsiRegex();

    [GeneratedRegex(@"^\s*=\s*(.+?)\s*=\s*$")]
    private static partial Regex SectionRegex();

    [GeneratedRegex(@"^\s*([A-Z]+):\s+(\d+)\s*$")]
    private static partial Regex SummaryRegex();

    [GeneratedRegex(@"^(PASS|INFO|NOTICE|SKIP|WARN|WARNING|FAIL|FAILURE):\s?(.*)$")]
    private static partial Regex StatusRegex();
}
