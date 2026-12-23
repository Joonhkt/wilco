using Entities.Models;

namespace Entities.Settings;

/// <summary>App templates (Tools › App templates, MCP tool install_app_template): limits and options.</summary>
public static class AppTemplateSettings
{
    public static readonly SettingDefinition FileMaxMib = new(
        "operations.applications.fichier-max", SettingGroups.Operations, "Modèles d'application : taille maximale d'un fichier",
        "Taille maximale d'un fichier envoyé sur le serveur pour un modèle d'application ; la VM le récupère par un lien à usage unique.",
        SettingType.Integer, "1024", Min: 1, Max: 10240, Unit: "Mio", Order: 523);

    public static readonly SettingDefinition HttpAllowed = new(
        "operations.applications.http-permis", SettingGroups.Operations, "Modèles d'application : URL en http permises",
        "Permet une URL de téléchargement en http (sinon https seulement) ; une URL en http demande alors toujours son SHA-256.",
        SettingType.Boolean, "false", Order: 524);

    public static readonly SettingDefinition LinkMinutes = new(
        "operations.applications.lien-duree", SettingGroups.Operations, "Modèles d'application : durée du lien de téléchargement",
        "Durée de validité du lien à usage unique par lequel la VM récupère le fichier d'un modèle ; passé ce délai ou après un téléchargement, il ne sert plus.",
        SettingType.Integer, "15", Min: 1, Max: 240, Unit: "min", Order: 526);
}
