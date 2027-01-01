using System.Globalization;
using Entities.Localization;
using Entities.Models;
using Entities.Services;
using Entities.Settings;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class SettingsPageRulesTests
{
    private static SettingDto Setting(string key, string group, string value = "1", string label = "Ceph : seuil", SettingType type = SettingType.Integer) =>
        new() { Key = key, Group = group, Label = label, Default = "1", Value = value, Type = type };

    private static ThemeDto Theme(string id, string name = "Nom", bool builtIn = false, DateTimeOffset? at = null, string? by = null, int users = 0)
    {
        var preview = new ThemePreviewDto { Sidebar = "#000", Page = "#000", Card = "#000", Accent = "#000", Hero = "#000" };
        return new ThemeDto { Id = id, Name = name, BuiltIn = builtIn, ImportedAt = at, ImportedBy = by, Users = users, Light = preview, Dark = preview };
    }

    [Test]
    public void PasskeySchedules_WhenSomeContinueAndOthersMustBeSigned_ShouldSayBothAndShortenTheList()
    {
        Assert.Multiple(() =>
        {
            Assert.That(SettingsPageRules.PasskeySchedules(new PasskeySchedulesDto(0, [])), Is.Null);
            Assert.That(SettingsPageRules.PasskeySchedules(new PasskeySchedulesDto(3, [])), Is.EqualTo("Programmations qui continuent sans rien redemander : 3."));
            Assert.That(SettingsPageRules.PasskeySchedules(new PasskeySchedulesDto(0, [.. Enumerable.Range(1, 12).Select(i => $"p{i}")])),
                Is.EqualTo("À ouvrir et à signer, derrière un connecteur distant : p1, p2, p3, p4, p5, p6, p7, p8, p9, p10 et 2 de plus."));
            Assert.That(SettingsPageRules.PasskeySchedules(new PasskeySchedulesDto(1, [], true)), Is.EqualTo("Programmations qui continuent sans rien redemander : 1. "
                + "Sur un serveur servi par un module PBS, Docker ou HAProxy, une action qui demande plusieurs signatures sera refusée."));
        });
    }

    [Test]
    public void Id_WhenTheKeyHasDots_ShouldGiveAnHtmlIdentifier()
    {
        Assert.That(SettingsPageRules.Id("operations.migrations.reserve-ram"), Is.EqualTo("setting-operations-migrations-reserve-ram"));
    }

    [Test]
    public void LinksAndAnchors_WhenGivenAGroupOrAKey_ShouldUseTheShortNames()
    {
        Assert.Multiple(() =>
        {
            Assert.That(SettingsPageRules.GroupLink(SettingGroups.Operations), Is.EqualTo("/settings?g=operations"));
            Assert.That(SettingsPageRules.GroupLink(SettingGroups.Pilotage), Is.EqualTo("/settings?g=pilotage"));
            Assert.That(SettingsPageRules.SectionAnchor("Ceph"), Is.EqualTo("sp-sec-ceph"));
            Assert.That(SettingsPageRules.HistoryHref("a.b c"), Is.EqualTo("/audit?target=a.b%20c"));
        });
    }

    [Test]
    public void Groups_WhenSettingsAreMissing_ShouldKeepTheCatalogOrderOfThePresentOnes()
    {
        var settings = new[] { Setting("a", SettingGroups.Security), Setting("b", SettingGroups.Brand) };

        Assert.Multiple(() =>
        {
            Assert.That(SettingsPageRules.Groups(settings), Is.EqualTo(new[] { SettingGroups.Brand, SettingGroups.Security }));
            Assert.That(SettingsPageRules.Groups(null), Is.Empty);
        });
    }

    [Test]
    public void CurrentGroup_WhenAddressOrKeyOrPilotage_ShouldPickTheRightGroup()
    {
        var settings = new[] { Setting("a", SettingGroups.Security), Setting("b", SettingGroups.Pilotage) };

        Assert.Multiple(() =>
        {
            Assert.That(SettingsPageRules.CurrentGroup("pilotage", null, settings, false), Is.EqualTo(SettingGroups.Pilotage), "nom court");
            Assert.That(SettingsPageRules.CurrentGroup(SettingGroups.Security, "b", settings, false), Is.EqualTo(SettingGroups.Security), "l'adresse d'abord");
            Assert.That(SettingsPageRules.CurrentGroup("sante", "b", settings, false), Is.EqualTo(SettingGroups.Pilotage), "thème absent : celui du paramètre");
            Assert.That(SettingsPageRules.CurrentGroup(null, "inconnu", settings, false), Is.Null);
            Assert.That(SettingsPageRules.CurrentGroup(null, null, settings, false), Is.Null, "l'entrée montre les tuiles");
            Assert.That(SettingsPageRules.CurrentGroup(null, null, [Setting("b", SettingGroups.Pilotage)], true), Is.EqualTo(SettingGroups.Pilotage), "Pilotage seul");
        });
    }

    [Test]
    public void Pending_WhenADraftEqualsTheValue_ShouldKeepOnlyTheRealChanges()
    {
        var settings = new[] { Setting("a", SettingGroups.Security, "1"), Setting("b", SettingGroups.Security, "2"), Setting("c", SettingGroups.Security, "3") };
        var drafts = new Dictionary<string, string> { ["a"] = "1", ["b"] = "9" };

        var pending = SettingsPageRules.Pending(settings, drafts);

        Assert.That(pending.Select(p => (p.Setting.Key, p.Draft)), Is.EqualTo(new[] { ("b", "9") }));
    }

    [Test]
    public void Sections_WhenLabelsShareAPrefix_ShouldListEachSectionOnceInOrder()
    {
        var settings = new[]
        {
            Setting("a", SettingGroups.Health, label: "Ceph : seuil"), Setting("b", SettingGroups.Health, label: "Disque : seuil"),
            Setting("c", SettingGroups.Health, label: "Ceph : délai"), Setting("d", SettingGroups.Security, label: "Autre : x")
        };

        Assert.That(SettingsPageRules.Sections(settings, SettingGroups.Health), Is.EqualTo(new[] { "Ceph", "Disque" }));
    }

    [Test]
    public void Validate_WhenTheDraftIsOutOfBounds_ShouldGiveTheSameRefusalAsTheApi()
    {
        var setting = new SettingDto { Key = "k", Group = SettingGroups.Health, Label = "x", Default = "5", Value = "5", Type = SettingType.Integer, Min = 1, Max = 10 };

        Assert.Multiple(() =>
        {
            Assert.That(SettingsPageRules.Validate(setting, "5"), Is.Null);
            Assert.That(SettingsPageRules.Validate(setting, "11"), Is.Not.Null);
            Assert.That(SettingsPageRules.Validate(setting, "abc"), Is.Not.Null);
        });
    }

    [Test]
    public void ThemeMaxBytes_WhenTheSettingIsMissingOrIllegible_ShouldBeFiveMegabytes()
    {
        var set = Setting(SecuritySettings.ThemeMaxMegabytes.Key, SettingGroups.Security, "12");
        var bad = Setting(SecuritySettings.ThemeMaxMegabytes.Key, SettingGroups.Security, "x");

        Assert.Multiple(() =>
        {
            Assert.That(SettingsPageRules.ThemeMaxBytes([set]), Is.EqualTo(12L * 1024 * 1024));
            Assert.That(SettingsPageRules.ThemeMaxBytes([bad]), Is.EqualTo(5L * 1024 * 1024));
            Assert.That(SettingsPageRules.ThemeMaxBytes(null), Is.EqualTo(5L * 1024 * 1024));
        });
    }

    [Test]
    public void ThemeOptions_WhenTheCurrentThemeWasRemoved_ShouldKeepItVisibleAtTheEnd()
    {
        var themes = new[] { Theme("wilco", "Wilco"), Theme("nuit", "Nuit") };

        Assert.Multiple(() =>
        {
            Assert.That(SettingsPageRules.ThemeOptions(themes, "nuit").Select(o => o.Value), Is.EqualTo(new[] { "wilco", "nuit" }));
            Assert.That(SettingsPageRules.ThemeOptions(themes, "ancien").Select(o => o.Value), Is.EqualTo(new[] { "wilco", "nuit", "ancien" }));
            Assert.That(SettingsPageRules.ThemeOptions(null, "x").Select(o => o.Label), Is.EqualTo(new[] { "x" }));
        });
    }

    [Test]
    public void FirstImageVmId_WhenTheDefaultCatalogIsEmpty_ShouldFallBackToTheMinimumVmId()
    {
        Assert.Multiple(() =>
        {
            Assert.That(SettingsPageRules.FirstImageVmId(""), Is.EqualTo(NewVmRules.MinVmId));
            Assert.That(SettingsPageRules.FirstImageVmId(CloudImages.All[0].Id + "=9001"), Is.EqualTo(9001));
        });
    }

    [Test]
    public void RefreshSummary_WhenAutoRefreshIsOffOrOn_ShouldSayWhenOrByClickOnly()
    {
        Assert.Multiple(() =>
        {
            Assert.That(SettingsPageRules.RefreshSummary("false", "Dimanche", "4"), Is.EqualTo("Rafraîchis d'un clic seulement"));
            Assert.That(SettingsPageRules.RefreshSummary("true", "Dimanche", "4"), Is.EqualTo("Dimanche à 4 h, datacenters de test seulement."));
            Assert.That(SettingsPageRules.RefreshSummary("true", null, null), Is.EqualTo("? à ? h, datacenters de test seulement."));
        });
    }

    [Test]
    public void SavedMessage_WhenSeveralOrRestartSettings_ShouldAgreeTheNumber()
    {
        Assert.Multiple(() =>
        {
            Assert.That(SettingsPageRules.SavedMessage(1, 0), Is.EqualTo("Réglage enregistré."));
            Assert.That(SettingsPageRules.SavedMessage(1, 1), Is.EqualTo("Réglage enregistré, effectif au prochain redémarrage de l'API."));
            Assert.That(SettingsPageRules.SavedMessage(3, 0), Is.EqualTo("3 réglages enregistrés."));
            Assert.That(SettingsPageRules.SavedMessage(3, 1), Is.EqualTo("3 réglages enregistrés, dont 1 effectif au prochain redémarrage de l'API."));
            Assert.That(SettingsPageRules.SavedMessage(3, 2), Is.EqualTo("3 réglages enregistrés, dont 2 effectifs au prochain redémarrage de l'API."));
        });
    }

    [Test]
    public void Accepted_WhenBoundsAreMissing_ShouldDescribeWhatTheVersionTakes()
    {
        string Show(SettingDto s, string v) => v;
        SettingDto With(double? min, double? max) => new() { Key = "k", Group = "g", Label = "l", Default = "1", Value = "1", Min = min, Max = max };
        var previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        try
        {
            Assert.Multiple(() =>
            {
                Assert.That(SettingsPageRules.Accepted(With(1, 720), Show), Is.EqualTo("cette version accepte de 1 à 720"));
                Assert.That(SettingsPageRules.Accepted(With(null, 720), Show), Is.EqualTo("cette version accepte jusqu'à 720"));
                Assert.That(SettingsPageRules.Accepted(With(1, null), Show), Is.EqualTo("cette version accepte à partir de 1"));
                Assert.That(SettingsPageRules.Accepted(With(null, null), Show), Is.EqualTo("cette version ne la lit pas"));
            });
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Test]
    public void NumberWithUnit_WhenTheUnitIsEmpty_ShouldGiveTheNumberAlone()
    {
        var previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        try
        {
            Assert.Multiple(() =>
            {
                Assert.That(SettingsPageRules.Number(1234.5), Is.EqualTo("1,234.5"));
                Assert.That(SettingsPageRules.NumberWithUnit(720, "h"), Is.EqualTo("720 h"));
                Assert.That(SettingsPageRules.NumberWithUnit(720, null), Is.EqualTo("720"));
                Assert.That(SettingsPageRules.NumberWithUnit(720, ""), Is.EqualTo("720"));
            });
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    /// <summary>Change bar and "Default …": "1 day", "1 kernel", never "1 days", "1 kernels".</summary>
    [Test]
    public void NumberWithUnit_WhenTheValueIsOne_ShouldWriteTheUnitInTheSingular()
    {
        var previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        try
        {
            Assert.That(new[] { (1d, "jours"), (7d, "jours"), (1d, "noyaux"), (1d, "journaux"), (3d, "noyaux"), (1d, "Go"), (1d, "à la fois"), (1d, "days") }
                    .Select(c => SettingsPageRules.NumberWithUnit(c.Item1, c.Item2)),
                Is.EqualTo(new[] { "1 jour", "7 jours", "1 noyau", "1 journal", "3 noyaux", "1 Go", "1 à la fois", "1 day" }));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    /// <summary>Units ending in "s" in the singular ("mois", "fois") or whose singular is not the plural without "s".</summary>
    [Test]
    public void NumberWithUnit_WhenTheUnitIsInvariantOrIrregularInFrench_ShouldKeepItsSingular()
    {
        using var _ = new CultureScope(Languages.FrenchCulture);
        Assert.That(new[] { "mois", "fois", "pas", "analyses", "copies", "entrées", "failles", "essais", "colonnes", "relectures", "personnes" }
                .Select(u => SettingsPageRules.NumberWithUnit(1, u)),
            Is.EqualTo(new[] { "1 mois", "1 fois", "1 pas", "1 analyse", "1 copie", "1 entrée", "1 faille", "1 essai", "1 colonne", "1 relecture", "1 personne" }));
    }

    /// <summary>The unit arrives already translated: "1 entry", "1 vulnerability", "1 person", never "1 entrie" or "1 people".</summary>
    [Test]
    public void NumberWithUnit_WhenEnglishAndTheValueIsOne_ShouldWriteTheEnglishSingular()
    {
        using var _ = new CultureScope(Languages.EnglishCulture);
        var units = new[] { "entrées", "essais", "failles", "copies", "personnes", "analyses", "colonnes", "relectures", "mois", "fois", "jours", "noyaux" };
        Assert.That(units.Select(u => SettingsPageRules.NumberWithUnit(1, Text.T(u))),
            Is.EqualTo(new[] { "1 entry", "1 try", "1 vulnerability", "1 copy", "1 person", "1 analysis", "1 column", "1 re-read", "1 month", "1 time", "1 day", "1 kernel" }));
        Assert.That(SettingsPageRules.NumberWithUnit(3, Text.T("colonnes")), Is.EqualTo("3 columns"));
    }

    /// <summary>An API client in English reads the bound with the unit in English.</summary>
    [Test]
    public void Normalize_WhenEnglishBoundIsBroken_ShouldTranslateTheUnit()
    {
        var definition = new SettingDefinition("test.jours", SettingGroups.Operations, "Rétention", "", SettingType.Integer, "7", Min: 1, Max: 30, Unit: "jours");
        using var _ = new CultureScope(Languages.EnglishCulture);

        Assert.Multiple(() =>
        {
            Assert.That(SettingRules.Normalize(definition, "0").Error, Does.EndWith("at least 1 day."));
            Assert.That(SettingRules.Normalize(definition, "31").Error, Does.EndWith("at most 30 days."));
        });
    }

    [Test]
    public void ThemeOrigin_WhenBuiltInOrImported_ShouldSayWhereItComesFromAndWhoUsesIt()
    {
        var at = new DateTimeOffset(2026, 10, 22, 12, 0, 0, TimeSpan.Zero);
        var previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        try
        {
            Assert.Multiple(() =>
            {
                Assert.That(SettingsPageRules.ThemeOrigin(Theme("w", builtIn: true, users: 2), n => n!), Is.EqualTo("De base · 2 personnes"));
                Assert.That(SettingsPageRules.ThemeOrigin(Theme("w", builtIn: true, users: 1), n => n!), Is.EqualTo("De base · 1 personne"));
                Assert.That(SettingsPageRules.ThemeOrigin(Theme("w", builtIn: true), n => n!), Is.EqualTo("De base"));
                Assert.That(SettingsPageRules.ThemeOrigin(Theme("n", at: at, by: "claire@x.example.com", users: 6), n => n!.Split('@')[0]), Does.EndWith("par claire · 6 personnes"));
                Assert.That(SettingsPageRules.ThemeOrigin(Theme("n", at: at, by: "Claire Dubois"), n => "?"), Does.EndWith("par Claire Dubois"), "un nom sans @ reste tel quel");
                // A shipped theme does not say "Imported on … by shipped with the application", whatever the API language at startup.
                Assert.That(SettingsPageRules.ThemeOrigin(Theme("m", at: at, by: "livré avec l'application", users: 1), n => n!),
                    Is.EqualTo("Livré avec l'application, mis à jour le 22/10 · 1 personne"));
                Assert.That(SettingsPageRules.ThemeOrigin(Theme("m", at: at, by: "shipped with the application"), n => n!), Is.EqualTo("Livré avec l'application, mis à jour le 22/10"));
            });
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Test]
    public void ThemeFolderSummary_WhenNeverReadEmptyOrFilled_ShouldSayIt()
    {
        var at = DateTimeOffset.UtcNow;
        var added = new ThemeFolderItemDto { FileName = "a.zip", Action = ThemeFolderAction.Add };
        var refused = new ThemeFolderItemDto { FileName = "b.zip", Action = ThemeFolderAction.Refuse, Reason = "trop gros" };

        Assert.Multiple(() =>
        {
            Assert.That(SettingsPageRules.ThemeFolderSummary(new ThemeFolderStatusDto { Folder = "/t" }), Is.EqualTo("Pas encore lu."));
            Assert.That(SettingsPageRules.ThemeFolderSummary(new ThemeFolderStatusDto { Folder = "/t", ScannedAt = at }), Does.StartWith("Aucun .zip dans le dossier · lu à "));
            Assert.That(SettingsPageRules.ThemeFolderSummary(new ThemeFolderStatusDto { Folder = "/t", ScannedAt = at, Items = [added, refused] }),
                Does.StartWith("1 importés, 1 refusés, 2 fichiers · lu à "));
        });
    }

    [Test]
    public void OriginTitle_WhenTheSystemOrAPersonChangedIt_ShouldNameWho()
    {
        var system = Setting("a", "g");
        system = system with { UpdatedBy = "system" };
        var person = system with { UpdatedBy = "claire@x.example.com" };

        Assert.Multiple(() =>
        {
            Assert.That(SettingsPageRules.OriginTitle(system, n => n!), Is.EqualTo("Repris une seule fois de l'ancienne configuration du serveur"));
            Assert.That(SettingsPageRules.OriginTitle(person, n => n!.Split('@')[0]), Is.EqualTo("Modifié par claire"));
        });
    }
}
