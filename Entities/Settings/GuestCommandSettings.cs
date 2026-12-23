using Entities.Models;
using Entities.Services;

namespace Entities.Settings;

/// <summary>Command run in a VM or a container (MCP tool run_guest_command, "Run a command" window): its limits.</summary>
public static class GuestCommandSettings
{
    public static readonly SettingDefinition MaxSeconds = new(
        "operations.commande-vm.duree-max", SettingGroups.Operations, "Commande dans une VM : durée maximale",
        "Au-delà, la commande lancée dans une VM (fenêtre « Lancer une commande », ou outil MCP run_guest_command) est interrompue et rendue avec le code 124.",
        SettingType.Integer, "60", Min: 1, Max: GuestCommandRules.MaxSeconds, Unit: "s", Order: 515);

    public static readonly SettingDefinition MaxOutputBytes = new(
        "operations.commande-vm.sortie-max", SettingGroups.Operations, "Commande dans une VM : taille maximale de la sortie",
        "Au-delà, la sortie de la commande est tronquée (avec la mention « tronquée ») ; le journal d'audit garde la commande et son code, jamais la sortie.",
        SettingType.Integer, "65536", Min: 1024, Max: GuestCommandRules.MaxOutputBytes, Unit: "octets", Order: 517);

    public static readonly SettingDefinition MaxCommandBytes = new(
        "operations.commande-vm.longueur-max", SettingGroups.Operations, "Commande dans une VM : longueur maximale",
        "Une commande plus longue est refusée sans rien lancer.",
        SettingType.Integer, "4096", Min: 16, Max: GuestCommandRules.MaxCommandBytes, Unit: "octets", Order: 519);

    public static readonly SettingDefinition ErrorLines = new(
        "operations.commande-vm.erreurs-lignes", SettingGroups.Operations, "Dernières erreurs d'une VM : nombre de lignes",
        "Nombre d'erreurs du journal lues par le bouton « Dernières erreurs » de la fiche d'une VM (journalctl -p err, ou journaux Système et Application de Windows).",
        SettingType.Integer, "50", Min: GuestErrorsRules.MinLines, Max: GuestErrorsRules.MaxLines, Unit: "lignes", Order: 521, Public: true);
}
