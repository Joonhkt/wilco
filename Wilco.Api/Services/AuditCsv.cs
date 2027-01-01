using System.Globalization;
using System.Text;
using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Wilco.Api.Services;

/// <summary>CSV export of the audit log (pure core, tested): the action code, then its label ("Blocked role given").</summary>
internal static class AuditCsv
{
    private static readonly string[] _Headers =
    [
        "Date", "Utilisateur", "Action", "Libellé", "Type", "Entité", "Nom", "Datacenter", "Statut", "Tâche", "Durée (ms)", "IP", "Détails", "N°", "UPID", "Corrélation"
    ];

    /// <summary>
    ///     <paramref name="truncatedAt" />: cap reached, stated on the first line ("Export limited to the 10,000 most recent entries…") so
    ///     that an incomplete file never passes for the whole log.
    /// </summary>
    public static string Build(IEnumerable<AuditEntryDto> entries, int? truncatedAt = null)
    {
        var builder = new StringBuilder();
        if (truncatedAt is { } limit)
            AppendLine(builder, [TruncatedNote(limit)]);
        AppendLine(builder, _Headers);
        foreach (var e in entries)
        {
            AppendLine(builder,
            [
                e.Timestamp.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture), e.UserEmail, e.Action, AuditDisplay.EntryLabel(e), e.EntityType,
                e.EntityId, e.EntityName, e.DatacenterName, AuditDisplay.StatusLabel(AuditDisplay.Status(e)), e.TaskStatus,
                e.DurationMs.ToString(CultureInfo.InvariantCulture), e.IpAddress, e.Details, e.OperationNumber, e.Upid, e.CorrelationId
            ]);
        }

        return builder.ToString();
    }

    /// <summary>"Export limited to the 10,000 most recent entries: narrow the period or the filters."</summary>
    public static string TruncatedNote(int limit) =>
        string.Format(CultureInfo.CurrentCulture, Messages.Ui_Audit_ExportTruncated, limit.ToString("N0", CultureInfo.CurrentCulture));

    /// <summary>Filters of an export, for its audit entry ("period 2026-10-01 → 2026-10-23; actions Backup"); "no filter".</summary>
    public static string FilterSummary(AuditQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        var parts = new List<string>();

        void Add(string label, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value))
                parts.Add($"{label} {value.Trim()}");
        }

        void AddAll(string label, string? single, IReadOnlyList<string>? values) =>
            Add(label, string.Join(", ", FilterValues.Merge(single, values)));

        Add("recherche", query.Search);
        Add("utilisateur", query.User);
        Add("corrélation", query.CorrelationId);
        if (query.From is not null || query.To is not null)
        {
            // The "to" bound is exclusive (the midnight following the last day chosen): the header gives that last day.
            var lastDay = query.To is { } end && end.TimeOfDay == TimeSpan.Zero ? end.AddDays(-1) : query.To;
            Add("période", $"{query.From?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "…"} → {lastDay?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "…"}");
        }
        AddAll("modules", query.Module, query.Modules);
        AddAll("actions", query.Action, query.Actions);
        AddAll("types", query.EntityType, query.EntityTypes);
        AddAll("datacenters", query.DatacenterId, query.DatacenterIds);
        AddAll("rôles", null, query.Roles);
        if (query.FailuresOnly)
            parts.Add("échecs seulement");
        AddAll("origines", null, query.Origins);
        if (query.HideLogins)
            parts.Add("sans les connexions");
        Add("cible", query.EntityId);
        return parts.Count == 0 ? "aucun filtre" : string.Join(" ; ", parts);
    }

    /// <summary>
    ///     RFC 4180 escaping + formula neutralization: a cell starting with = + - @ would be executed
    ///     by the spreadsheet (CSV injection), it is prefixed with an apostrophe.
    /// </summary>
    internal static string Cell(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return "";

        var text = value[0] is '=' or '+' or '-' or '@' or '\t' or '\r' ? "'" + value : value;
        // ";" or ",": the separator of one language or the other, always between quotes.
        return text.AsSpan().IndexOfAny(";,\"\r\n") >= 0 ? "\"" + text.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : text;
    }

    private static void AppendLine(StringBuilder builder, IReadOnlyList<string?> cells)
    {
        for (var i = 0; i < cells.Count; i++)
        {
            if (i > 0)
                builder.Append(CsvExport.Separator);
            builder.Append(Cell(cells[i]));
        }

        builder.Append("\r\n");
    }
}
