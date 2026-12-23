using System.Text.RegularExpressions;
using Entities.Models;
using Entities.Settings;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class SettingRulesTests
{
    private static readonly SettingDefinition _Integer = new("test.entier", SettingGroups.Operations, "Déplacements", "", SettingType.Integer, "2", Min: 1,
        Max: 10, Unit: "à la fois");

    private static readonly SettingDefinition _Decimal = new("test.decimal", SettingGroups.Health, "Seuil", "", SettingType.Decimal, "0.8", Min: 0, Max: 1);

    private static readonly SettingDefinition _Choice = new("test.choix", SettingGroups.Interface, "Mode", "", SettingType.Choice, "auto",
        Choices: [new SettingChoice("auto", "Automatique"), new SettingChoice("manuel", "Manuel")]);

    private static readonly SettingDefinition _Gestures = PortailSettings.AllowedGestures;

    [Test]
    public void Validate_WhenBelowMinimumOfOneUnit_ShouldNotPluralizeTheUnit()
    {
        var one = new SettingDefinition("test.points", SettingGroups.Health, "Points", "", SettingType.Integer, "3", Min: 1, Max: 20, Unit: "points");
        var two = one with { Min = 2 };
        Assert.Multiple(() =>
        {
            Assert.That(SettingRules.Validate(one, "0"), Does.Contain("au moins 1 point").And.Not.Contain("1 points"));
            Assert.That(SettingRules.Validate(two, "0"), Does.Contain("au moins 2 points"));
        });
    }

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("IntegerOf_WhenValueIsMissingUnreadableOrNotRead_ShouldFallBackToTheDefault", IntegerOf_WhenValueIsMissingUnreadableOrNotRead_ShouldFallBackToTheDefault),
            ("""Normalize_WhenIntegerInvalid_ShouldExplainInFrench ("0", "au moins 1")""", () => Normalize_WhenIntegerInvalid_ShouldExplainInFrench("0", "au moins 1")),
            ("""Normalize_WhenIntegerInvalid_ShouldExplainInFrench ("11", "au plus 10")""", () => Normalize_WhenIntegerInvalid_ShouldExplainInFrench("11", "au plus 10")),
            ("""Normalize_WhenIntegerInvalid_ShouldExplainInFrench ("deux", "nombre entier")""", () => Normalize_WhenIntegerInvalid_ShouldExplainInFrench("deux", "nombre entier")),
            ("""Normalize_WhenIntegerInvalid_ShouldExplainInFrench ("2.5", "nombre entier")""", () => Normalize_WhenIntegerInvalid_ShouldExplainInFrench("2.5", "nombre entier")),
            ("Normalize_WhenChoiceInAnotherCase_ShouldKeepTheDeclaredValueAndRefuseUnknownOnes", Normalize_WhenChoiceInAnotherCase_ShouldKeepTheDeclaredValueAndRefuseUnknownOnes),
            ("Normalize_WhenMultiChoice_ShouldKeepTheStoredFormatInTheOrderOfTheList", Normalize_WhenMultiChoice_ShouldKeepTheStoredFormatInTheOrderOfTheList),
            ("MultiValues_WhenStoredValueHasAnUnknownName_ShouldIgnoreItAndRoundTrip", MultiValues_WhenStoredValueHasAnUnknownName_ShouldIgnoreItAndRoundTrip),
            ("""Normalize_WhenMailRecipients_ShouldRefuseAnInvalidAddress ("", true)""", () => Normalize_WhenMailRecipients_ShouldRefuseAnInvalidAddress("", true)),
            ("""Normalize_WhenMailRecipients_ShouldRefuseAnInvalidAddress ("it@example.com, direction@example.com", true)""", () => Normalize_WhenMailRecipients_ShouldRefuseAnInvalidAddress("it@example.com, direction@example.com", true)),
            ("""Normalize_WhenMailRecipients_ShouldRefuseAnInvalidAddress ("it@example.com, pas une adresse", false)""", () => Normalize_WhenMailRecipients_ShouldRefuseAnInvalidAddress("it@example.com, pas une adresse", false)),
            ("""Normalize_WhenMailRecipients_ShouldRefuseAnInvalidAddress ("it@exemple", false)""", () => Normalize_WhenMailRecipients_ShouldRefuseAnInvalidAddress("it@exemple", false)),
            ("""Normalize_WhenBoolean_ShouldAcceptFrenchAndEnglish ("oui", "true")""", () => Normalize_WhenBoolean_ShouldAcceptFrenchAndEnglish("oui", "true")),
            ("""Normalize_WhenBoolean_ShouldAcceptFrenchAndEnglish ("1", "true")""", () => Normalize_WhenBoolean_ShouldAcceptFrenchAndEnglish("1", "true")),
            ("""Normalize_WhenBoolean_ShouldAcceptFrenchAndEnglish ("false", "false")""", () => Normalize_WhenBoolean_ShouldAcceptFrenchAndEnglish("false", "false")),
            ("""Normalize_WhenIntegerInRange_ShouldGiveTheCanonicalValue (" 3 ", "3")""", () => Normalize_WhenIntegerInRange_ShouldGiveTheCanonicalValue(" 3 ", "3")),
            ("""Normalize_WhenIntegerInRange_ShouldGiveTheCanonicalValue ("10", "10")""", () => Normalize_WhenIntegerInRange_ShouldGiveTheCanonicalValue("10", "10")),
            ("Normalize_WhenDecimalWithComma_ShouldAcceptIt", Normalize_WhenDecimalWithComma_ShouldAcceptIt),
            ("""Normalize_WhenHostBackupTime_ShouldAcceptOnlyAReadableTime ("03:10", true)""", () => Normalize_WhenHostBackupTime_ShouldAcceptOnlyAReadableTime("03:10", true)),
            ("""Normalize_WhenHostBackupTime_ShouldAcceptOnlyAReadableTime (" 3:10 ", true)""", () => Normalize_WhenHostBackupTime_ShouldAcceptOnlyAReadableTime(" 3:10 ", true)),
            ("""Normalize_WhenHostBackupTime_ShouldAcceptOnlyAReadableTime ("25:99", false)""", () => Normalize_WhenHostBackupTime_ShouldAcceptOnlyAReadableTime("25:99", false)),
            ("""Normalize_WhenHostBackupTime_ShouldAcceptOnlyAReadableTime ("3h10", false)""", () => Normalize_WhenHostBackupTime_ShouldAcceptOnlyAReadableTime("3h10", false)),
            ("""Normalize_WhenHostBackupTime_ShouldAcceptOnlyAReadableTime ("", false)""", () => Normalize_WhenHostBackupTime_ShouldAcceptOnlyAReadableTime("", false)),
            ("""Normalize_WhenHealthCheckTime_ShouldAcceptEmptyOrAReadableTime ("", true)""", () => Normalize_WhenHealthCheckTime_ShouldAcceptEmptyOrAReadableTime("", true)),
            ("""Normalize_WhenHealthCheckTime_ShouldAcceptEmptyOrAReadableTime ("06:30", true)""", () => Normalize_WhenHealthCheckTime_ShouldAcceptEmptyOrAReadableTime("06:30", true)),
            ("""Normalize_WhenHealthCheckTime_ShouldAcceptEmptyOrAReadableTime ("6:30", true)""", () => Normalize_WhenHealthCheckTime_ShouldAcceptEmptyOrAReadableTime("6:30", true)),
            ("""Normalize_WhenHealthCheckTime_ShouldAcceptEmptyOrAReadableTime ("6h30", false)""", () => Normalize_WhenHealthCheckTime_ShouldAcceptEmptyOrAReadableTime("6h30", false)),
            ("""Normalize_WhenHealthCheckTime_ShouldAcceptEmptyOrAReadableTime ("24:00", false)""", () => Normalize_WhenHealthCheckTime_ShouldAcceptEmptyOrAReadableTime("24:00", false)),
            ("AsInteger_WhenStoredValueIsUnreadable_ShouldFallBackToTheDefault", AsInteger_WhenStoredValueIsUnreadable_ShouldFallBackToTheDefault),
            ("DefaultInteger_ShouldReadTheDeclaredDefault", DefaultInteger_ShouldReadTheDeclaredDefault));

        void IntegerOf_WhenValueIsMissingUnreadableOrNotRead_ShouldFallBackToTheDefault() =>
            Assert.Multiple(() =>
            {
                Assert.That(SettingRules.IntegerOf(_Integer, new Dictionary<string, string> { ["test.entier"] = "5" }), Is.EqualTo(5));
                Assert.That(SettingRules.IntegerOf(_Integer, new Dictionary<string, string> { ["test.entier"] = "abc" }), Is.EqualTo(2));
                Assert.That(SettingRules.IntegerOf(_Integer, new Dictionary<string, string>()), Is.EqualTo(2));
                Assert.That(SettingRules.IntegerOf(_Integer, null), Is.EqualTo(2));
            });

        void Normalize_WhenIntegerInvalid_ShouldExplainInFrench(string input, string expected)
        {
            var (value, error) = SettingRules.Normalize(_Integer, input);

            Assert.Multiple(() =>
            {
                Assert.That(value, Is.Null);
                Assert.That(error, Does.Contain(expected).And.Contain("Déplacements"));
            });
        }

        void Normalize_WhenMultiChoice_ShouldKeepTheStoredFormatInTheOrderOfTheList()
        {
            Assert.Multiple(() =>
            {
                Assert.That(_Gestures.Type, Is.EqualTo(SettingType.MultiChoice));
                Assert.That(SettingRules.Normalize(_Gestures, _Gestures.Default).Value, Is.EqualTo("demarrer,arreter,redemarrer"), "la valeur stockée par défaut ne change pas");
                Assert.That(SettingRules.Normalize(_Gestures, " Redemarrer , demarrer,demarrer ").Value, Is.EqualTo("demarrer,redemarrer"));
                Assert.That(SettingRules.Normalize(_Gestures, "").Value, Is.EqualTo(""), "rien de coché : aucun geste");
                Assert.That(SettingRules.Normalize(_Gestures, "demarrer,supprimer").Error, Is.Not.Null, "un geste hors de la liste est refusé");
            });
        }

        void MultiValues_WhenStoredValueHasAnUnknownName_ShouldIgnoreItAndRoundTrip()
        {
            var picked = SettingRules.MultiValues(_Gestures.Choices, "arreter,inconnu,REDEMARRERSERVICE");
            Assert.Multiple(() =>
            {
                Assert.That(picked, Is.EquivalentTo(new[] { "arreter", "redemarrerservice" }));
                Assert.That(SettingRules.ToMultiValue(_Gestures.Choices, picked), Is.EqualTo("arreter,redemarrerservice"));
                Assert.That(SettingRules.MultiLabels(_Gestures.Choices, "arreter,redemarrerservice"), Is.EqualTo(new[] { "Arrêter", "Redémarrer un service" }));
            });
        }

        void Normalize_WhenChoiceInAnotherCase_ShouldKeepTheDeclaredValueAndRefuseUnknownOnes()
        {
            Assert.Multiple(() =>
            {
                Assert.That(SettingRules.Normalize(_Choice, "MANUEL").Value, Is.EqualTo("manuel"));
                Assert.That(SettingRules.Normalize(_Choice, "autre").Error, Does.Contain("Automatique, Manuel"));
            });
        }

        // <summary>A wrong address is refused: once saved, it made the whole report mail fail.</summary>
        void Normalize_WhenMailRecipients_ShouldRefuseAnInvalidAddress(string input, bool accepted) =>
            Assert.Multiple(() =>
            {
                Assert.That(SettingRules.Validate(RapportMailSettings.Recipients, input) is null, Is.EqualTo(accepted));
                Assert.That(SettingRules.Validate(MailSauvegardeSettings.Recipients, input) is null, Is.EqualTo(accepted));
            });

        void Normalize_WhenBoolean_ShouldAcceptFrenchAndEnglish(string input, string expected)
        {
            var definition = new SettingDefinition("test.oui-non", SettingGroups.Labo, "Option", "", SettingType.Boolean, "false");

            Assert.That(SettingRules.Normalize(definition, input).Value, Is.EqualTo(expected));
        }

        void Normalize_WhenIntegerInRange_ShouldGiveTheCanonicalValue(string input, string expected) =>
            Assert.That(SettingRules.Normalize(_Integer, input), Is.EqualTo(((string?)expected, (string?)null)));

        void Normalize_WhenDecimalWithComma_ShouldAcceptIt() =>
            Assert.That(SettingRules.Normalize(_Decimal, "0,85").Value, Is.EqualTo("0.85"));

        // <summary>"25:99" is refused: once saved, it made the night backup start at 03:10 without saying so.</summary>
        void Normalize_WhenHostBackupTime_ShouldAcceptOnlyAReadableTime(string input, bool accepted) =>
            Assert.That(SettingRules.Validate(SauvegardeHoteSettings.Time, input) is null, Is.EqualTo(accepted));

        // <summary>The time of the Health check is empty by default (interval only), otherwise a readable time.</summary>
        void Normalize_WhenHealthCheckTime_ShouldAcceptEmptyOrAReadableTime(string input, bool accepted) =>
            Assert.That(SettingRules.Validate(HealthSettings.CheckTime, input) is null, Is.EqualTo(accepted));

        void AsInteger_WhenStoredValueIsUnreadable_ShouldFallBackToTheDefault() =>
            Assert.That(SettingRules.AsInteger(_Integer, "abc"), Is.EqualTo(2));

        void DefaultInteger_ShouldReadTheDeclaredDefault() => Assert.That(SettingRules.DefaultInteger(_Integer), Is.EqualTo(2));
    }

    [Test]
    [SetCulture("fr-FR")]
    public void Normalize_WhenALargeBoundIsExceeded_ShouldGroupTheThousands()
    {
        var large = new SettingDefinition("test.grand", SettingGroups.Security, "Export", "", SettingType.Integer, "10000", Min: 1, Max: 100000, Unit: "entrées");

        var (_, error) = SettingRules.Normalize(large, "100001");

        Assert.That(Regex.Replace(error ?? "", @"\s", " "), Does.Contain("au plus 100 000 entrées"));
    }
}

[TestFixture]
public sealed partial class SettingsCatalogTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("All_ShouldHaveUniqueStableKeysAndKnownGroups", All_ShouldHaveUniqueStableKeysAndKnownGroups),
            ("OrderRefusal_WhenTheVmIpRangeWouldCross_ShouldRefuseAndOtherwiseAccept", OrderRefusal_WhenTheVmIpRangeWouldCross_ShouldRefuseAndOtherwiseAccept),
            ("OrderRefusal_WhenAWarningThresholdWouldCrossItsCriticalOne_ShouldRefuse", OrderRefusal_WhenAWarningThresholdWouldCrossItsCriticalOne_ShouldRefuse),
            ("OrderedPairs_ShouldHoldTheirOrderByDefaultAndCoverEveryWarningCriticalNaming", OrderedPairs_ShouldHoldTheirOrderByDefaultAndCoverEveryWarningCriticalNaming),
            ("All_ShouldHaveDefaultsThatPassTheirOwnRules", All_ShouldHaveDefaultsThatPassTheirOwnRules),
            ("Find_ShouldReturnTheDeclaredDefinition", Find_ShouldReturnTheDeclaredDefinition));

        void All_ShouldHaveUniqueStableKeysAndKnownGroups()
        {
            var all = SettingsCatalog.All;

            Assert.Multiple(() =>
            {
                Assert.That(all, Is.Not.Empty);
                Assert.That(all.Select(d => d.Key), Is.Unique);
                Assert.That(all.Select(d => d.Key), Has.All.Matches<string>(k => k is not null && KeyRegex().IsMatch(k)));
                Assert.That(all.Select(d => d.Group), Has.All.Matches<string>(g => g is not null && SettingGroups.All.Contains(g)));
                Assert.That(all.Select(d => d.Label), Has.All.Not.Empty);
                Assert.That(all.Select(d => d.Description), Has.All.Not.Empty);
            });
        }

        void OrderRefusal_WhenAWarningThresholdWouldCrossItsCriticalOne_ShouldRefuse()
        {
            // Storage 85 / 95 (integers), CPU overcommit 4 / 8 (decimal), certificate 30 / 7 days (the critical one is the smallest).
            double Current(SettingDefinition d) => d.Default == "" ? 0 : double.Parse(d.Default, System.Globalization.CultureInfo.InvariantCulture);

            Assert.Multiple(() =>
            {
                Assert.That(SettingRules.OrderRefusal(HealthSettings.StorageWarningPercent, 96.0, Current), Does.Contain("95"));
                Assert.That(SettingRules.OrderRefusal(HealthSettings.StorageCriticalPercent, 80.0, Current), Does.Contain("85"));
                Assert.That(SettingRules.OrderRefusal(HealthSettings.CpuOvercommitWarning, 8.5, Current), Does.Contain("8"));
                Assert.That(SettingRules.OrderRefusal(HealthSettings.CertificateCriticalDays, 31.0, Current), Does.Contain("30"), "jours : critique ≤ avertissement");
                Assert.That(SettingRules.OrderRefusal(HealthSettings.CertificateWarningDays, 5.0, Current), Does.Contain("7"));
                Assert.That(SettingRules.OrderRefusal(HealthSettings.StorageWarningPercent, 95.0, Current), Is.Null, "égaux : permis");
                Assert.That(SettingRules.OrderRefusal(HealthSettings.StorageWarningPercent, 60.0, Current), Is.Null);
            });
        }

        void OrderedPairs_ShouldHoldTheirOrderByDefaultAndCoverEveryWarningCriticalNaming()
        {
            double Default(SettingDefinition d) => double.Parse(d.Default, System.Globalization.CultureInfo.InvariantCulture);
            var inPairs = SettingRules.OrderedPairs.SelectMany(p => new[] { p.Low.Key, p.High.Key }).ToHashSet();
            // Every "…-avertissement" / "…-critique" pair of the catalog is set in order.
            var missing = SettingsCatalog.All
                .Where(d => d.Key.EndsWith("-critique", StringComparison.Ordinal) && !inPairs.Contains(d.Key))
                .Select(d => d.Key)
                .ToList();

            Assert.Multiple(() =>
            {
                Assert.That(SettingRules.OrderedPairs.Where(p => Default(p.Low) > Default(p.High)).Select(p => p.Low.Key), Is.Empty, "défauts dans l'ordre");
                Assert.That(missing, Is.Empty, "critique sans paire ordonnée");
            });
        }

        void OrderRefusal_WhenTheVmIpRangeWouldCross_ShouldRefuseAndOtherwiseAccept()
        {
            long Current(SettingDefinition d) => d == NouvelleVmSettings.VmIpFrom ? 50 : d == NouvelleVmSettings.VmIpTo ? 149 : 0;

            Assert.Multiple(() =>
            {
                Assert.That(SettingRules.OrderRefusal(NouvelleVmSettings.VmIpFrom, 150, Current), Does.Contain("149"), "de après à");
                Assert.That(SettingRules.OrderRefusal(NouvelleVmSettings.VmIpTo, 49, Current), Does.Contain("50"), "à avant de");
                Assert.That(SettingRules.OrderRefusal(NouvelleVmSettings.VmIpFrom, 149, Current), Is.Null, "égal : une seule IP");
                Assert.That(SettingRules.OrderRefusal(NouvelleVmSettings.VmIpTo, 254, Current), Is.Null);
                Assert.That(SettingRules.OrderRefusal(NouvelleVmSettings.DhcpStart, 250, Current), Is.Null, "hors paire");
                Assert.That((NouvelleVmSettings.VmIpFrom.Default, NouvelleVmSettings.VmIpTo.Default), Is.EqualTo(("2", "254")), "neutres d'office");
            });
        }

        void All_ShouldHaveDefaultsThatPassTheirOwnRules()
        {
            foreach (var definition in SettingsCatalog.All)
                Assert.That(SettingRules.Validate(definition, definition.Default), Is.Null, definition.Key);
        }

        void Find_ShouldReturnTheDeclaredDefinition() =>
            Assert.That(SettingsCatalog.Find(OperationsSettings.MigrationParallelDefault.Key), Is.SameAs(OperationsSettings.MigrationParallelDefault));
    }

    [GeneratedRegex("^[a-z0-9]+(\\.[a-z0-9-]+)+$", RegexOptions.CultureInvariant)]
    private static partial Regex KeyRegex();

    [TestCase("operations.failles.debian-site")]
    [TestCase("operations.failles.fin-de-support")]
    public void WebLink_WhenJavascriptTrackerSite_ShouldRefuse(string key)
    {
        var definition = new[] { FaillesSettings.DebianTrackerSite, FaillesSettings.EndOfLifeUrl }.Single(d => d.Key == key);

        Assert.Multiple(() =>
        {
            Assert.That(SettingRules.Validate(definition, "javascript:alert(1)"), Is.Not.Null);
            Assert.That(SettingRules.Validate(definition, "data:text/html,x"), Is.Not.Null);
            Assert.That(SettingRules.Validate(definition, "https://tracker.example.org/tracker"), Is.Null);
        });
    }

    [TestCase("http://scripts.example.org/connecteur.sh")]
    [TestCase("pas une adresse")]
    [TestCase("https://scripts.example.org/connecteur.sh\"; touch /tmp/x; \"")]
    [TestCase("https://scripts.example.org/$(id).sh")]
    public void ConnecteurLxcScript_WhenNotAShellSafeHttpsUrl_ShouldRefuse(string value) =>
        Assert.That(SettingRules.Validate(ZoneSettings.ConnecteurLxcScript, value), Is.Not.Null);

    [TestCase("")]
    [TestCase("https://scripts.example.org/wilco/connecteur-lxc.sh")]
    [TestCase("https://scripts.example.org/wilco/connecteur-lxc.sh?version=1&canal=stable")]
    public void ConnecteurLxcScript_WhenEmptyOrShellSafeHttpsUrl_ShouldAccept(string value) =>
        Assert.That(SettingRules.Validate(ZoneSettings.ConnecteurLxcScript, value), Is.Null);

    [TestCase("https://user:secret@scripts.example.org/connecteur.sh", "identifiants")]
    [TestCase("https://user@scripts.example.org/connecteur.sh", "identifiants")]
    [TestCase("https://scripts.example.org/it's.sh", "apostrophe")]
    [TestCase("https://scripts.example.org/é.sh", "seulement")]
    [TestCase("https://scripts.example.org/a.sh;reboot", "seulement")]
    [TestCase("http://scripts.example.org/a.sh", "https")]
    public void ConnecteurLxcScript_WhenRefused_ShouldSayWhy(string value, string expectedPart) =>
        Assert.That(SettingRules.Validate(ZoneSettings.ConnecteurLxcScript, value), Does.Contain(expectedPart));
    // Application name or support link with an invisible character: shown backwards or misleading everywhere.
    [TestCase("wil\u202Eco")]
    [TestCase("wil\u200Bco")]
    [TestCase("wil\u2066co")]
    public void Validate_WhenATextCarriesAHiddenCharacter_ShouldRefuse(string value) =>
        Assert.Multiple(() =>
        {
            Assert.That(SettingRules.Validate(IdentitySettings.AppName, value), Is.Not.Null);
            Assert.That(SettingRules.Validate(IdentitySettings.SupportUrl, "https://" + value + ".example.test"), Is.Not.Null);
        });

    [Test]
    public void Validate_WhenAMultiLineTextHasLineBreaksAndTabs_ShouldAcceptThem() =>
        Assert.That(SettingRules.Validate(new SettingDefinition("essai.liste", SettingGroups.Operations, "Liste", "", SettingType.Text, ""), "a\r\nb\tc"), Is.Null);
}
