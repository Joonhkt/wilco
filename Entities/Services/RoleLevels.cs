using Entities.Constants;
using Entities.Models;

namespace Entities.Services;

/// <summary>Level of a domain in the role editor (stepped slider of the Roles tab).</summary>
public enum RoleLevel
{
    /// <summary>No capability of the domain.</summary>
    None,

    /// <summary>The read capabilities.</summary>
    View,

    /// <summary>Reading and everyday actions.</summary>
    Act,

    /// <summary>All, irreversible actions included.</summary>
    Full,

    /// <summary>Capabilities ticked by hand, which match no step.</summary>
    Custom
}

/// <summary>Tier of a capability: reading, everyday action, irreversible action.</summary>
public enum FunctionTier
{
    Read,
    Act,
    Irreversible
}

/// <summary>
///     Pure core of the role slider: tier of each capability of the catalog, capabilities of each step of a domain, step reached by a
///     set of capabilities (implications included). Changes nothing about what a role allows: it ticks or reads the same capabilities.
/// </summary>
public static class RoleLevels
{
    /// <summary>Capabilities that carry an irreversible action (deletion, overwrite, root shell, configuration import).</summary>
    private static readonly HashSet<string> _Irreversible = new(StringComparer.Ordinal)
    {
        Capabilities.VmSnapshotsDelete, Capabilities.VmCreate, Capabilities.VmBackups, Capabilities.NodesMaintenance, Capabilities.PbsOperate,
        Capabilities.ClientsDestroy, Capabilities.Datacenters, Capabilities.ConfigurationTransfer
    };

    /// <summary>Arming writes nothing but only serves actions: "Act" tier.</summary>
    private static readonly HashSet<string> _ActWithoutWrite = new(StringComparer.Ordinal) { Capabilities.Arming };

    private static readonly RoleLevel[] _Steps = [RoleLevel.None, RoleLevel.View, RoleLevel.Act, RoleLevel.Full];

    /// <summary>Number of capabilities with an irreversible action in the catalog.</summary>
    public static int IrreversibleTotal => _Irreversible.Count;

    public static FunctionTier Tier(FunctionDto function) =>
        _Irreversible.Contains(function.Id) ? FunctionTier.Irreversible
        : function.Writes || _ActWithoutWrite.Contains(function.Id) ? FunctionTier.Act
        : FunctionTier.Read;

    public static bool IsIrreversible(string function) => _Irreversible.Contains(function);

    /// <summary>Irreversible capabilities given by these capabilities, implications included.</summary>
    public static int IrreversibleCount(IEnumerable<string> functions) => FunctionCatalog.Expand(functions).Count(_Irreversible.Contains);

    /// <summary>Capabilities of the domain given by this step, in catalog order (None and Custom: none).</summary>
    public static IReadOnlyList<string> FunctionsAt(FunctionGroup group, RoleLevel level)
    {
        FunctionTier? max = level switch
        {
            RoleLevel.View => FunctionTier.Read,
            RoleLevel.Act => FunctionTier.Act,
            RoleLevel.Full => FunctionTier.Irreversible,
            _ => null
        };
        return max is { } top ? [.. FunctionCatalog.All.Where(f => f.Group == group && Tier(f) <= top).Select(f => f.Id)] : [];
    }

    /// <summary>Steps offered for a domain: None, then each step that adds at least one capability (the Lab has no read-only step).</summary>
    public static IReadOnlyList<RoleLevel> LevelsOf(FunctionGroup group)
    {
        var levels = new List<RoleLevel> { RoleLevel.None };
        var previous = 0;
        foreach (var level in _Steps.Skip(1))
        {
            var count = FunctionsAt(group, level).Count;
            if (count > previous)
                levels.Add(level);
            previous = count;
        }

        return levels;
    }

    /// <summary>Step reached by these capabilities in a domain (implications included): the one whose capabilities are exactly those, otherwise Custom.</summary>
    public static RoleLevel LevelOf(FunctionGroup group, IEnumerable<string> functions)
    {
        var given = FunctionCatalog.Expand(functions).Where(f => FunctionCatalog.Find(f)?.Group == group).ToHashSet(StringComparer.Ordinal);
        foreach (var level in LevelsOf(group).Reverse())
        {
            if (given.SetEquals(FunctionsAt(group, level)))
                return level;
        }

        return RoleLevel.Custom;
    }

    /// <summary>Capabilities after a step is set on a domain: those of the domain replaced by those of the step, the other domains kept.</summary>
    public static IReadOnlyList<string> WithLevel(IEnumerable<string> functions, FunctionGroup group, RoleLevel level) =>
        [.. functions.Where(f => FunctionCatalog.Find(f)?.Group != group).Concat(FunctionsAt(group, level)).Distinct(StringComparer.Ordinal).OrderBy(FunctionCatalog.Rank)];
}
