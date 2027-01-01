using System.Globalization;
using Entities.Models;
using Entities.Settings;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     Delays, intervals and limits moved out of the code to the Settings page (connection to Proxmox, task follow-up, console, API
///     rate, logs, interface): stable keys, group, default (the old hard-coded value), bounds, read by the interface and
///     restart required.
/// </summary>
[TestFixture]
public sealed class TimingSettingsTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Catalog_ShouldDeclareTheSettingWithItsGroupDefaultBoundsAndReaders", Catalog_ShouldDeclareTheSettingWithItsGroupDefaultBoundsAndReaders),
            ("Catalog_ShouldGiveEveryNumericSettingBoundsThatContainItsDefault", Catalog_ShouldGiveEveryNumericSettingBoundsThatContainItsDefault));

        // Key, group, default, min, max, public (read by the interface), restart required.
        void Catalog_ShouldDeclareTheSettingWithItsGroupDefaultBoundsAndReaders()
        {
            (string key, string group, string expected, double min, double max, bool isPublic, bool restart)[] table =
            [
                ("proxmox.delai.appel", SettingGroups.Proxmox, "20", 5, 300, false, false),
                ("proxmox.delai.test", SettingGroups.Proxmox, "15", 2, 120, false, false),
                ("proxmox.ajout.autre-wilco", SettingGroups.Proxmox, "24", 1, 720, false, false),
                ("proxmox.connexion.delai", SettingGroups.Proxmox, "10", 1, 60, false, true),
                ("proxmox.connexion.delai-secours", SettingGroups.Proxmox, "5", 1, 60, false, true),
                ("proxmox.secours.mise-a-l-ecart", SettingGroups.Proxmox, "30", 5, 3600, false, false),
                ("proxmox.secours.retour-principale", SettingGroups.Proxmox, "120", 10, 3600, true, false),
                ("proxmox.cache.ressources", SettingGroups.Proxmox, "4", 1, 60, false, false),
                ("proxmox.avance.fenetre", SettingGroups.Proxmox, "30", 0, 300, true, false),
                ("proxmox.cache.etat-cluster", SettingGroups.Proxmox, "30", 1, 600, false, false),
                ("taches.suivi.intervalle", SettingGroups.Jobs, "1500", 100, 10000, false, true),
                ("taches.suivi.echecs", SettingGroups.Jobs, "200", 10, 10000, false, false),
                ("taches.suivi.terminees", SettingGroups.Jobs, "200", 20, 5000, false, false),
                ("taches.ha.duree-max", SettingGroups.Jobs, "60", 5, 1440, false, false),
                ("taches.ha.refus", SettingGroups.Jobs, "3", 1, 60, false, false),
                ("taches.ha.journal-attente", SettingGroups.Jobs, "2", 1, 60, false, false),
                ("taches.liste.max", SettingGroups.Jobs, "300", 20, 20000, false, false),
                ("taches.liste.rafraichissement", SettingGroups.Jobs, "20", 5, 600, true, false),
                ("taches.journal.rafraichissement", SettingGroups.Jobs, "2", 1, 60, true, false),
                ("taches.sortie.lignes", SettingGroups.Jobs, "8", 5, 30, true, false),
                ("taches.bandeau.max", SettingGroups.Jobs, "30", 5, 200, true, false),
                ("taches.bandeau.recentes", SettingGroups.Jobs, "10", 0, 1440, true, false),
                ("taches.bandeau.lignes", SettingGroups.Jobs, "8", 1, 50, true, false),
                ("taches.bandeau.repli", SettingGroups.Jobs, "5", 0, 600, true, false),
                ("jobs.historique.retention", SettingGroups.Jobs, "90", 0, 36500, false, false),
                ("operations.arret.delai", SettingGroups.Operations, "180", 10, 3600, true, false),
                ("operations.agent.delai", SettingGroups.Operations, "5", 1, 60, false, false),
                ("operations.sauvegardes.delai-liste", SettingGroups.Operations, "120", 10, 900, false, false),
                ("operations.sauvegardes.cache-liste", SettingGroups.Operations, "30", 0, 600, false, false),
                ("securite.armement.code-essais", SettingGroups.Security, "3", 1, 10, false, false),
                ("securite.console.duree-max", SettingGroups.Security, "480", 1, 1440, false, false),
                ("securite.session.duree-secours", SettingGroups.Security, "60", 5, 1440, true, false),
                ("securite.session.relecture-roles", SettingGroups.Security, "5", 1, 60, true, false),
                ("securite.console.reverification", SettingGroups.Security, "300", 1, 3600, false, false),
                ("securite.console.validite-ouverture", SettingGroups.Security, "60", 10, 300, false, false),
                ("securite.console.delai-bascule", SettingGroups.Security, "8", 2, 60, false, false),
                ("securite.debit.lectures", SettingGroups.Security, "3000", 100, 100000, false, true),
                ("securite.debit.modifications", SettingGroups.Security, "300", 10, 10000, false, true),
                ("securite.debit.actions-groupees", SettingGroups.Security, "60", 5, 1000, false, true),
                ("securite.audit.page", SettingGroups.Security, "100", 10, 5000, true, false),
                ("notifications.delai", SettingGroups.Notifications, "12", 1, 120, false, false),
                ("notifications.journal.page-max", SettingGroups.Notifications, "500", 10, 5000, false, false),
                ("notifications.journal.page", SettingGroups.Notifications, "50", 10, 5000, true, false),
                ("interface.relecture.regroupement", SettingGroups.Interface, "800", 100, 10000, true, false),
                ("interface.vm.taches", SettingGroups.Interface, "100", 10, 500, false, false),
                ("interface.datacenter.taches", SettingGroups.Interface, "50", 5, 500, true, false),
                ("interface.rapports.relecture-apt", SettingGroups.Interface, "8", 1, 120, true, false),
                ("pilotage.historique.jours", SettingGroups.Pilotage, "90", 90, 366, false, false),
            ];
            var fautes = new List<string>();
            foreach (var (key, group, expected, min, max, isPublic, restart) in table)
                try { Catalog_ShouldDeclareTheSettingWithItsGroupDefaultBoundsAndReadersCas(key, group, expected, min, max, isPublic, restart); }
                catch (Exception ecart) when (Scenarios.EstUneFaute(ecart)) { fautes.Add($"({key}, {group}, {expected}, {min}, {max}, {isPublic}, {restart}) : {ecart.Message}"); }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void Catalog_ShouldGiveEveryNumericSettingBoundsThatContainItsDefault()
        {
            var wrong = SettingsCatalog.All
                .Where(d => d.Type is SettingType.Integer or SettingType.Decimal)
                .Where(d => d.Min is null || d.Max is null || SettingRules.Validate(d, d.Default) is not null)
                .Select(d => d.Key).ToList();

            Assert.That(wrong, Is.Empty, "chaque paramètre numérique a des bornes, et son défaut les respecte");
        }
    }

    private static void Catalog_ShouldDeclareTheSettingWithItsGroupDefaultBoundsAndReadersCas(string key, string group, string expected, double min, double max,
        bool isPublic, bool restart)
    {
        var definition = SettingsCatalog.Find(key);

        Assert.That(definition, Is.Not.Null, key);
        Assert.Multiple(() =>
        {
            Assert.That(definition!.Group, Is.EqualTo(group));
            Assert.That(definition.Type, Is.EqualTo(SettingType.Integer));
            Assert.That(definition.Default, Is.EqualTo(expected));
            Assert.That((definition.Min, definition.Max), Is.EqualTo(((double?)min, (double?)max)));
            Assert.That(SettingRules.Validate(definition, definition.Default), Is.Null, "le défaut respecte les bornes");
            Assert.That(SettingRules.Validate(definition, (max + 1).ToString(CultureInfo.InvariantCulture)), Is.Not.Null, "hors bornes");
            Assert.That(definition.Public, Is.EqualTo(isPublic), isPublic ? "lu par l'interface" : "lu par l'API seulement");
            Assert.That(definition.RequiresRestart, Is.EqualTo(restart), restart ? "lu au démarrage seulement" : "vaut aussitôt");
        });
    }

}
