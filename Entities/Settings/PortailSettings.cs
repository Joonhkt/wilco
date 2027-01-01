using Entities.Models;

namespace Entities.Settings;

/// <summary>Client portal: view pushed by the core and client requests (Settings › Security).</summary>
public static class PortailSettings
{
    public static readonly SettingDefinition PushIntervalSeconds = new(
        "securite.portail.poussee", SettingGroups.Security, "Poussée vers le portail",
        "Intervalle entre deux envois de la vue des clients au portail ; les demandes des clients remontent au même rythme.",
        SettingType.Integer, "2", Min: 1, Max: 60, Unit: "s", Order: 430);

    public static readonly SettingDefinition FullPushMinutes = new(
        "securite.portail.vue-complete", SettingGroups.Security, "Vue complète vers le portail",
        "Même sans changement, la vue entière repart au portail au plus tard après ce délai (« Allumé depuis » reste à jour).",
        SettingType.Integer, "10", Min: 1, Max: 1440, Unit: "min", Order: 432);

    public static readonly SettingDefinition RequestValidityMinutes = new(
        "securite.portail.validite-demande", SettingGroups.Security, "Validité d'une demande du portail",
        "Une demande d'un client plus ancienne (lien coupé trop longtemps) est refusée plutôt qu'exécutée en retard.",
        SettingType.Integer, "10", Min: 1, Max: 1440, Unit: "min", Order: 435);

    public static readonly SettingDefinition AllowedGestures = new(
        "securite.portail.gestes", SettingGroups.Security, "Gestes permis aux clients",
        "Gestes qu'un client peut demander depuis le portail ; rien de coché : aucun. Un connecteur distant lit le sien, vide par défaut.",
        SettingType.MultiChoice, "demarrer,arreter,redemarrer",
        Choices:
        [
            new SettingChoice("demarrer", "Démarrer"), new SettingChoice("arreter", "Arrêter"), new SettingChoice("redemarrer", "Redémarrer"),
            new SettingChoice("redemarrerservice", "Redémarrer un service"), new SettingChoice("restaurer", "Restaurer une sauvegarde")
        ], Order: 440);

    public static readonly SettingDefinition BackupsShown = new(
        "securite.portail.sauvegardes", SettingGroups.Security, "Sauvegardes montrées aux clients",
        "Nombre de sauvegardes récentes de chaque serveur que le portail montre (et que le client peut restaurer).",
        SettingType.Integer, "5", Min: 1, Max: 20, Order: 441);

    public static readonly SettingDefinition CapacityMinutes = new(
        "securite.portail.capacite", SettingGroups.Security, "Relecture de la capacité des serveurs",
        "CPU max et RAM max sur 24 h et sur 30 jours de chaque serveur montré au portail : relus au plus à ce rythme, jamais à chaque vue.",
        SettingType.Integer, "60", Min: 10, Max: 1440, Unit: "min", Order: 443);

    public static readonly SettingDefinition MessageKilobytes = new(
        "securite.portail.taille-message", SettingGroups.Security, "Taille d'un message vers le portail",
        "Au-delà, la vue des clients part en plusieurs messages (par clients entiers) ; un client trop gros seul perd ses courbes puis ses sauvegardes anciennes, et l'État de {app} le signale. Le portail refuse tout message de plus de 4096 Ko.",
        SettingType.Integer, "3072", Min: 256, Max: 4096, Unit: "Ko", Order: 443);

    public static readonly SettingDefinition CreationMinutes = new(
        "securite.portail.creation", SettingGroups.Security, "Relecture de la date de création des serveurs",
        "Le portail ne propose que les sauvegardes faites depuis la création du serveur (n° de VM repris) : date relue au plus à ce rythme, et dès que le serveur change de nom ou de pool.",
        SettingType.Integer, "30", Min: 5, Max: 1440, Unit: "min", Order: 443);

    public static readonly SettingDefinition RestoreStopSeconds = new(
        "securite.portail.restauration-arret", SettingGroups.Security, "Attente de l'arrêt avant une restauration sur place",
        "Une restauration sur place arrête d'abord le serveur (le geste « Arrêter » doit être permis aussi) ; s'il n'est pas arrêté après ce délai, la demande échoue et rien n'est restauré.",
        SettingType.Integer, "120", Min: 10, Max: 900, Unit: "s", Order: 441);

    public static readonly SettingDefinition LinkCertificateDays = new(
        "securite.portail.certificat-jours", SettingGroups.Security, "Certificats du lien du portail",
        "Durée des certificats du lien entre le cœur et le portail, émis par l'AC interne du cœur ; réémis seuls quand il en reste moins d'un tiers.",
        SettingType.Integer, "365", Min: 30, Max: 825, Unit: "jours", Order: 442);

    // Client directory (Entra External ID): created by wilco (tenant, "Wilco Portail" application, user flows, groups).

    public static readonly SettingDefinition DirectorySubscription = new(
        "securite.portail.annuaire.abonnement", SettingGroups.Security, "Annuaire des clients : abonnement Azure",
        "Identifiant de l'abonnement Azure où {app} crée l'annuaire des clients du portail.",
        SettingType.Text, "", Max: 64, Order: 450);

    public static readonly SettingDefinition DirectoryResourceGroup = new(
        "securite.portail.annuaire.groupe", SettingGroups.Security, "Annuaire des clients : groupe de ressources",
        "Groupe de ressources de l'abonnement qui porte l'annuaire ; {app} le crée s'il manque.",
        SettingType.Text, "rg-wilco-clients", Max: 90, Order: 451);

    public static readonly SettingDefinition DirectoryName = new(
        "securite.portail.annuaire.nom", SettingGroups.Security, "Annuaire des clients : nom",
        "Nom du locataire créé (minuscules et chiffres) : la connexion des clients passe par <nom>.ciamlogin.com.",
        SettingType.Text, "", Max: 26, Order: 452);

    public static readonly SettingDefinition DirectoryLocation = new(
        "securite.portail.annuaire.region", SettingGroups.Security, "Annuaire des clients : emplacement des données",
        "Où Microsoft garde les comptes des clients ; ne change plus une fois l'annuaire créé.",
        SettingType.Choice, "Europe",
        Choices: [new SettingChoice("Europe", "Europe"), new SettingChoice("United States", "États-Unis"), new SettingChoice("Asia Pacific", "Asie-Pacifique"), new SettingChoice("Australia", "Australie")],
        Order: 453);

    public static readonly SettingDefinition DirectoryCountry = new(
        "securite.portail.annuaire.pays", SettingGroups.Security, "Annuaire des clients : pays",
        "Pays du locataire (code à deux lettres, BE, FR…).",
        SettingType.Text, "", Max: 2, Order: 454);

    public static readonly SettingDefinition DirectoryPortalHost = new(
        "securite.portail.annuaire.hote", SettingGroups.Security, "Annuaire des clients : adresse du portail",
        "Nom d'hôte public du portail client (portail.example.com) : les adresses de retour de la connexion en dépendent.",
        SettingType.Text, "", Max: 253, Order: 455);

    public static readonly SettingDefinition DirectorySecretDays = new(
        "securite.portail.annuaire.secret-jours", SettingGroups.Security, "Annuaire des clients : durée du secret",
        "Durée du secret de l'application du portail, rangé au coffre ; un renouvellement en crée un nouveau et retire l'ancien.",
        SettingType.Integer, "180", Min: 30, Max: 730, Unit: "jours", Order: 456);

    public static readonly SettingDefinition DirectoryOldSecretHours = new(
        "securite.portail.annuaire.ancien-secret", SettingGroups.Security, "Annuaire des clients : ancien secret gardé",
        "Après un renouvellement, l'ancien secret reste valable ce temps-là (le portail reçoit le nouveau sans coupure), puis il est retiré.",
        SettingType.Integer, "24", Min: 1, Max: 168, Unit: "h", Order: 456);

    public static readonly SettingDefinition DirectorySecretWarningDays = new(
        "securite.portail.annuaire.alerte-jours", SettingGroups.Security, "Annuaire des clients : alerte avant l'échéance du secret",
        "La Santé prévient ce nombre de jours avant la fin du secret de l'application du portail (critique une fois expiré).",
        SettingType.Integer, "30", Min: 1, Max: 180, Unit: "jours", Order: 456);

    public static readonly SettingDefinition DirectorySignInClient = new(
        "securite.portail.annuaire.client-connexion", SettingGroups.Security, "Annuaire des clients : application de connexion",
        "Application publique de Microsoft qui sert à la connexion de l'opérateur (code d'appareil) ; par défaut celle d'Azure CLI, rien à créer dans Azure.",
        SettingType.Text, "04b07795-8ddb-461a-bbee-02f9e1bf7b46", Max: 36, Order: 457);

    // Portal screens: pushed with the views (the portal has no environment file), never read by it by hand.

    public static readonly SettingDefinition ScreenAlertPercent = new(
        "securite.portail.ecrans.seuil-alerte", SettingGroups.Security, "Écrans du portail : seuil d'alerte",
        "CPU, mémoire ou disque d'un serveur au-delà de ce pourcentage : le client le voit en alerte sur le portail (sauf seuil propre au serveur).",
        SettingType.Integer, "90", Min: 1, Max: 100, Unit: "%", Order: 460);

    public static readonly SettingDefinition ScreenStaleSeconds = new(
        "securite.portail.ecrans.donnees-anciennes", SettingGroups.Security, "Écrans du portail : âge des données",
        "Au-delà de cet âge sans nouvelle vue du cœur, le portail dit à ses clients que les données sont anciennes.",
        SettingType.Integer, "30", Min: 1, Max: 86400, Unit: "s", Order: 461);

    // Portal on a host other than the stack's (old PORTAIL_SYNC_URL and PORTAIL_EMPREINTE): empty, the stack's portal is reached.

    public static readonly SettingDefinition RemoteAddress = new(
        "securite.portail.adresse-distante", SettingGroups.Security, "Portail sur un autre hôte : adresse",
        "Adresse du lien du portail (wss://hôte:7424/sync) quand il n'est pas dans la même installation. Vide : le portail de l'installation. Vaut au prochain démarrage de l'API.",
        SettingType.Text, "", Max: 300, RequiresRestart: true, Order: 470);

    public static readonly SettingDefinition RemoteFingerprint = new(
        "securite.portail.empreinte-distante", SettingGroups.Security, "Portail sur un autre hôte : empreinte du certificat",
        "Empreinte SHA-256 du certificat du portail distant (séparées par des virgules s'il en change). Vide : celle de l'installation.",
        SettingType.Text, "", Max: 600, RequiresRestart: true, Order: 471);
}
