using System.Globalization;
using Entities.Models;
using Entities.Services;
using static Entities.Localization.Text;

namespace Wilco.Pages.Datacenters;

/// <summary>One line of an options card: label, value in words, and the Proxmox default when the value differs from it (otherwise
/// null).</summary>
public sealed record ClusterOptionRow(string Label, string Value, string? Default);

/// <summary>
///     Cluster options in words (Options tab of a datacenter page and its windows): titles and sentences of the seven groups, Proxmox
///     values translated, lines of each card with the default under what changes.
/// </summary>
public static class ClusterOptionsText
{
    /// <summary>Scope of the options, under the tab title: "this node" for a standalone node, never "the 1 nodes".</summary>
    public static string Scope(int nodeCount) => nodeCount == 1
        ? T("Lues dans Proxmox (datacenter.cfg), valables pour ce nœud")
        : T("Lues dans Proxmox (datacenter.cfg), valables pour les {0}", Words.N(nodeCount, T("nœud"), T("nœuds")));

    /// <summary>Tab counter: "1 group of 7 differs from the default", agreement follows the number.</summary>
    public static string Differing(int count) => count == 1
        ? T("1 groupe sur 7 différent du défaut")
        : T("{0} sur 7 différents du défaut", Words.N(count, T("groupe"), T("groupes")));

    public static string Title(ClusterOptionsGroup group) => group switch
    {
        ClusterOptionsGroup.Migration => T("Migration"),
        ClusterOptionsGroup.Bandwidth => T("Débits"),
        ClusterOptionsGroup.Ha => "HA",
        ClusterOptionsGroup.NextId => T("Numéros de VM"),
        ClusterOptionsGroup.Tags => T("Étiquettes"),
        ClusterOptionsGroup.Console => T("Console et clavier"),
        _ => T("Divers")
    };

    public static string Icon(ClusterOptionsGroup group) => group switch
    {
        ClusterOptionsGroup.Migration => "bi-arrow-left-right",
        ClusterOptionsGroup.Bandwidth => "bi-speedometer2",
        ClusterOptionsGroup.Ha => "bi-shield-check",
        ClusterOptionsGroup.NextId => "bi-123",
        ClusterOptionsGroup.Tags => "bi-tags",
        ClusterOptionsGroup.Console => "bi-terminal",
        _ => "bi-sliders"
    };

    /// <summary>Card sentence.</summary>
    public static string Hint(ClusterOptionsGroup group) => group switch
    {
        ClusterOptionsGroup.Migration => T("Chiffrement et chemin des migrations en direct."),
        ClusterOptionsGroup.Bandwidth => T("Plafonne le débit des opérations lourdes, par type."),
        ClusterOptionsGroup.Ha => T("Ce que HA fait des VM quand un hôte s'arrête."),
        ClusterOptionsGroup.NextId => T("Plage où Proxmox propose le prochain numéro libre."),
        ClusterOptionsGroup.Tags => T("Affichage des étiquettes, et qui peut en créer."),
        ClusterOptionsGroup.Console => T("Visionneuse et clavier des consoles de VM."),
        _ => T("Mails, adresses MAC et rythme des démarrages en masse.")
    };

    /// <summary>"What it changes" of the window, on one line.</summary>
    public static string Effect(ClusterOptionsGroup group) => group switch
    {
        ClusterOptionsGroup.Migration => T("Chiffrement et chemin des migrations en direct des VM entre nœuds, réseau de la réplication."),
        ClusterOptionsGroup.Bandwidth => T("Plafonne le débit des opérations lourdes ; vide, c'est sans limite."),
        ClusterOptionsGroup.Ha => T("Ce que HA fait des VM quand un hôte s'arrête proprement (pas en panne)."),
        ClusterOptionsGroup.NextId => T("Proxmox et {app} proposent le prochain numéro libre dans cette plage."),
        ClusterOptionsGroup.Tags => T("Comment Proxmox affiche les étiquettes, et qui peut en créer."),
        ClusterOptionsGroup.Console => T("Visionneuse proposée dans Proxmox et clavier des consoles de VM."),
        _ => T("Adresse d'envoi des mails, préfixe des adresses MAC, démarrages à la fois et proxy HTTP de Proxmox.")
    };

    public static string MigrationType(string? type) => type == "insecure" ? T("Non sécurisée") : T("Sécurisée (SSH)");

    public static string Network(string? network) => string.IsNullOrWhiteSpace(network) ? T("réseau du cluster") : network;

    public static string ReplicationNetwork(string? network) => string.IsNullOrWhiteSpace(network) ? T("celui des migrations") : network;

    public static string CrsMode(string? mode) => mode switch
    {
        "static" => T("CPU et RAM réservés"),
        "dynamic" => T("Charge réelle"),
        null or "" or "basic" => T("Nombre de VM"),
        _ => mode
    };

    public static string CrsModeHint(string? mode) => mode switch
    {
        "static" => T("Choisit le nœud d'après le CPU et la RAM donnés aux VM."),
        "dynamic" => T("Choisit le nœud d'après la charge mesurée (Proxmox 9.1 ou plus)."),
        _ => T("Choisit le nœud qui a le moins de VM HA.")
    };

    public static string Limit(long? kib) =>
        ClusterConfigRules.ToMegabytes(kib) is { } megabytes
            ? megabytes == 0 ? T("< 0,1 Mo/s") : T("{0} Mo/s", megabytes.ToString("0.#", CultureInfo.CurrentCulture))
            : T("sans limite");

    public static string ShutdownPolicy(string? policy) => (policy ?? ClusterOptionsRules.DefaultShutdownPolicy) switch
    {
        "migrate" => T("Migrer"),
        "failover" => T("Basculer"),
        "freeze" => T("Geler"),
        "conditional" => T("Conditionnelle"),
        var other => other
    };

    public static string ShutdownPolicyHint(string? policy) => (policy ?? ClusterOptionsRules.DefaultShutdownPolicy) switch
    {
        "migrate" => T("Migrer : les VM HA partent sur un autre nœud avant l'arrêt, et reviennent après le redémarrage."),
        "failover" => T("Basculer : les VM HA arrêtées repartent ailleurs si l'hôte ne revient pas."),
        "freeze" => T("Geler : les VM HA restent sur l'hôte, arrêtées, jusqu'à son retour."),
        _ => T("Conditionnelle : geler au redémarrage, basculer à l'arrêt.")
    };

    public static string Fencing(string? fencing) => (fencing ?? ClusterOptionsRules.DefaultFencing) switch
    {
        "hardware" => T("Matérielle"),
        "both" => T("Watchdog et matérielle"),
        "watchdog" => "Watchdog",
        var other => other
    };

    public static string Rebalance(bool? on) => on is true ? T("rééquilibrage") : T("sans rééquilibrage");

    public static string Id(int? id, int defaultId) => (id ?? defaultId).ToString("N0", CultureInfo.CurrentCulture);

    public static string TagShape(string? shape) => (shape ?? ClusterOptionsRules.DefaultTagShape) switch
    {
        "full" => T("Pleine"),
        "dense" => T("Dense"),
        "none" => T("Aucune"),
        "circle" => T("Ronde"),
        var other => other
    };

    public static string TagOrdering(string? ordering) => ordering == "config" ? T("Comme saisi") : T("Alphabétique");

    public static string UserTagAllow(string? allow) => (allow ?? ClusterOptionsRules.DefaultUserTagAllow) switch
    {
        "existing" => T("Étiquettes existantes"),
        "list" => T("Liste permise"),
        "none" => T("Personne"),
        "free" => T("Tout le monde"),
        var other => other
    };

    public static string Console(string? console) => console switch
    {
        "html5" => T("HTML5 (noVNC)"),
        "xtermjs" => "xterm.js",
        "vv" => "SPICE",
        "applet" => "Applet",
        null or "" => T("Automatique"),
        var other => other
    };

    public static string Keyboard(string? keyboard) => string.IsNullOrWhiteSpace(keyboard) ? T("Automatique") : keyboard;

    public static string Tags(IReadOnlyList<string> tags) => tags.Count == 0 ? T("aucune") : string.Join(' ', tags);

    /// <summary>Lines of a group's card; the default is only given under a value that differs from it.</summary>
    public static IReadOnlyList<ClusterOptionRow> Rows(ClusterOptionsValues values, ClusterOptionsGroup group)
    {
        var n = ClusterOptionsRules.Normalized(values);
        return group switch
        {
            ClusterOptionsGroup.Migration =>
            [
                new(T("Type"), MigrationType(values.MigrationType), n.MigrationType is null ? null : MigrationType(null)),
                new(T("Réseau"), Network(values.MigrationNetwork), n.MigrationNetwork is null ? null : Network(null)),
                new(T("Réplication"), ReplicationNetwork(values.ReplicationNetwork), n.ReplicationNetwork is null ? null : ReplicationNetwork(null))
            ],
            ClusterOptionsGroup.Bandwidth =>
            [
                Bw(T("Par défaut"), values.BwDefault), Bw(T("Migration"), values.BwMigration), Bw(T("Déplacement de disque"), values.BwMove),
                Bw(T("Restauration"), values.BwRestore), Bw(T("Clone"), values.BwClone)
            ],
            ClusterOptionsGroup.Ha =>
            [
                new(T("Arrêt d'un hôte"), ShutdownPolicy(values.HaShutdownPolicy), n.HaShutdownPolicy is null ? null : ShutdownPolicy(null)),
                new(T("Placement"), CrsMode(values.CrsHa), n.CrsHa is null ? null : CrsMode(null)),
                new(T("Au démarrage d'une VM"), Rebalance(values.CrsRebalanceOnStart), n.CrsRebalanceOnStart is null ? null : Rebalance(null)),
                new(T("Isolation"), Fencing(values.Fencing), n.Fencing is null ? null : Fencing(null))
            ],
            ClusterOptionsGroup.NextId =>
            [
                new(T("Premier"), Id(values.NextIdLower, ClusterOptionsRules.DefaultNextIdLower),
                    n.NextIdLower is null ? null : Id(null, ClusterOptionsRules.DefaultNextIdLower)),
                new(T("Dernier"), Id(values.NextIdUpper, ClusterOptionsRules.DefaultNextIdUpper),
                    n.NextIdUpper is null ? null : Id(null, ClusterOptionsRules.DefaultNextIdUpper))
            ],
            ClusterOptionsGroup.Tags =>
            [
                new(T("Forme"), TagShape(values.TagShape), n.TagShape is null ? null : TagShape(null)),
                new(T("Ordre"), TagOrdering(values.TagOrdering), n.TagOrdering is null ? null : TagOrdering(null)),
                new(T("Déclarées"), Tags(values.RegisteredTags), values.RegisteredTags.Count == 0 ? null : Tags([])),
                new(T("Création"), UserTagAllow(values.UserTagAllow), n.UserTagAllow is null ? null : UserTagAllow(null))
            ],
            ClusterOptionsGroup.Console =>
            [
                new(T("Console"), Console(values.Console), n.Console is null ? null : Console(null)),
                new(T("Clavier"), Keyboard(values.Keyboard), n.Keyboard is null ? null : Keyboard(null))
            ],
            _ =>
            [
                new(T("Expéditeur des mails"), values.EmailFrom ?? T("root@nom de l'hôte"), n.EmailFrom is null ? null : T("root@nom de l'hôte")),
                new(T("Préfixe MAC"), values.MacPrefix ?? ClusterOptionsRules.DefaultMacPrefix, n.MacPrefix is null ? null : ClusterOptionsRules.DefaultMacPrefix),
                new(T("Tâches en parallèle"), (values.MaxWorkers ?? ClusterOptionsRules.DefaultMaxWorkers).ToString(CultureInfo.CurrentCulture),
                    n.MaxWorkers is null ? null : ClusterOptionsRules.DefaultMaxWorkers.ToString(CultureInfo.CurrentCulture)),
                new(T("Notes"), values.Description is { Length: > 0 } notes ? notes.Split('\n')[0] : T("aucune"), null),
                new(T("Proxy HTTP"), values.HttpProxy ?? T("sans"), n.HttpProxy is null ? null : T("sans"))
            ]
        };

        static ClusterOptionRow Bw(string label, long? kib) => new(label, Limit(kib), kib is > 0 ? Limit(null) : null);
    }
}
