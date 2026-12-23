using Entities.Models;

namespace Entities.Services;

/// <summary>Group of the ISO list of "New VM": Linux, Windows or Others, the most recent first.</summary>
public sealed record NewVmIsoGroup(IsoKind Kind, IReadOnlyList<NewVmIsoDto> Isos);

/// <summary>
///     Source of a new VM (pure core): ready images (cloud-init templates of the Templates page, the most recent
///     first), in-house templates ("From a template"), ISOs of the node sorted Linux / Windows / Others, and what is chosen by default.
/// </summary>
public static class NewVmSourceRules
{
    /// <summary>Scripts shown: the first <paramref name="max" /> found, the chosen script at the head if it is not among them.</summary>
    public static IReadOnlyList<HelperScriptDto> ShownScripts(IReadOnlyList<HelperScriptDto> found, HelperScriptDto? chosen, int max)
    {
        var shown = found.Take(max).ToList();
        if (chosen is not null && shown.All(s => s.Slug != chosen.Slug))
            shown.Insert(0, chosen);
        return shown;
    }

    /// <summary>Ready images: ready templates made by the Templates page (marked with an image), the most recent image first.</summary>
    public static IReadOnlyList<CloudTemplateDto> Images(IEnumerable<CloudTemplateDto> templates) =>
    [
        .. templates.Where(t => t.Model is not null)
            .OrderByDescending(t => ImageDay(t) ?? DateOnly.MinValue)
            .ThenBy(ImageLabel, StringComparer.OrdinalIgnoreCase)
            .ThenBy(t => t.VmId)
    ];

    /// <summary>
    ///     Why there is no "Ready image": no image prepared by the Templates page; when in-house templates exist (a
    ///     tpl-debian-13-cloud must not be ignored by "no image on this datacenter"), say so and point to "From a template".
    /// </summary>
    public static string NoImageText(int homeTemplates) =>
        homeTemplates > 0 ? Entities.Resources.Messages.NewVm_NoImageButTemplates : Entities.Resources.Messages.NewVm_NoImage;

    /// <summary>In-house templates (not made by the Templates page), offered by "From a template", sorted by name.</summary>
    public static IReadOnlyList<CloudTemplateDto> HomeTemplates(IEnumerable<CloudTemplateDto> templates) =>
        [.. templates.Where(t => t.Model is null).OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase).ThenBy(t => t.VmId)];

    /// <summary>Name of a ready image: that of its image ("Debian 12"), otherwise that of the template.</summary>
    public static string ImageLabel(CloudTemplateDto template)
    {
        ArgumentNullException.ThrowIfNull(template);
        return CloudImages.Find(template.Model)?.Label ?? template.Name;
    }

    /// <summary>Day of a template's image: its mark, failing that the creation of the template; null if neither is known.</summary>
    public static DateOnly? ImageDay(CloudTemplateDto template)
    {
        ArgumentNullException.ThrowIfNull(template);
        return template.ImageDate ?? (template.CreatedAt is { } created ? DateOnly.FromDateTime(created.LocalDateTime) : null);
    }

    /// <summary>Image proposed by default on a node: the most recent it can clone; null if there is none.</summary>
    public static int? DefaultImage(IEnumerable<CloudTemplateDto> templates, string? node) =>
        Images(templates).FirstOrDefault(t => NewVmRules.TemplateRefusal(t, node) is null)?.VmId;

    /// <summary>
    ///     ISOs of the node sorted Linux, Windows then Others (empty groups omitted), the most recent first in each group; without the VirtIO
    ///     drivers or the installation answer files.
    /// </summary>
    public static IReadOnlyList<NewVmIsoGroup> IsoGroups(IEnumerable<NewVmIsoDto> isos, string? node)
    {
        var install = NewVmRules.InstallIsos(isos, node);
        return
        [
            .. new[] { IsoKind.Linux, IsoKind.Windows, IsoKind.Other }
                .Select(kind => new NewVmIsoGroup(kind, [.. install.Where(i => Group(i.Name) == kind)]))
                .Where(g => g.Isos.Count > 0)
        ];
    }

    /// <summary>
    ///     ISO taken by default: the most recent of the Linux ISOs, otherwise the most recent of all; never a Windows one while a Linux one is there.
    /// </summary>
    public static string? DefaultIso(IReadOnlyList<NewVmIsoGroup> groups)
    {
        ArgumentNullException.ThrowIfNull(groups);
        var linux = groups.Where(g => g.Kind == IsoKind.Linux).SelectMany(g => g.Isos).ToList();
        return (linux.Count > 0 ? linux : groups.SelectMany(g => g.Isos).ToList()).MaxBy(i => i.CTime)?.VolId;
    }

    /// <summary>
    ///     Source chosen by default: the ready image when the node has one, otherwise a ready-to-use in-house template ("New" creates the
    ///     VM ready for use), otherwise the ISO.
    /// </summary>
    public static NewVmSystem DefaultSystem(IReadOnlyList<CloudTemplateDto> templates, string? node) =>
        DefaultImage(templates, node) is not null ? NewVmSystem.Image
        : TemplateReadinessRules.DefaultTemplate(templates, node) is not null ? NewVmSystem.Template
        : NewVmSystem.Iso;

    /// <summary>
    ///     Source kept when changing node: the same if the new node offers it (an ISO, an image it can clone; an in-house template:
    ///     always, the list says which ones are suitable), otherwise the default one.
    /// </summary>
    public static NewVmSystem SystemOnNode(NewVmSystem current, IReadOnlyList<CloudTemplateDto> templates, IEnumerable<NewVmIsoDto> isos, string? node) =>
        current switch
        {
            NewVmSystem.Template => NewVmSystem.Template,
            NewVmSystem.Iso when IsoGroups(isos, node).Count > 0 => NewVmSystem.Iso,
            NewVmSystem.Image when DefaultImage(templates, node) is not null => NewVmSystem.Image,
            _ => DefaultSystem(templates, node)
        };

    /// <summary>Appliances recognised by <see cref="IsoNames" /> but sorted under "Others": BSD firewalls, storage.</summary>
    private static readonly string[] _Appliances = ["pfsense", "opnsense", "truenas"];

    /// <summary>Group of an ISO: Windows as the hardware judges it (its name contains "win"), recognised Linux, otherwise Others.</summary>
    private static IsoKind Group(string name) =>
        NewVmRules.IsWindowsIso(name) ? IsoKind.Windows
        : IsoNames.Describe(name).Kind == IsoKind.Linux && !_Appliances.Any(a => name.Contains(a, StringComparison.OrdinalIgnoreCase)) ? IsoKind.Linux
        : IsoKind.Other;
}
