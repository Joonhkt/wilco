using Entities.Models;
using Entities.Settings;

namespace Wilco.Api.Tests.Entities;

/// <summary>Health settings: stable keys (never renamed once shipped), defaults and bounds of the definition.</summary>
[TestFixture]
public sealed class HealthSettingsTests
{
    private static readonly (string key, string expected, double min, double max)[] Catalog_ShouldDeclareTheIntegerSettingWithItsDefaultAndBoundsCases =
    [
        ("sante.intervalle", "24", 1, 168),
        ("sante.historique", "50", 1, 1000),
        ("sante.seuils.stockage-avertissement", "85", 50, 99),
        ("sante.seuils.stockage-critique", "95", 50, 100),
        ("sante.seuils.ram-noeud", "80", 50, 100),
        ("sante.seuils.cpu-noeud", "90", 50, 100),
        ("sante.seuils.attente-es-noeud", "20", 1, 100),
        ("sante.seuils.ecart-ram", "10", 1, 100),
        ("sante.seuils.sauvegarde-age", "7", 1, 90),
        ("sante.seuils.certificat-avertissement", "30", 1, 365),
        ("sante.seuils.certificat-critique", "7", 0, 365),
        ("sante.seuils.pbs-bientot-plein", "14", 1, 365),
        ("sante.seuils.taches-fenetre", "24", 1, 168),
        ("sante.delai.liste-sauvegardes", "120", 10, 900),
        ("sante.seuils.replication-retard", "24", 1, 720),
        ("sante.seuils.usure-ssd-avertissement", "20", 1, 100),
        ("sante.seuils.usure-ssd-critique", "10", 0, 100),
        ("sante.seuils.lvmthin-avertissement", "75", 10, 99),
        ("sante.seuils.lvmthin-critique", "90", 10, 100),
        ("sante.seuils.ceph-avertissement", "75", 10, 99),
        ("sante.seuils.ceph-critique", "85", 10, 100),
        ("sante.affichage.a-traiter", "3", 1, 20),
        ("sante.affichage.pastilles", "3", 1, 50),
        ("sante.pics.cpu", "90", 50, 100),
        ("sante.pics.ram", "90", 50, 100),
        ("sante.pics.disque", "90", 50, 100),
        ("sante.pics.periode", "24", 1, 35),
    ];

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Catalog_ShouldDeclareTheIntegerSettingWithItsDefaultAndBounds", Catalog_ShouldDeclareTheIntegerSettingWithItsDefaultAndBounds),
            ("Catalog_ShouldRunOnStartupAndNotNotifyByDefault", Catalog_ShouldRunOnStartupAndNotNotifyByDefault),
            ("CapacityBasis_ShouldDefaultToTheHostFootprintAndOfferUsedRam", CapacityBasis_ShouldDefaultToTheHostFootprintAndOfferUsedRam),
            ("""Catalog_ShouldDeclareTheOvercommitThresholdsAsDecimals ("sante.seuils.surallocation-cpu-avertissement", "4", 1, 64)""", () => Catalog_ShouldDeclareTheOvercommitThresholdsAsDecimals("sante.seuils.surallocation-cpu-avertissement", "4", 1, 64)),
            ("""Catalog_ShouldDeclareTheOvercommitThresholdsAsDecimals ("sante.seuils.surallocation-cpu-critique", "8", 1, 64)""", () => Catalog_ShouldDeclareTheOvercommitThresholdsAsDecimals("sante.seuils.surallocation-cpu-critique", "8", 1, 64)),
            ("""Catalog_ShouldDeclareTheOvercommitThresholdsAsDecimals ("sante.seuils.surallocation-ram-avertissement", "1", 0.5, 8)""", () => Catalog_ShouldDeclareTheOvercommitThresholdsAsDecimals("sante.seuils.surallocation-ram-avertissement", "1", 0.5, 8)),
            ("""Catalog_ShouldDeclareTheOvercommitThresholdsAsDecimals ("sante.seuils.surallocation-ram-critique", "1.5", 0.5, 8)""", () => Catalog_ShouldDeclareTheOvercommitThresholdsAsDecimals("sante.seuils.surallocation-ram-critique", "1.5", 0.5, 8)),
            ("OvercommitThresholds_DefaultShouldMatchTheSettings", OvercommitThresholds_DefaultShouldMatchTheSettings),
            ("CephCapacityThresholds_ShouldBePublicForTheCephPage", CephCapacityThresholds_ShouldBePublicForTheCephPage),
            ("DisplaySettings_ShouldBePublicForTheHealthPage", DisplaySettings_ShouldBePublicForTheHealthPage));

        void Catalog_ShouldDeclareTheIntegerSettingWithItsDefaultAndBounds()
        {
            var fautes = new List<string>();
            foreach (var (key, expected, min, max) in Catalog_ShouldDeclareTheIntegerSettingWithItsDefaultAndBoundsCases)
            {
                try { Check(key, expected, min, max); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({key}, {expected}, {min}, {max}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(string key, string expected, double min, double max)
            {
                var definition = SettingsCatalog.Find(key);

                Assert.That(definition, Is.Not.Null, key);
                Assert.Multiple(() =>
                {
                    Assert.That(definition!.Group, Is.EqualTo(SettingGroups.Health));
                    Assert.That(definition.Type, Is.EqualTo(SettingType.Integer));
                    Assert.That(definition.Default, Is.EqualTo(expected));
                    Assert.That((definition.Min, definition.Max), Is.EqualTo(((double?)min, (double?)max)));
                    Assert.That(SettingRules.Validate(definition, (max + 1).ToString(System.Globalization.CultureInfo.InvariantCulture)), Is.Not.Null, "hors bornes");
                });
            }
        }

        void Catalog_ShouldRunOnStartupAndNotNotifyByDefault()
        {
            Assert.Multiple(() =>
            {
                Assert.That(SettingsCatalog.Find("sante.au-demarrage"), Is.SameAs(HealthSettings.RunOnStartup));
                Assert.That(HealthSettings.RunOnStartup.Default, Is.EqualTo("true"));
                Assert.That(HealthSettings.RunOnStartup.RequiresRestart, Is.True, "lu au démarrage seulement");
                Assert.That(HealthSettings.IntervalHours.RequiresRestart, Is.False, "l'intervalle vaut aussitôt");
                Assert.That(SettingsCatalog.Find("sante.notifications.critiques"), Is.SameAs(HealthSettings.NotifyNewCritical));
                Assert.That(HealthSettings.NotifyNewCritical.Default, Is.EqualTo("false"), "désactivé par défaut");
            });
        }

        void CapacityBasis_ShouldDefaultToTheHostFootprintAndOfferUsedRam()
        {
            var basis = SettingsCatalog.Find("sante.n1.base");

            Assert.That(basis, Is.SameAs(HealthSettings.CapacityBasis));
            Assert.Multiple(() =>
            {
                Assert.That(basis!.Type, Is.EqualTo(SettingType.Choice));
                Assert.That(basis.Default, Is.EqualTo(HealthSettings.CapacityBasisConfigured));
                Assert.That(basis.Choices!.Select(c => c.Value), Is.EqualTo(new[] { "configuree", "utilisee" }));
                Assert.That(SettingRules.Normalize(basis, "Configuree").Value, Is.EqualTo("configuree"));
                Assert.That(SettingRules.Validate(basis, "moyenne"), Is.Not.Null);
            });
        }

        void Catalog_ShouldDeclareTheOvercommitThresholdsAsDecimals(string key, string expected, double min, double max)
        {
            var definition = SettingsCatalog.Find(key);

            Assert.That(definition, Is.Not.Null, key);
            Assert.Multiple(() =>
            {
                Assert.That(definition!.Group, Is.EqualTo(SettingGroups.Health));
                Assert.That(definition.Type, Is.EqualTo(SettingType.Decimal));
                Assert.That(definition.Default, Is.EqualTo(expected));
                Assert.That((definition.Min, definition.Max), Is.EqualTo(((double?)min, (double?)max)));
            });
        }

        void OvercommitThresholds_DefaultShouldMatchTheSettings()
        {
            var thresholds = OvercommitThresholds.Default;

            Assert.That(new[] { thresholds.CpuWarning, thresholds.CpuCritical, thresholds.RamWarning, thresholds.RamCritical },
                Is.EqualTo(new[]
                {
                    SettingRules.AsDecimal(HealthSettings.CpuOvercommitWarning, HealthSettings.CpuOvercommitWarning.Default),
                    SettingRules.AsDecimal(HealthSettings.CpuOvercommitCritical, HealthSettings.CpuOvercommitCritical.Default),
                    SettingRules.AsDecimal(HealthSettings.RamOvercommitWarning, HealthSettings.RamOvercommitWarning.Default),
                    SettingRules.AsDecimal(HealthSettings.RamOvercommitCritical, HealthSettings.RamOvercommitCritical.Default)
                }));
        }

        void CephCapacityThresholds_ShouldBePublicForTheCephPage()
        {
            Assert.Multiple(() =>
            {
                Assert.That(HealthSettings.CephCapacityWarningPercent.Public, Is.True, "lu aussi par la page Ceph");
                Assert.That(HealthSettings.CephCapacityCriticalPercent.Public, Is.True, "lu aussi par la page Ceph");
            });
        }

        void DisplaySettings_ShouldBePublicForTheHealthPage()
        {
            Assert.Multiple(() =>
            {
                Assert.That(HealthSettings.PriorityPoints.Public, Is.True, "lu par la vue synthèse de la page Santé");
                Assert.That(HealthSettings.VisibleItems.Public, Is.True, "lu par la vue liste de la page Santé");
            });
        }
    }
}
