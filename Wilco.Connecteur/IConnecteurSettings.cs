using Entities.Settings;

namespace Wilco.Connecteur;

/// <summary>
///     Settings read by the connector (timeouts, caps, attempts): the catalog of the Settings page, implemented by the core
///     (<c>ISettingsService</c> inherits from it). The connector never reads the database itself.
/// </summary>
public interface IConnecteurSettings
{
    /// <summary>Integer value of a catalog setting.</summary>
    long GetInteger(SettingDefinition definition);

    /// <summary>Boolean value of a catalog setting.</summary>
    bool GetBoolean(SettingDefinition definition);

    /// <summary>Text value of a setting (the catalog default if absent).</summary>
    string GetText(SettingDefinition definition);
}
