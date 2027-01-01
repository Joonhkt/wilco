using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Pure core of the object groups screen of an API/MCP key: which groups to offer, how to name those of a key (including
///     one the person has lost), what the form sends, and the sentence stating the resulting scope. The rights computation stays in
///     <see cref="AccessRules" />: here we only choose and state.
/// </summary>
public static class ApiTokenPerimeterRules
{
    /// <summary>More badges than this in a key list: "and N more" (the rest in a tooltip).</summary>
    public const int MaxChips = 3;

    /// <summary>
    ///     Groups a person can tick: those where the key would have at least one right (<see cref="AccessRules.PerimeterAllowed" />, all if
    ///     they have "Everything"), datacenter ones first, then by name. <paramref name="before" />: current groups of a key that an
    ///     administrator is narrowing (they can only keep or reduce, <see cref="AccessRules.NarrowsOnly" />); null: no limit.
    /// </summary>
    public static IReadOnlyList<ApiTokenPerimeterChoiceDto> Choices(IReadOnlyCollection<AccessGrant> person, IReadOnlyDictionary<string, ObjectGroupDto> groups,
        IReadOnlyCollection<string>? before = null) =>
    [
        .. groups.Values
            .Where(g => AccessRules.PerimeterAllowed(person, g.Id, groups) && AccessRules.PerimeterCovered(person, g.Id, groups) && (before is null || AccessRules.NarrowsOnly(person, before, [g.Id], groups)))
            .OrderByDescending(g => g.BuiltIn).ThenBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(g => new ApiTokenPerimeterChoiceDto(g.Id, g.Name, g.Members.Count, g.BuiltIn))
    ];

    /// <summary>
    ///     Groups of a key, named; "lost" when the person can no longer give them (they have nothing left on them): the key no longer has them
    ///     either. A deleted group keeps its identifier as its name.
    /// </summary>
    public static IReadOnlyList<ApiTokenPerimeterGroupDto> Describe(IEnumerable<string>? ids, IReadOnlyDictionary<string, ObjectGroupDto> groups,
        IReadOnlyCollection<AccessGrant> person) =>
    [
        .. (ids ?? []).Select(id => new ApiTokenPerimeterGroupDto(id, groups.TryGetValue(id, out var group) ? group.Name : id,
            !AccessRules.PerimeterAllowed(person, id, groups)))
    ];

    /// <summary>
    ///     Key limited to object groups: its own list decides, even when the groups are not described (their names could not be read); never
    ///     "everywhere" for want of a name.
    /// </summary>
    public static bool IsNarrowed(ApiTokenDto token)
    {
        ArgumentNullException.ThrowIfNull(token);
        return token.Perimeter is { Count: > 0 } || token.PerimeterGroups.Count > 0;
    }

    /// <summary>Groups of a key to show: those described, then those known by their identifier alone.</summary>
    public static IReadOnlyList<ApiTokenPerimeterGroupDto> Shown(ApiTokenDto token)
    {
        ArgumentNullException.ThrowIfNull(token);
        return
        [
            .. token.PerimeterGroups,
            .. (token.Perimeter ?? []).Where(id => token.PerimeterGroups.All(g => g.Id != id)).Select(id => new ApiTokenPerimeterGroupDto(id, id, false))
        ];
    }

    /// <summary>Groups to send: none for "Everywhere I have rights"; otherwise the ticked ones (nothing ticked: to be refused, see <see cref="CanSave" />).</summary>
    public static IReadOnlyList<string> Request(bool onlyHere, IEnumerable<string> ticked) => onlyHere ? [.. ticked.Distinct(StringComparer.Ordinal)] : [];

    /// <summary>"Only here" with no group ticked makes no sense: the button stays grayed out.</summary>
    public static bool CanSave(bool onlyHere, IReadOnlyCollection<string> ticked) => !onlyHere || ticked.Count > 0;

    /// <summary>Boxes to restore on opening: the groups of the key that the person still has (a lost group is not ticked again).</summary>
    public static IReadOnlyList<string> InitialTicks(IEnumerable<ApiTokenPerimeterGroupDto> groups, IReadOnlyCollection<ApiTokenPerimeterChoiceDto> choices) =>
        [.. groups.Where(g => !g.Lost && choices.Any(c => c.Id == g.Id)).Select(g => g.Id)];

    /// <summary>Badges of a key list: the first three groups, then what remains; lost ones come last.</summary>
    public static (IReadOnlyList<ApiTokenPerimeterGroupDto> Shown, int Hidden) Chips(IReadOnlyList<ApiTokenPerimeterGroupDto> groups)
    {
        var ordered = groups.OrderBy(g => g.Lost).ToList();
        return (ordered.Take(MaxChips).ToList(), Math.Max(0, ordered.Count - MaxChips));
    }

    /// <summary>
    ///     Resulting scope in words (below the choice): the ticked groups, "dev (4 objects), Datacenter Paris"; a built-in group, by its name
    ///     alone. <paramref name="objects" />: "{0} objects". Empty: nothing ticked.
    /// </summary>
    public static string Reached(IEnumerable<ApiTokenPerimeterChoiceDto> ticked, Func<int, string> objects) =>
        string.Join(", ", ticked.Select(g => g.BuiltIn ? g.Name : $"{g.Name} ({objects(g.Objects)})"));
}
