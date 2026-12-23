using System.Globalization;
using System.Text;

namespace Wilco.Api.Modules.Prometheus;

/// <summary>A metric of the <c>/metrics</c> page: name, help, labels and value (gauge).</summary>
internal sealed record MetricSample(string Name, string Help, IReadOnlyList<(string Label, string Value)> Labels, double Value);

/// <summary>
///     Prometheus text format (version 0.0.4) written by hand, without a package: one HELP and TYPE line per metric, then its values
///     grouped. Names and labels are those of the code; label values (datacenter names, node names) are escaped.
/// </summary>
internal static class MetricsExposition
{
    public const string ContentType = "text/plain; version=0.0.4; charset=utf-8";

    public static string Write(IEnumerable<MetricSample> samples)
    {
        var text = new StringBuilder();
        foreach (var group in samples.GroupBy(s => s.Name, StringComparer.Ordinal))
        {
            text.Append("# HELP ").Append(group.Key).Append(' ').Append(EscapeHelp(group.First().Help)).Append('\n');
            text.Append("# TYPE ").Append(group.Key).Append(" gauge\n");
            foreach (var sample in group)
            {
                text.Append(sample.Name);
                if (sample.Labels.Count > 0)
                    text.Append('{').AppendJoin(',', sample.Labels.Select(l => $"{l.Label}=\"{EscapeValue(l.Value)}\"")).Append('}');
                text.Append(' ').Append(Number(sample.Value)).Append('\n');
            }
        }

        return text.ToString();
    }

    /// <summary>Number in Prometheus format: decimal point, NaN and ±Inf spelled out.</summary>
    public static string Number(double value) =>
        double.IsNaN(value) ? "NaN" : double.IsPositiveInfinity(value) ? "+Inf" : double.IsNegativeInfinity(value) ? "-Inf" : value.ToString("R", CultureInfo.InvariantCulture);

    public static string EscapeValue(string value) =>
        value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal).Replace("\n", "\\n", StringComparison.Ordinal);

    private static string EscapeHelp(string value) => value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\n", "\\n", StringComparison.Ordinal);

    /// <summary>Metric without a label.</summary>
    public static MetricSample Of(string name, string help, double value) => new(name, help, [], value);

    /// <summary>Metric with labels (name, value pairs).</summary>
    public static MetricSample Of(string name, string help, double value, params (string Label, string Value)[] labels) => new(name, help, labels, value);
}
