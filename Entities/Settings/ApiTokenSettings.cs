using Entities.Models;

namespace Entities.Settings;

/// <summary>Personal API/MCP keys ("My account") and MCP server of the lab (Claude Code).</summary>
public static class ApiTokenSettings
{
    public static readonly SettingDefinition Enabled = new(
        "securite.jetons.actifs", SettingGroups.Security, "Clés API/MCP personnelles",
        "Clé créée dans Mon compte, pour l'API et Claude Code. Désactivé : toute clé est refusée.",
        SettingType.Boolean, "true", Order: 300);

    public static readonly SettingDefinition DefaultDays = new(
        "securite.jetons.duree", SettingGroups.Security, "Durée de vie proposée d'une clé",
        "Durée de vie proposée à la création d'une clé.",
        SettingType.Integer, "30", Min: 1, Max: 3650, Unit: "jours", Order: 310);

    public static readonly SettingDefinition MaxDays = new(
        "securite.jetons.duree-max", SettingGroups.Security, "Durée de vie maximale d'une clé",
        "Une clé ne vit jamais plus longtemps.",
        SettingType.Integer, "90", Min: 1, Max: 3650, Unit: "jours", Order: 320);

    public static readonly SettingDefinition MaxDaysFrozenRights = new(
        "securite.jetons.duree-max-entra", SettingGroups.Security, "Durée de vie maximale d'une clé Entra ID",
        "Rôles et groupes Entra ID sont figés à la création de la clé : elle vit moins longtemps (clés déjà créées comprises).",
        SettingType.Integer, "7", Min: 1, Max: 3650, Unit: "jours", Order: 325);

    // Read when each address limiter is created: a change applies at the next API restart.
    public static readonly SettingDefinition McpPerIpPerMinute = new(
        "securite.jetons.debit-ip", SettingGroups.Security, "Débit maximal de /mcp par adresse IP",
        "Appels /mcp acceptés par adresse IP et par minute, avant tout contrôle de la clé (au-delà : 429).",
        SettingType.Integer, "300", Min: 10, Max: 100000, Unit: "requêtes / min", RequiresRestart: true, Order: 330);

    public static readonly SettingDefinition RefusalGroupSeconds = new(
        "securite.refus.regroupement", SettingGroups.Security, "Regroupement des refus répétés dans l'audit",
        "Clé fausse, appel sans clé ou débit dépassé : un seul refus audité par adresse IP (débit de l'API : par personne) " +
        "pendant ce temps, les suivants comptés.",
        SettingType.Integer, "60", Min: 1, Max: 3600, Unit: "s", Order: 340);

    public static readonly SettingDefinition ViewAsGroupMinutes = new(
        "securite.voir-comme.regroupement", SettingGroups.Security, "Regroupement de « Voir comme » dans l'audit",
        "Lecture comme une autre personne (clé API/MCP comprise) : une ligne d'audit par personne et par personne vue pendant ce temps.",
        SettingType.Integer, "30", Min: 1, Max: 1440, Unit: "min", Order: 345);

    public static readonly SettingDefinition ArmingRequestMinutes = new(
        "securite.jetons.armement-attente", SettingGroups.Security, "Attente d'une demande d'armement d'une clé",
        "Sans réponse dans ce délai, la demande tombe et l'agent le voit.",
        SettingType.Integer, "10", Min: 1, Max: 240, Unit: "min", Order: 350);

    public static readonly SettingDefinition ArmingGrantMinutes = new(
        "securite.jetons.armement-duree", SettingGroups.Security, "Durée d'un armement accordé à une clé",
        "Durée maximale de l'accord, pour cette clé et ses seuls gestes ; une durée demandée plus courte est gardée.",
        SettingType.Integer, "15", Min: 1, Max: 240, Unit: "min", Order: 360);

    // Mandate of a key: actions × group × N days, signed with a passkey; reminder before the end.
    public static readonly SettingDefinition MandateDays = new(
        "securite.jetons.mandat-duree", SettingGroups.Security, "Durée proposée d'un mandat de clé",
        "Durée proposée dans « Donner un mandat » (Mon compte › Clés API/MCP).",
        SettingType.Integer, "30", Min: 1, Max: 3650, Unit: "jours", Order: 362);

    public static readonly SettingDefinition MandateMaxDays = new(
        "securite.jetons.mandat-duree-max", SettingGroups.Security, "Durée maximale d'un mandat de clé",
        "Un mandat ne dure jamais plus longtemps ; il se renouvelle avec la passkey.",
        SettingType.Integer, "90", Min: 1, Max: 3650, Unit: "jours", Order: 364);

    public static readonly SettingDefinition MandateReminderDays = new(
        "securite.jetons.mandat-rappel", SettingGroups.Security, "Rappel avant la fin d'un mandat",
        "La personne de la clé est prévenue une fois, ce délai avant la fin (cloche, et mail selon ses choix).",
        SettingType.Integer, "3", Min: 1, Max: 60, Unit: "jours", Order: 366);

    public static readonly SettingDefinition ExpiryWarnDays = new(
        "securite.jetons.alerte-expiration", SettingGroups.Security, "Alerte avant l'expiration d'une clé",
        "Une clé qui expire dans ce délai (ou moins) porte une pastille orange « expire dans N j » dans Mon compte et dans Droits.",
        SettingType.Integer, "3", Min: 1, Max: 365, Unit: "jours", Order: 315);

    public static readonly SettingDefinition McpEnabled = new(
        "labo.mcp.actif", SettingGroups.Labo, "Serveur MCP (Claude)",
        "Claude Code : labo, lecture de l'infrastructure et gestes sur les VM (point /mcp, clé personnelle).",
        SettingType.Boolean, "true", Order: 200);

    public static readonly SettingDefinition McpWaitSeconds = new(
        "labo.mcp.attente", SettingGroups.Labo, "Attente d'une tâche par Claude",
        "Attente de la fin d'une création ou d'une tâche avant de répondre à Claude ; au-delà, il suit l'état.",
        SettingType.Integer, "90", Min: 0, Max: 600, Unit: "s", Order: 210);

    public static readonly SettingDefinition McpPollSeconds = new(
        "labo.mcp.sondage", SettingGroups.Labo, "Intervalle de suivi d'une tâche par Claude",
        "Temps entre deux lectures de l'état pendant cette attente.",
        SettingType.Integer, "3", Min: 1, Max: 60, Unit: "s", Order: 220);

    public static readonly SettingDefinition McpHistoryMaxGuests = new(
        "labo.mcp.historique-max", SettingGroups.Labo, "VM lues par un historique de Claude",
        "VM et LXC lus au plus par un appel get_history (allGuests) ou get_peaks ; au-delà, le reste est compté.",
        SettingType.Integer, "300", Min: 1, Max: 5000, Unit: "VM", Order: 230);

    public static readonly SettingDefinition McpNodeSpecsParallel = new(
        "labo.mcp.noeuds-lectures-paralleles", SettingGroups.Labo, "Nœuds lus en parallèle par Claude",
        "list_nodes : nœuds dont le matériel est lu en même temps.",
        SettingType.Integer, "4", Min: 1, Max: 16, Unit: "nœuds", Order: 235);

    public static readonly SettingDefinition McpPeakSaturation = new(
        "labo.mcp.pics-seuil", SettingGroups.Labo, "Seuil d'une VM à ses vCPU (pics)",
        "get_peaks : une VM compte comme à son nombre de vCPU quand elle en utilise au moins cette part.",
        SettingType.Integer, "95", Min: 50, Max: 100, Unit: "%", Order: 240);
}
