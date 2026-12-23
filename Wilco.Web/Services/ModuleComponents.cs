using System.Collections.Concurrent;
using System.Reflection;
using Microsoft.AspNetCore.Components;

namespace Wilco.Services;

/// <summary>
///     Component of a module that fills a screen slot: <c>@attribute [ModuleSlot(ModuleSlots.VmTab, "exemple")]</c>. The screen
///     finds it through <see cref="ModuleComponents" />; the identifier is that of the module declaration (<c>Entities/Modules</c>).
/// </summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = true)]
public sealed class ModuleSlotAttribute(string slot, string id) : Attribute
{
    public string Slot { get; } = slot;

    public string Id { get; } = id;
}

/// <summary>Components of the modules of this assembly, by slot and identifier (discovered automatically).</summary>
public static class ModuleComponents
{
    private static readonly Lazy<IReadOnlyDictionary<(string Slot, string Id), Type>> _All = new(() =>
        typeof(ModuleComponents).Assembly.GetTypes()
            .Where(t => typeof(IComponent).IsAssignableFrom(t) && !t.IsAbstract)
            .SelectMany(t => t.GetCustomAttributes<ModuleSlotAttribute>().Select(a => (Key: (a.Slot, a.Id), Type: t)))
            .ToDictionary(x => x.Key, x => x.Type));

    private static readonly ConcurrentDictionary<Type, HashSet<string>> _Parameters = new();

    /// <summary>All the declared components (guard tests).</summary>
    public static IReadOnlyDictionary<(string Slot, string Id), Type> All => _All.Value;

    /// <summary>Component of this slot and this identifier; null if there is none.</summary>
    public static Type? Find(string slot, string? id) => id is not null && All.TryGetValue((slot, id), out var type) ? type : null;

    /// <summary>The values offered by the screen that the component declares as <c>[Parameter]</c> (the others are left out).</summary>
    public static Dictionary<string, object> Accepted(Type component, IReadOnlyDictionary<string, object?>? offered)
    {
        // The [Parameter]s of a type do not change: read once per type, not at each render of the slot.
        var parameters = _Parameters.GetOrAdd(component, static type => type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.GetCustomAttribute<ParameterAttribute>() is not null)
            .Select(p => p.Name)
            .ToHashSet(StringComparer.Ordinal));
        return (offered ?? new Dictionary<string, object?>())
            .Where(p => parameters.Contains(p.Key) && p.Value is not null)
            .ToDictionary(p => p.Key, p => p.Value!, StringComparer.Ordinal);
    }
}
