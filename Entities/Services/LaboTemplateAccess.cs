using Entities.Models;

namespace Entities.Services;

/// <summary>Person looking at the lab: their identifier, their groups (local and linked to Entra ID), and whether they administer the lab.</summary>
public sealed record LaboViewer(string PrincipalId, IReadOnlyCollection<string> GroupIds, bool IsAdmin)
{
    public static LaboViewer Of(EffectiveAccessDto access, bool isAdmin)
    {
        ArgumentNullException.ThrowIfNull(access);
        return new LaboViewer(access.PrincipalId, access.GroupIds, isAdmin);
    }
}

/// <summary>
///     Access to the lab templates (pure core): a person sees a template if a line targets them, targets one of their groups or targets
///     everyone; an admin sees all the selected templates. A model is only offered if the person sees all its templates.
/// </summary>
public static class LaboTemplateAccess
{
    /// <summary>Does the line give the template to this person?</summary>
    public static bool Grants(LaboTemplateAccessDto line, LaboViewer viewer)
    {
        ArgumentNullException.ThrowIfNull(line);
        ArgumentNullException.ThrowIfNull(viewer);
        return line.PrincipalType switch
        {
            LaboPrincipalType.Everyone => true,
            LaboPrincipalType.User => string.Equals(line.PrincipalId, viewer.PrincipalId, StringComparison.Ordinal),
            LaboPrincipalType.Group => viewer.GroupIds.Contains(line.PrincipalId, StringComparer.Ordinal),
            _ => false
        };
    }

    /// <summary>Selected templates that the person sees.</summary>
    public static IReadOnlySet<int> Visible(IEnumerable<int> retained, IEnumerable<LaboTemplateAccessDto> lines, LaboViewer viewer)
    {
        ArgumentNullException.ThrowIfNull(retained);
        ArgumentNullException.ThrowIfNull(lines);
        ArgumentNullException.ThrowIfNull(viewer);
        var kept = retained.ToHashSet();
        if (viewer.IsAdmin)
            return kept;
        var granted = lines.Where(l => Grants(l, viewer)).Select(l => l.TemplateVmId).ToHashSet();
        kept.IntersectWith(granted);
        return kept;
    }

    /// <summary>Is the model offered: all its templates visible?</summary>
    public static bool ModelVisible(LaboModelDto model, IReadOnlySet<int> visible)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(visible);
        return model.Vms.Count > 0 && model.Vms.All(v => visible.Contains(v.TemplateVmId));
    }
}
