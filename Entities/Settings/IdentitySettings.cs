using Entities.Localization;
using Entities.Models;
using Entities.Services;

namespace Entities.Settings;

/// <summary>
///     Application brand (white label, "Brand" section of Settings): its name and its support link, set at first
///     launch. The logo is not a setting (file kept separately, <see cref="BrandRules" />), but it is set in the same section.
/// </summary>
public static class IdentitySettings
{
    // Public: the UI displays it everywhere (titles, sidebar). Only place in the code where the default name is written.
    public static readonly SettingDefinition AppName = new(
        "identite.nom", SettingGroups.Brand, "Nom et logo : nom de l'application",
        "Nom affiché partout : titres des pages, barre latérale, connexion, mails, notifications et commentaires posés sur Proxmox.",
        SettingType.Text, "wilco", Max: AppIdentity.MaxLength, Public: true, Order: 2);

    // Public: the sign-in page shows it, before any sign-in. Empty by default: nothing specific to an installation hard-coded.
    public static readonly SettingDefinition SupportUrl = new(
        "identite.lien-support", SettingGroups.Brand, "Liens : lien de support",
        "Adresse montrée sur la page de connexion (« Besoin d'aide »). Vide : pas de lien.",
        SettingType.Text, "", Max: BrandRules.SupportUrlMaxLength, Public: true, Order: 10);
}
