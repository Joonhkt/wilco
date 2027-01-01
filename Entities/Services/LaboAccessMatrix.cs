using Entities.Models;

namespace Entities.Services;

/// <summary>Cell of the "who sees what" matrix: an access line, included by "Everyone", or nothing.</summary>
public enum LaboAccessCellState
{
    None,
    Line,

    /// <summary>No line for this recipient, but the template is open to everyone.</summary>
    Included
}

/// <summary>What there is to check on a template ("To check" tile).</summary>
[Flags]
public enum LaboTemplateReview
{
    None = 0,

    /// <summary>Without a cloud-init drive: neither custom machine name nor custom password.</summary>
    NoCloudbaseInit = 1,

    /// <summary>Selected without a line: visible to administrators only.</summary>
    NoLine = 2,

    /// <summary>Selected but missing from the lab datacenter.</summary>
    Absent = 4
}

/// <summary>Column of the matrix: everyone, a group or a person that has at least one line.</summary>
public sealed record LaboAccessColumn(LaboPrincipalType Type, string PrincipalId, string Label, string? Detail);

public sealed record LaboAccessCell(LaboAccessColumn Column, LaboAccessCellState State, LaboTemplateAccessDto? Line);

public sealed record LaboAccessRow(LaboTemplateDto Template, IReadOnlyList<LaboAccessCell> Cells, IReadOnlyList<LaboModelDto> Models)
{
    /// <summary>Selected for the lab (it has, or had, a line; a cloud-init template is so by default).</summary>
    public bool Retained => Template.Id > 0 || Template.Model;

    public bool HasLine => Cells.Any(c => c.State == LaboAccessCellState.Line);

    public LaboTemplateReview Review =>
        (Template.Present && !Template.CloudbaseInit ? LaboTemplateReview.NoCloudbaseInit : LaboTemplateReview.None)
        | (Retained && !HasLine ? LaboTemplateReview.NoLine : LaboTemplateReview.None)
        | (Retained && !Template.Present ? LaboTemplateReview.Absent : LaboTemplateReview.None);
}

/// <summary>
///     Access matrix to the lab templates (pure core, Templates and models page): one line per template of the datacenter (selected first,
///     by VMID), an "Everyone" column then one per group and per person that has at least one line; a cell says whether a line
///     targets this recipient, or whether the template is already open to them through "Everyone".
/// </summary>
public sealed record LaboAccessMatrix(IReadOnlyList<LaboAccessColumn> Columns, IReadOnlyList<LaboAccessRow> Rows)
{
    public int Retained => Rows.Count(r => r.Retained);

    public int ToReview => Rows.Count(r => r.Review != LaboTemplateReview.None);

    public static LaboAccessMatrix Build(LaboTemplateAccessPageDto page, string everyoneLabel)
    {
        ArgumentNullException.ThrowIfNull(page);
        var groups = page.Groups.DistinctBy(g => g.Id, StringComparer.Ordinal).ToDictionary(g => g.Id, StringComparer.Ordinal);
        var people = page.People.DistinctBy(p => p.Id, StringComparer.Ordinal).ToDictionary(p => p.Id, StringComparer.Ordinal);

        var columns = new List<LaboAccessColumn> { new(LaboPrincipalType.Everyone, "", everyoneLabel, null) };
        foreach (var type in new[] { LaboPrincipalType.Group, LaboPrincipalType.User })
        {
            var options = type == LaboPrincipalType.Group ? groups : people;
            columns.AddRange(page.Lines.Where(l => l.PrincipalType == type)
                .GroupBy(l => l.PrincipalId, StringComparer.Ordinal)
                .Select(g => options.TryGetValue(g.Key, out var option)
                    ? new LaboAccessColumn(type, g.Key, option.Label, option.Detail)
                    : new LaboAccessColumn(type, g.Key, g.First().Label, null))
                .OrderBy(c => c.Label, StringComparer.CurrentCultureIgnoreCase));
        }

        var rows = page.Templates.OrderBy(t => t.Id > 0 || t.Model ? 0 : 1).ThenBy(t => t.VmId).Select(template =>
        {
            var lines = page.Lines.Where(l => l.TemplateVmId == template.VmId).ToList();
            var everyone = lines.Any(l => l.PrincipalType == LaboPrincipalType.Everyone);
            var cells = columns.Select(column =>
            {
                var line = lines.FirstOrDefault(l => l.PrincipalType == column.Type && string.Equals(l.PrincipalId, column.PrincipalId, StringComparison.Ordinal));
                var state = line is not null ? LaboAccessCellState.Line
                    : everyone && column.Type != LaboPrincipalType.Everyone ? LaboAccessCellState.Included
                    : LaboAccessCellState.None;
                return new LaboAccessCell(column, state, line);
            }).ToList();
            var models = page.Models.Where(m => m.Vms.Any(v => v.TemplateVmId == template.VmId)).ToList();
            return new LaboAccessRow(template, cells, models);
        }).ToList();

        return new LaboAccessMatrix(columns, rows);
    }
}
