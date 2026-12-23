using Entities.Models;
using Entities.Services;

namespace Entities.Settings;

/// <summary>
///     Versions and vulnerabilities (Reports › Vulnerabilities and Installed, VM page › Software): databases read online (OSV,
///     endoflife.date), their timeout, the time they are read again, the severity thresholds, the margin of the advised version, what is
///     ignored.
/// </summary>
public static class FaillesSettings
{
    public static readonly SettingDefinition OsvUrl = new(
        "operations.failles.osv", SettingGroups.Operations, "Failles : base OSV",
        "Adresse de l'API de la base des failles OSV (gratuite, sans clé), lue chaque nuit pour les paquets et logiciels des VM.",
        SettingType.Text, "https://api.osv.dev", Max: 200, Order: 103);

    public static readonly SettingDefinition OsvSite = new(
        "operations.failles.osv-site", SettingGroups.Operations, "Failles : site OSV",
        "Adresse du site d'OSV ouvert par le lien « OSV » d'une faille.",
        SettingType.Text, "https://osv.dev", Max: 200, Public: true, Order: 103);

    public static readonly SettingDefinition EndOfLifeUrl = new(
        "operations.failles.fin-de-support", SettingGroups.Operations, "Failles : base des fins de support",
        "Adresse d'endoflife.date (fin de support de chaque version, version conseillée).",
        SettingType.Text, "https://endoflife.date", Max: 200, Order: 103);

    public static readonly SettingDefinition MsrcUrl = new(
        "operations.failles.msrc", SettingGroups.Operations, "Failles : base MSRC",
        "Adresse de l'API des mises à jour de sécurité de Microsoft (CVRF, gratuite, sans clé), lue chaque nuit pour les VM Windows : failles des KB manquantes.",
        SettingType.Text, "https://api.msrc.microsoft.com", Max: 200, Order: 103);

    public static readonly SettingDefinition KevUrl = new(
        "operations.failles.kev", SettingGroups.Operations, "Failles : base KEV",
        "Adresse de la liste KEV de la CISA (failles utilisées dans des attaques ailleurs, gratuite, sans clé), relue chaque nuit : « attaques connues » et tri « Risque réel ».",
        SettingType.Text, "https://www.cisa.gov/sites/default/files/feeds/known_exploited_vulnerabilities.json", Max: 200, Order: 103);

    public static readonly SettingDefinition EpssUrl = new(
        "operations.failles.epss", SettingGroups.Operations, "Failles : base EPSS",
        "Adresse de l'API EPSS de FIRST (probabilité d'exploitation de chaque CVE, gratuite, sans clé), demandée par paquets de 100 CVE chaque nuit.",
        SettingType.Text, "https://api.first.org/data/v1/epss", Max: 200, Order: 103);

    public static readonly SettingDefinition DebianTrackerUrl = new(
        "operations.failles.debian", SettingGroups.Operations, "Failles : traqueur Debian",
        "Adresse du traqueur de sécurité Debian (gratuit, sans clé), lu chaque nuit : failles sans correctif publié, mineures ou non concernées ; vide : pas lu.",
        SettingType.Text, "https://security-tracker.debian.org/tracker", Max: 200, Order: 103);

    public static readonly SettingDefinition InternalHosts = new(
        "operations.failles.hotes-internes", SettingGroups.Operations, "Failles : hôtes internes permis",
        "Noms d'hôtes des bases joints même sur une adresse refusée aux sorties (boucle, lien local), séparés par des virgules ; tout autre nom de ce genre est refusé.",
        SettingType.Text, "fake-services", Max: 200, Order: 103);

    public static readonly SettingDefinition DebianTrackerSite = new(
        "operations.failles.debian-site", SettingGroups.Operations, "Failles : site du traqueur Debian",
        "Adresse du traqueur ouvert par le lien « Debian » d'une faille.",
        SettingType.Text, "https://security-tracker.debian.org/tracker", Max: 200, Public: true, Order: 103);

    public static readonly SettingDefinition DebianTrackerTimeoutSeconds = new(
        "operations.failles.debian-delai", SettingGroups.Operations, "Failles : délai du traqueur Debian",
        "Attente du fichier du traqueur Debian (≈ 90 Mo) ; au-delà, la dernière lecture est gardée, datée.",
        SettingType.Integer, "180", Min: 10, Max: 900, Unit: "s", Order: 103);

    public static readonly SettingDefinition DebianTrackerMaxMegabytes = new(
        "operations.failles.debian-taille", SettingGroups.Operations, "Failles : taille du traqueur Debian",
        "Taille au plus du fichier du traqueur Debian ; au-delà, il n'est pas lu.",
        SettingType.Integer, "400", Min: 50, Max: 2000, Unit: "Mo", Order: 103);

    public static readonly SettingDefinition MuteDays = new(
        "operations.failles.sourdine", SettingGroups.Operations, "Failles : revue d'une sourdine",
        "Date de revue proposée d'une faille ou d'un paquet mis en sourdine ; passé la revue, la faille revient dans le compte.",
        SettingType.Integer, "90", Min: 1, Max: 365, Unit: "jours", Public: true, Order: 105);

    public static readonly SettingDefinition MuteMaxDays = new(
        "operations.failles.sourdine-max", SettingGroups.Operations, "Failles : sourdine au plus",
        "Date de revue la plus lointaine d'une mise en sourdine.",
        SettingType.Integer, "365", Min: 1, Max: 1825, Unit: "jours", Public: true, Order: 105);

    public static readonly SettingDefinition TimeoutSeconds = new(
        "operations.failles.delai", SettingGroups.Operations, "Failles : délai d'une base",
        "Attente d'une réponse d'OSV ou d'endoflife.date ; au-delà, la dernière lecture est gardée, datée.",
        SettingType.Integer, "20", Min: 2, Max: 300, Unit: "s", Order: 103);

    public static readonly SettingDefinition Hour = new(
        "operations.failles.heure", SettingGroups.Operations, "Failles : heure de la relecture",
        "Heure de la relecture des failles et des fins de support, chaque nuit ; une nouvelle VM est relue dans la minute.",
        SettingType.Integer, "4", Min: 0, Max: 23, Unit: "h", Order: 103);

    public static readonly SettingDefinition Critical = new(
        "operations.failles.critique", SettingGroups.Operations, "Failles : critique dès",
        "Score CVSS à partir duquel une faille est critique.",
        SettingType.Decimal, "9", Min: 0.1, Max: 10, Order: 104);

    public static readonly SettingDefinition High = new(
        "operations.failles.haute", SettingGroups.Operations, "Failles : haute dès",
        "Score CVSS à partir duquel une faille est haute.",
        SettingType.Decimal, "7", Min: 0.1, Max: 10, Order: 104);

    public static readonly SettingDefinition Medium = new(
        "operations.failles.moyenne", SettingGroups.Operations, "Failles : moyenne dès",
        "Score CVSS à partir duquel une faille est moyenne ; en dessous, basse.",
        SettingType.Decimal, "4", Min: 0.1, Max: 10, Order: 104);

    public static readonly SettingDefinition MarginMonths = new(
        "operations.failles.marge", SettingGroups.Operations, "Failles : marge de la version conseillée",
        "« Que faire » conseille la plus ancienne version encore suivie au moins ce nombre de mois.",
        SettingType.Integer, "6", Min: 0, Max: 60, Unit: "mois", Public: true, Order: 104);

    public static readonly SettingDefinition OsWarnDays = new(
        "operations.failles.os-fin-proche", SettingGroups.Operations, "Failles : fin de support du système proche",
        "Un système ou un logiciel dont le support cesse dans ce nombre de jours porte « fin de support dans N jours » (0 : jamais), partout (Failles, fiche VM, Inventaire).",
        SettingType.Integer, "90", Min: 0, Max: 730, Unit: "jours", Public: true, Order: 104);

    public static readonly SettingDefinition OsLocalDates = new(
        "operations.failles.os-dates", SettingGroups.Operations, "Failles : fins de support locales",
        "Fins de support des systèmes qu'endoflife.date ne suit pas (pfSense, TrueNAS CORE, Windows 7 à 10) : « produit branche date » ou « produit branche fini », séparés par « ; ».",
        SettingType.Text, OsSupportTable.Default, Max: 1000, Order: 105);

    public static readonly SettingDefinition OwnSupport = new(
        "operations.failles.support-propre", SettingGroups.Operations, "Failles : support propre des paquets",
        "Logiciels dont la fin de support compte même installés par la distribution (sinon : « suit le système »), séparés par des virgules.",
        SettingType.Text, VulnerabilityRules.DefaultOwnSupport, Max: 400, Order: 105);

    public static readonly SettingDefinition Ignored = new(
        "operations.failles.ignores", SettingGroups.Operations, "Failles : paquets ignorés",
        "Paquets dont les failles ne sont pas lues (« linux-* » : le noyau, suivi par Mises à jour), séparés par des virgules.",
        SettingType.Text, VulnerabilityRules.DefaultIgnored, Max: 400, Order: 105);

    public static readonly SettingDefinition MaxDetails = new(
        "operations.failles.fiches", SettingGroups.Operations, "Failles : fiches lues par passage",
        "Fiches de failles lues au plus à chaque passage (une fois lue, une fiche est gardée) ; le reste l'est au passage suivant.",
        SettingType.Integer, "3000", Min: 100, Max: 50000, Unit: "failles", Order: 105);

    public static readonly SettingDefinition Parallel = new(
        "operations.failles.simultanees", SettingGroups.Operations, "Failles : fiches lues à la fois",
        "Fiches de failles demandées en même temps à OSV.",
        SettingType.Integer, "8", Min: 1, Max: 32, Unit: "failles", Order: 105);

    public static readonly SettingDefinition ShortList = new(
        "operations.failles.liste-courte", SettingGroups.Operations, "Failles : lignes de la liste courte",
        "Failles montrées au plus sous les attaques connues, dans la fiche VM et le rapport Failles ; toutes dans « Plus de détail ».",
        SettingType.Integer, "50", Min: 5, Max: 500, Unit: "failles", Public: true, Order: 105);

    public static readonly SettingDefinition CreatorsEntries = new(
        "operations.failles.createurs-entrees", SettingGroups.Operations, "Failles : entrées du journal lues pour « Mes VM »",
        "Entrées du journal d'audit (créations et suppressions de VM, les plus récentes) lues au plus pour retrouver les VM créées par la personne ; au-delà, les plus anciennes n'ont plus de créateur connu.",
        SettingType.Integer, "20000", Min: 1000, Max: 200000, Unit: "entrées", Order: 106);
}
