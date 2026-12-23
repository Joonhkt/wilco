using System.Reflection;

namespace Entities.Settings;

/// <summary>
///     All settings of the application: the <c>public static readonly SettingDefinition</c> fields of the static classes of
///     the <c>Entities.Settings</c> namespace. A feature declares its own in its own file (<c>LaboSettings.cs</c>…):
///     nothing to register elsewhere.
/// </summary>
public static class SettingsCatalog
{
    private static readonly Lazy<IReadOnlyList<SettingDefinition>> _All = new(Discover);

    public static IReadOnlyList<SettingDefinition> All => _All.Value;

    public static SettingDefinition? Find(string key) => All.FirstOrDefault(d => string.Equals(d.Key, key, StringComparison.Ordinal));

    private static IReadOnlyList<SettingDefinition> Discover()
    {
        var definitions = typeof(SettingsCatalog).Assembly.GetTypes()
            // Static classes of Entities.Settings, and those filed in the declaration of a module (Entities/Modules).
            .Where(t => t is { IsAbstract: true, IsSealed: true }
                        && (t.Namespace == typeof(SettingsCatalog).Namespace || t.DeclaringType?.IsSubclassOf(typeof(Modules.ModuleDeclaration)) == true))
            .SelectMany(t => t.GetFields(BindingFlags.Public | BindingFlags.Static))
            .Where(f => f.FieldType == typeof(SettingDefinition))
            .Select(f => (SettingDefinition)f.GetValue(null)!)
            .ToList();

        var duplicate = definitions.GroupBy(d => d.Key, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1);
        if (duplicate is not null)
            throw new InvalidOperationException($"Paramètre déclaré deux fois : {duplicate.Key}");

        return definitions
            .OrderBy(d => IndexOf(d.Group))
            .ThenBy(d => d.Order)
            .ThenBy(d => d.Label, StringComparer.CurrentCulture)
            .ToList();
    }

    private static int IndexOf(string group)
    {
        var index = SettingGroups.All.ToList().IndexOf(group);
        return index < 0 ? int.MaxValue : index;
    }
}
