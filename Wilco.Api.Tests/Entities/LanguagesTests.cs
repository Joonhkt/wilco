using System.Collections;
using System.Globalization;
using System.Text.RegularExpressions;
using Entities.Localization;
using Entities.Resources;

namespace Wilco.Api.Tests.Entities;

/// <summary>Interface language: recognized codes, retained language (choice, then Settings, then French), English dictionary.</summary>
[TestFixture]
public sealed class LanguagesTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("English_WhenOperationsLabelShown_ShouldHaveATranslation", English_WhenOperationsLabelShown_ShouldHaveATranslation),
            ("English_WhenOneVmIsLeftInABulkAction_ShouldStaySingular", English_WhenOneVmIsLeftInABulkAction_ShouldStaySingular),
            ("Messages_WhenEnglish_ShouldTranslateEveryKeyWithTheSamePlaceholders", Messages_WhenEnglish_ShouldTranslateEveryKeyWithTheSamePlaceholders),
            ("English_WhenSettingsCatalogShown_ShouldTranslateEveryText", English_WhenSettingsCatalogShown_ShouldTranslateEveryText),
            ("T_WhenKeyHasAContext_ShouldNeverShowIt", T_WhenKeyHasAContext_ShouldNeverShowIt),
            ("CultureOf_WhenEnglish_ShouldUseDayMonthYearAnd24Hours", CultureOf_WhenEnglish_ShouldUseDayMonthYearAnd24Hours),
            ("T_WhenEnglishAndTranslated_ShouldReturnTheEnglishText", T_WhenEnglishAndTranslated_ShouldReturnTheEnglishText),
            ("Command_WhenEnglish_ShouldTranslateOnlyThePlaceholders", Command_WhenEnglish_ShouldTranslateOnlyThePlaceholders),
            ("Messages_WhenUiCultureIsEnglish_ShouldReadTheEnglishText", Messages_WhenUiCultureIsEnglish_ShouldReadTheEnglishText),
            ("T_WhenFrenchOrNoTranslation_ShouldKeepTheFrenchText", T_WhenFrenchOrNoTranslation_ShouldKeepTheFrenchText),
            ("""Normalize_WhenCodeGiven_ShouldKeepOnlyKnownLanguages ("fr", "fr")""", () => Normalize_WhenCodeGiven_ShouldKeepOnlyKnownLanguages("fr", "fr")),
            ("""Normalize_WhenCodeGiven_ShouldKeepOnlyKnownLanguages (" EN ", "en")""", () => Normalize_WhenCodeGiven_ShouldKeepOnlyKnownLanguages(" EN ", "en")),
            ("""Normalize_WhenCodeGiven_ShouldKeepOnlyKnownLanguages ("de", null)""", () => Normalize_WhenCodeGiven_ShouldKeepOnlyKnownLanguages("de", null)),
            ("""Normalize_WhenCodeGiven_ShouldKeepOnlyKnownLanguages ("", null)""", () => Normalize_WhenCodeGiven_ShouldKeepOnlyKnownLanguages("", null)),
            ("Normalize_WhenCodeGiven_ShouldKeepOnlyKnownLanguages (null, null)", () => Normalize_WhenCodeGiven_ShouldKeepOnlyKnownLanguages(null, null)),
            ("""Effective_WhenChoiceAndDefaultGiven_ShouldPreferChoiceThenDefaultThenFrench ("en", "fr", "en")""", () => Effective_WhenChoiceAndDefaultGiven_ShouldPreferChoiceThenDefaultThenFrench("en", "fr", "en")),
            ("""Effective_WhenChoiceAndDefaultGiven_ShouldPreferChoiceThenDefaultThenFrench (null, "en", "en")""", () => Effective_WhenChoiceAndDefaultGiven_ShouldPreferChoiceThenDefaultThenFrench(null, "en", "en")),
            ("""Effective_WhenChoiceAndDefaultGiven_ShouldPreferChoiceThenDefaultThenFrench ("de", "en", "en")""", () => Effective_WhenChoiceAndDefaultGiven_ShouldPreferChoiceThenDefaultThenFrench("de", "en", "en")),
            ("""Effective_WhenChoiceAndDefaultGiven_ShouldPreferChoiceThenDefaultThenFrench (null, null, "fr")""", () => Effective_WhenChoiceAndDefaultGiven_ShouldPreferChoiceThenDefaultThenFrench(null, null, "fr")),
            ("""Effective_WhenChoiceAndDefaultGiven_ShouldPreferChoiceThenDefaultThenFrench (null, "xx", "fr")""", () => Effective_WhenChoiceAndDefaultGiven_ShouldPreferChoiceThenDefaultThenFrench(null, "xx", "fr")),
            ("English_WhenDictionariesLoaded_ShouldHaveNoEmptyTranslation", English_WhenDictionariesLoaded_ShouldHaveNoEmptyTranslation),
            ("English_WhenDictionariesMerged_ShouldTranslateEachTextOnlyOneWay", English_WhenDictionariesMerged_ShouldTranslateEachTextOnlyOneWay));

        // <summary>Texts of the Operations and Backups pages that long stayed in French in the English interface.</summary>
        void English_WhenOperationsLabelShown_ShouldHaveATranslation()
        {
            string[] table =
            [
                "points d'attention",
                "point d'attention",
                "droits complets",
                "jamais",
                "injoignable",
                "Journal",
                "Journaux",
                "Plusieurs VM",
                "Sauvegarde hors planning",
                "Tout autre nom",
                "interne",
                "+ {0} autres",
                "Vérifier les nouvelles sauvegardes",
                "Voir l'autre",
                "Supprimer l'orpheline{0}",
            ];
            var fautes = new List<string>();
            foreach (var french in table)
                try { English_WhenOperationsLabelShown_ShouldHaveATranslationCas(french); }
                catch (Exception ecart) when (Scenarios.EstUneFaute(ecart)) { fautes.Add($"{french} : {ecart.Message}"); }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        // <summary>A single VM kept out of several ticked: no more "Update 1 VMs" (bulk actions).</summary>
        void English_WhenOneVmIsLeftInABulkAction_ShouldStaySingular()
        {
            (string french, string english)[] table =
            [
                ("Mettre à jour 1 VM", "Update 1 VM"),
                ("Installer {0} sur 1 VM", "Install {0} on 1 VM"),
                ("Mettre à jour {0} sur 1 VM", "Update {0} on 1 VM"),
                ("Sauvegarder 1 VM", "Back up 1 VM"),
                ("Appliquer à 1 VM", "Apply to 1 VM"),
                ("Déménager la VM", "Relocate the VM"),
                ("Déménager 1 VM vers {0}", "Relocate 1 VM to {0}"),
            ];
            var fautes = new List<string>();
            foreach (var (french, english) in table)
                try { English_WhenOneVmIsLeftInABulkAction_ShouldStaySingularCas(french, english); }
                catch (Exception ecart) when (Scenarios.EstUneFaute(ecart)) { fautes.Add($"({french}, {english}) : {ecart.Message}"); }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void Messages_WhenEnglish_ShouldTranslateEveryKeyWithTheSamePlaceholders()
        {
            var french = Entries(CultureInfo.InvariantCulture);
            var english = Entries(CultureInfo.GetCultureInfo(Languages.English));

            Assert.Multiple(() =>
            {
                Assert.That(french.Keys.Except(english.Keys), Is.Empty, "clés sans traduction anglaise");
                Assert.That(english.Keys.Except(french.Keys), Is.Empty, "clés anglaises inconnues en français");
                Assert.That(french.Where(e => english.TryGetValue(e.Key, out var en) && Placeholders(e.Value) != Placeholders(en)).Select(e => e.Key),
                    Is.Empty, "valeurs {0} différentes");
            });
        }

        // <summary>Settings page in English: label, description, unit and choices of each setting of the catalog (SettingText).</summary>
        void English_WhenSettingsCatalogShown_ShouldTranslateEveryText()
        {
            var texts = global::Entities.Settings.SettingsCatalog.All
                .SelectMany(d => new[] { d.Label, d.Description, d.Unit }.Concat((d.Choices ?? []).Select(c => c.Label)))
                .OfType<string>()
                // Units and technical names identical in English ("min", "vCPU", "schedutil"): only sentences and accented words.
                .Where(t => Regex.Count(t, @"\p{L}{2,}") >= 2 || t.Any(c => c > 127 && char.IsLetter(c)) || Regex.IsMatch(t, @"^\p{L}{4,}$"))
                // Name of a language, written in its language (choice of the default language).
                .Where(t => t != "Français")
                // Simple unaccented words written the same in both languages (the plural of "analyses" is agreed by SettingRules.Singular).
                .Where(t => !_SameInEnglish.Contains(t))
                .Distinct(StringComparer.Ordinal);

            var missing = texts.Where(t => !Text.English.ContainsKey(t)).ToList();
            Assert.That(missing, Is.Empty, string.Join(" | ", missing));
        }

        void T_WhenKeyHasAContext_ShouldNeverShowIt()
        {
            using (new CultureScope(Languages.FrenchCulture))
                Assert.That(Text.T("{0} sur {1}@@lieu", 3, "pbs1"), Is.EqualTo("3 sur pbs1"));
            using (new CultureScope(Languages.EnglishCulture))
            {
                Assert.That(Text.T("{0} sur {1}@@lieu", 3, "pbs1"), Is.EqualTo("3 on pbs1"));
                Assert.That(Text.T("{0} sur {1}", 3, 5), Is.EqualTo("3 of 5"));
                Assert.That(Text.T("Sans traduction@@contexte"), Is.EqualTo("Sans traduction"));
                Assert.That(Text.T("Exploitation@@famille"), Is.EqualTo("Operations"), "la famille de la cloche, pas la colonne des failles");
                Assert.That(Text.T("Exploitation"), Is.EqualTo("Exploitation"));
            }
        }

        void CultureOf_WhenEnglish_ShouldUseDayMonthYearAnd24Hours()
        {
            var date = new DateTime(2026, 10, 21, 15, 5, 0);

            Assert.Multiple(() =>
            {
                Assert.That(date.ToString("g", Languages.CultureOf("en")), Is.EqualTo("21/10/2026 15:05"));
                Assert.That(Languages.CultureOf("inconnu"), Is.EqualTo(Languages.FrenchCulture));
            });
        }

        void T_WhenEnglishAndTranslated_ShouldReturnTheEnglishText()
        {
            var (french, english) = Text.English.First();
            using (new CultureScope(Languages.EnglishCulture))
                Assert.That(Text.T(french), Is.EqualTo(english));
            using (new CultureScope(Languages.FrenchCulture))
                Assert.That(Text.T(french), Is.EqualTo(french));
        }

        void Command_WhenEnglish_ShouldTranslateOnlyThePlaceholders()
        {
            const string command = "pvesh get /nodes/<nœud>/tasks/<UPID>/log";
            using (new CultureScope(Languages.EnglishCulture))
                Assert.That(Text.Command(command), Is.EqualTo("pvesh get /nodes/<node>/tasks/<UPID>/log"));
            using (new CultureScope(Languages.FrenchCulture))
                Assert.That(Text.Command(command), Is.EqualTo(command));
        }

        void Messages_WhenUiCultureIsEnglish_ShouldReadTheEnglishText()
        {
            using (new CultureScope(Languages.EnglishCulture))
                Assert.That(Messages.Error_Internal, Is.EqualTo("Internal server error."));
            using (new CultureScope(Languages.FrenchCulture))
                Assert.That(Messages.Error_Internal, Is.EqualTo("Erreur interne du serveur."));
        }

        void T_WhenFrenchOrNoTranslation_ShouldKeepTheFrenchText()
        {
            using var _ = new CultureScope(Languages.EnglishCulture);

            Assert.That(Text.T("Texte sans traduction ({0})", 3), Is.EqualTo("Texte sans traduction (3)"));
        }

        void Normalize_WhenCodeGiven_ShouldKeepOnlyKnownLanguages(string? code, string? expected) =>
            Assert.That(Languages.Normalize(code), Is.EqualTo(expected));

        void Effective_WhenChoiceAndDefaultGiven_ShouldPreferChoiceThenDefaultThenFrench(string? chosen, string? fallback, string expected) =>
            Assert.That(Languages.Effective(chosen, fallback), Is.EqualTo(expected));

        void English_WhenDictionariesLoaded_ShouldHaveNoEmptyTranslation() =>
            Assert.That(Text.English.Where(e => string.IsNullOrWhiteSpace(e.Value)).Select(e => e.Key), Is.Empty);

        void English_WhenDictionariesMerged_ShouldTranslateEachTextOnlyOneWay() =>
            Assert.That(Text.Conflicts(typeof(Text).Assembly), Is.Empty);
    }

    private static void English_WhenOperationsLabelShown_ShouldHaveATranslationCas(string french) =>
        Assert.That(Text.English.ContainsKey(french), Is.True, french);

    private static void English_WhenOneVmIsLeftInABulkAction_ShouldStaySingularCas(string french, string english)
    {
        using (new CultureScope(Languages.EnglishCulture))
            Assert.That(Text.T(french), Is.EqualTo(english));
    }

    /// <summary>Simple words of the settings catalog written the same in English: the only ones without a dictionary key.</summary>
    private static readonly HashSet<string> _SameInEnglish = new(StringComparer.Ordinal)
    {
        "pages", "migrations", "performance", "schedutil", "ondemand", "conservative", "powersave", "analyses", "Europe", "English", "sections", "widgets", "zones"
    };

    private static Dictionary<string, string> Entries(CultureInfo culture) =>
        Messages.ResourceManager.GetResourceSet(culture, true, false)!.Cast<DictionaryEntry>()
            .ToDictionary(e => (string)e.Key, e => (string)e.Value!, StringComparer.Ordinal);

    private static string Placeholders(string text) =>
        string.Join(",", Regex.Matches(text, @"\{\d+").Select(m => m.Value).Order(StringComparer.Ordinal));
}
