using System.Text.Json.Serialization;
using Entities.Models;

namespace Entities.Services;

/// <summary>Color of an action, the same everywhere (buttons, menu entries, hover, confirmation button).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ActionTone>))]
public enum ActionTone
{
    /// <summary>Snapshot, suspend, resume: nothing stops, neutral color (slightly gray white, theme text).</summary>
    Neutral,

    /// <summary>Start, clean up (frees space), rebalance (live migration, no reboot), reconnect a network card: green.</summary>
    Green,

    /// <summary>Shut down, stop, evacuate, remove, delete, disconnect a network card: red.</summary>
    Red,

    /// <summary>Back up, verify, update: light blue.</summary>
    Blue,

    /// <summary>Reboot (even in bulk), reset (forced reset), purge: yellow on a light background, like the other power actions.</summary>
    Yellow,

    /// <summary>Maintenance (the wizard): navy.</summary>
    Navy,

    /// <summary>Migrate, move: light purple, distinct from Snapshot.</summary>
    Violet,

    /// <summary>Snapshot menu, from lightest to heaviest: "Delete the latest", white background.</summary>
    Pale,

    /// <summary>Snapshot menu: "Roll back to the latest", slightly gray background.</summary>
    Grey,

    /// <summary>Snapshot menu: "Roll back to the latest, then delete", medium-dark gray, white text.</summary>
    Slate,

    /// <summary>Force stop (cuts the power): solid red, white text, stronger than the red.</summary>
    Force,

    /// <summary>Reset (hardware reset): solid yellow, white text, as strong as Force stop.</summary>
    ForceYellow
}

/// <summary>
///     Single table of action colors, the same everywhere: the verb of a
///     button gives its color, its classes (act-*, proxmox.css) and that of its confirmation button. Checked on every page by
///     ActionColorsTests.
/// </summary>
public static class ActionTones
{
    /// <summary>Verbs (one or more words) recognized at the start of a button or menu entry label, and their color.</summary>
    public static IReadOnlyDictionary<string, ActionTone> Verbs { get; } = new Dictionary<string, ActionTone>(StringComparer.Ordinal)
    {
        ["Démarrer"] = ActionTone.Green,
        ["Activer"] = ActionTone.Green,
        ["Récupérer"] = ActionTone.Yellow,
        ["Nettoyer"] = ActionTone.Green,
        ["Éteindre"] = ActionTone.Red,
        ["Arrêter"] = ActionTone.Red,
        ["Forcer"] = ActionTone.Red,
        ["Forcer l'arrêt"] = ActionTone.Force,
        ["Forcer l’arrêt"] = ActionTone.Force,
        ["Forcer le redémarrage"] = ActionTone.Yellow,
        ["Évacuer"] = ActionTone.Red,
        ["Supprimer"] = ActionTone.Red,
        ["Redémarrer"] = ActionTone.Yellow,
        ["Aligner"] = ActionTone.Yellow,
        ["Vérifier"] = ActionTone.Blue,
        ["Exporter"] = ActionTone.Blue,
        ["Importer"] = ActionTone.Blue,
        ["Charger les données de démo"] = ActionTone.Green,
        ["Remplacer toute la base"] = ActionTone.Force,
        ["Mettre à jour"] = ActionTone.Blue,
        ["Appliquer"] = ActionTone.Blue,
        ["Désactiver"] = ActionTone.Yellow,
        ["Réactiver"] = ActionTone.Green,
        ["Renouveler"] = ActionTone.Blue,
        ["Ajouter à une tâche de sauvegarde"] = ActionTone.Blue,
        ["Sauvegarder maintenant"] = ActionTone.Blue,
        ["Réinitialiser"] = ActionTone.ForceYellow,
        ["Rééquilibrer"] = ActionTone.Green,
        ["Terminer"] = ActionTone.Green,
        ["Déverrouiller"] = ActionTone.Yellow,
        ["Renommer"] = ActionTone.Blue,
        ["Modifier"] = ActionTone.Blue,
        ["Rebrancher"] = ActionTone.Green,
        ["Débrancher"] = ActionTone.Red,
        ["Purger"] = ActionTone.Yellow,
        ["Régler"] = ActionTone.Blue,
        ["Maintenance"] = ActionTone.Navy,
        ["Migrer"] = ActionTone.Violet,
        ["Relancer par migration"] = ActionTone.Violet,
        ["Déplacer"] = ActionTone.Neutral,
        ["Snapshot"] = ActionTone.Neutral,
        ["Supprimer le dernier"] = ActionTone.Pale,
        ["Revenir au dernier"] = ActionTone.Grey,
        ["Revenir au dernier, puis supprimer"] = ActionTone.Slate,
        ["Revenir au dernier de chacune, puis supprimer"] = ActionTone.Slate
    };

    /// <summary>
    ///     Color of a label based on the verb that opens it, one or more words long ("Redémarrer les 12 VM": yellow, "Mettre à jour (3)":
    ///     blue; "Mettre sous HA": none); null: not an action of the table.
    /// </summary>
    public static ActionTone? OfLabel(string? label)
    {
        var text = (label ?? "").Trim();
        foreach (var (verb, tone) in Verbs.OrderByDescending(v => v.Key.Length))
        {
            if (text.StartsWith(verb, StringComparison.Ordinal) && (text.Length == verb.Length || text[verb.Length] is ' ' or '…' or '\u00A0'))
                return tone;
        }

        return null;
    }

    public static ActionTone Of(PowerAction action) => action switch
    {
        PowerAction.Start => ActionTone.Green,
        PowerAction.Reboot => ActionTone.Yellow,
        PowerAction.Reset => ActionTone.ForceYellow,
        PowerAction.Suspend or PowerAction.Resume => ActionTone.Neutral,
        PowerAction.Stop => ActionTone.Force,
        _ => ActionTone.Red
    };

    /// <summary>Color of a Docker action, the same as its VM counterpart (force restart: like reset).</summary>
    public static ActionTone Of(DockerAction action) => action switch
    {
        DockerAction.Start => ActionTone.Green,
        DockerAction.Restart or DockerAction.ForceRestart => ActionTone.Yellow,
        DockerAction.Update => ActionTone.Blue,
        DockerAction.Kill => ActionTone.Force,
        _ => ActionTone.Red
    };

    /// <summary>CSS class of a power action (shortcut for Css(Of(action))).</summary>
    public static string Css(PowerAction action) => Css(Of(action));

    /// <summary>CSS class of a Docker action.</summary>
    public static string Css(DockerAction action) => Css(Of(action));

    /// <summary>CSS class of a Docker "⋯" menu entry: Force stop is red there (text, background on hover), not solid red as soon as it opens.</summary>
    public static string MenuCss(DockerAction action) => action == DockerAction.Kill ? Css(ActionTone.Red) : Css(action);

    /// <summary>CSS class of a button or menu entry (proxmox.css).</summary>
    public static string Css(ActionTone tone) => tone switch
    {
        ActionTone.Green => "act-green",
        ActionTone.Red => "act-red",
        ActionTone.Blue => "act-blue",
        ActionTone.Yellow => "act-yellow",
        ActionTone.Navy => "act-navy",
        ActionTone.Violet => "act-violet",
        ActionTone.Pale => "act-pale",
        ActionTone.Grey => "act-grey",
        ActionTone.Slate => "act-slate",
        ActionTone.Force => "act-force",
        ActionTone.ForceYellow => "act-force-yellow",
        _ => "act-neutral"
    };

    /// <summary>Button that validates the confirmation of the action: green, red, blue or yellow.</summary>
    public static string ConfirmButton(ActionTone tone) => tone switch
    {
        ActionTone.Green => "btn-success",
        ActionTone.Red or ActionTone.Force => "btn-danger",
        ActionTone.Yellow or ActionTone.ForceYellow => "btn-warning",
        _ => "btn-primary"
    };
}
