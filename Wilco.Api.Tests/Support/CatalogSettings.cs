using System.Globalization;
using Entities.Settings;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Support;

/// <summary>
///     Fake <see cref="ISettingsService" /> of the tests: each setting has its catalog default (<see cref="SettingDefinition.Default" />),
///     except those given, read at each call (a dictionary changed during a test is seen right away). A more precise setup
///     (<c>settings.GetInteger(X).Returns(…)</c>) set afterwards keeps priority.
/// </summary>
internal static class CatalogSettings
{
    /// <summary>Catalog defaults, except the given values (number, boolean or text).</summary>
    public static ISettingsService With(params (SettingDefinition Setting, object Value)[] overrides) =>
        With(overrides.ToDictionary(o => o.Setting.Key, o => Text(o.Value), StringComparer.Ordinal));

    /// <summary>Catalog defaults, except the values of the dictionary (setting key → value in the page's format).</summary>
    public static ISettingsService With(IReadOnlyDictionary<string, string> overrides)
    {
        var settings = Substitute.For<ISettingsService>();
        settings.GetInteger(Arg.Any<SettingDefinition>()).Returns(call => Integer(call.Arg<SettingDefinition>(), overrides));
        settings.GetDecimal(Arg.Any<SettingDefinition>()).Returns(call => SettingRules.AsDecimal(call.Arg<SettingDefinition>(), Value(call.Arg<SettingDefinition>(), overrides)));
        settings.GetBoolean(Arg.Any<SettingDefinition>()).Returns(call => SettingRules.AsBoolean(Value(call.Arg<SettingDefinition>(), overrides)));
        settings.GetText(Arg.Any<SettingDefinition>()).Returns(call => Value(call.Arg<SettingDefinition>(), overrides));
        return settings;
    }

    private static long Integer(SettingDefinition definition, IReadOnlyDictionary<string, string> overrides) => SettingRules.AsInteger(definition, Value(definition, overrides));

    private static string Value(SettingDefinition definition, IReadOnlyDictionary<string, string> overrides) =>
        overrides.TryGetValue(definition.Key, out var value) ? value : definition.Default;

    private static string Text(object value) => value switch
    {
        bool b => b ? "true" : "false",
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? ""
    };
}
