using Entities.Services;
using Entities.Settings;

namespace Wilco.Api.Tests.Entities;

/// <summary>Compact CPU / RAM indicator of the Inventory: level, fill, configured value, shape and setting.</summary>
[TestFixture]
[SetCulture("fr-FR")]
public sealed class ResourceMeterRulesTests
{
    private static readonly (int Warning, int Critical) Health = (80, 95);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Level_WhenRunning_ShouldBeBlueThenOrangeFromWarningThenRedFromCritical", Level_WhenRunning_ShouldBeBlueThenOrangeFromWarningThenRedFromCritical),
            ("FillText_ShouldBeBoundedAndEmptyWhenInactive", FillText_ShouldBeBoundedAndEmptyWhenInactive),
            ("Memory_ShouldBeGibibytesWithoutUnit", Memory_ShouldBeGibibytesWithoutUnit),
            ("Effective_ShouldKeepAKnownShapeAndFallBackToTheBar", Effective_ShouldKeepAKnownShapeAndFallBackToTheBar),
            ("Setting_ShouldDefaultToTheBarWithTheThreeShapes_PublicAndInTheInterfaceGroup", Setting_ShouldDefaultToTheBarWithTheThreeShapes_PublicAndInTheInterfaceGroup),
            ("InventoryColumns_ShouldMergeVcpuIntoCpu_AndKeepTheNameRoom", InventoryColumns_ShouldMergeVcpuIntoCpu_AndKeepTheNameRoom),
            ("Thresholds_WhenSettingsAreRead_ShouldFollowThemWithTheCriticalNeverUnderTheWarning", Thresholds_WhenSettingsAreRead_ShouldFollowThemWithTheCriticalNeverUnderTheWarning),
            ("Level_WhenStoppedOrTemplate_ShouldBeOffWhateverTheUsage (0.0)", () => Level_WhenStoppedOrTemplate_ShouldBeOffWhateverTheUsage(0.0)),
            ("Level_WhenStoppedOrTemplate_ShouldBeOffWhateverTheUsage (0.97)", () => Level_WhenStoppedOrTemplate_ShouldBeOffWhateverTheUsage(0.97)),
            ("Level_WhenThresholdsAreCustom_ShouldFollowThem", Level_WhenThresholdsAreCustom_ShouldFollowThem),
            ("Percent_ShouldRoundAndStayBetweenZeroAndAHundred (0.005, 1)", () => Percent_ShouldRoundAndStayBetweenZeroAndAHundred(0.005, 1)),
            ("Percent_ShouldRoundAndStayBetweenZeroAndAHundred (0.004, 0)", () => Percent_ShouldRoundAndStayBetweenZeroAndAHundred(0.004, 0)),
            ("Percent_ShouldRoundAndStayBetweenZeroAndAHundred (0.845, 85)", () => Percent_ShouldRoundAndStayBetweenZeroAndAHundred(0.845, 85)),
            ("Percent_ShouldRoundAndStayBetweenZeroAndAHundred (3.0, 100)", () => Percent_ShouldRoundAndStayBetweenZeroAndAHundred(3.0, 100)),
            ("Percent_ShouldRoundAndStayBetweenZeroAndAHundred (double.NaN, 0)", () => Percent_ShouldRoundAndStayBetweenZeroAndAHundred(double.NaN, 0)),
            ("""Cores_ShouldShowTheConfiguredCountOrADash (8, "8")""", () => Cores_ShouldShowTheConfiguredCountOrADash(8, "8")),
            ("""Cores_ShouldShowTheConfiguredCountOrADash (64, "64")""", () => Cores_ShouldShowTheConfiguredCountOrADash(64, "64")),
            ("""Cores_ShouldShowTheConfiguredCountOrADash (0, "—")""", () => Cores_ShouldShowTheConfiguredCountOrADash(0, "—")),
            ("Thresholds_WhenNothingIsRead_ShouldBeTheHealthRamDefaults", Thresholds_WhenNothingIsRead_ShouldBeTheHealthRamDefaults));

        void Level_WhenRunning_ShouldBeBlueThenOrangeFromWarningThenRedFromCritical()
        {
            var faults = new List<string>();
            (double Ratio, MeterLevel Expected)[] table =
            [
                (0.0, MeterLevel.Ok),
                (0.35, MeterLevel.Ok),
                (0.794, MeterLevel.Ok),
                (0.795, MeterLevel.Warning),
                (0.80, MeterLevel.Warning),
                (0.84, MeterLevel.Warning),
                (0.944, MeterLevel.Warning),
                (0.949, MeterLevel.Critical),
                (0.95, MeterLevel.Critical),
                (1.0, MeterLevel.Critical),
                (1.7, MeterLevel.Critical),
            ];

            // Compared to the displayed (rounded) percentage: an indicator saying "95%" is red, one saying "79%" is blue.
            foreach (var (ratio, expected) in table)
            {
                var level = ResourceMeterRules.Level(ratio, active: true, Health);
                if (level != expected)
                    faults.Add($"{ratio} : attendu {expected}, obtenu {level}");
            }

            Assert.That(faults, Is.Empty, string.Join("\n", faults));
        }

        void FillText_ShouldBeBoundedAndEmptyWhenInactive()
        {
            var faults = new List<string>();
            (double Ratio, bool Active, string Expected)[] table =
            [
                (0.0, true, "0"),
                (0.35, true, "35"),
                (0.0449, true, "4.5"),
                (2.0, true, "100"),
                (-1.0, true, "0"),
                (double.NaN, true, "0"),
                (0.55, false, "0"),
            ];

            foreach (var (ratio, active, expected) in table)
            {
                var text = ResourceMeterRules.FillText(ratio, active);
                if (text != expected)
                    faults.Add($"{ratio} actif={active} : attendu {expected}, obtenu {text}");
            }

            Assert.That(faults, Is.Empty, string.Join("\n", faults));
        }

        void Memory_ShouldBeGibibytesWithoutUnit()
        {
            var faults = new List<string>();
            (long Bytes, string Expected)[] table =
            [
                (4L * 1024 * 1024 * 1024, "4"),
                (512L * 1024 * 1024 * 1024, "512"),
                (512L * 1024 * 1024, "0,5"),
                (2560L * 1024 * 1024, "2,5"),
                (128L * 1024 * 1024, "0,13"),
                (0L, "—"),
            ];

            foreach (var (bytes, expected) in table)
            {
                var text = ResourceMeterRules.Memory(bytes);
                if (text != expected)
                    faults.Add($"{bytes} octets : attendu {expected}, obtenu {text}");
            }

            Assert.That(faults, Is.Empty, string.Join("\n", faults));
        }

        void Effective_ShouldKeepAKnownShapeAndFallBackToTheBar()
        {
            var faults = new List<string>();
            (string? Configured, string Expected)[] table =
            [
                ("barre", "barre"),
                (" ANNEAU ", "anneau"),
                ("demi", "demi"),
                ("pastille", "barre"),
                ("", "barre"),
                (null, "barre"),
            ];

            foreach (var (configured, expected) in table)
            {
                var shape = MeterShapes.Effective(configured);
                if (shape != expected)
                    faults.Add($"« {configured} » : attendu {expected}, obtenu {shape}");
            }

            Assert.That(faults, Is.Empty, string.Join("\n", faults));
        }

        void Setting_ShouldDefaultToTheBarWithTheThreeShapes_PublicAndInTheInterfaceGroup()
        {
            var setting = InterfaceSettings.InventoryMeterShape;

            Assert.Multiple(() =>
            {
                Assert.That(setting.Group, Is.EqualTo(SettingGroups.Interface));
                Assert.That(setting.Default, Is.EqualTo(MeterShapes.Bar), "la barre, quel que soit le thème");
                Assert.That(setting.Public, Is.True, "la page de l'Inventaire le lit");
                Assert.That(setting.Choices!.Select(c => c.Value), Is.EqualTo(new[] { MeterShapes.Bar, MeterShapes.Ring, MeterShapes.Half }));
            });
        }

        void InventoryColumns_ShouldMergeVcpuIntoCpu_AndKeepTheNameRoom()
        {
            Assert.Multiple(() =>
            {
                Assert.That(InventoryColumns.Fixed, Has.Count.EqualTo(10));
                Assert.That(InventoryColumns.Folding.Select(c => c.Position), Is.EqualTo(new[] { 10, 7, 8, 9, 6 }), "OS, Tags, HA, Services, Disque");
            });
        }

        void Thresholds_WhenSettingsAreRead_ShouldFollowThemWithTheCriticalNeverUnderTheWarning()
        {
            var values = new Dictionary<string, string> { [HealthSettings.NodeRamPercent.Key] = "85", [HealthSettings.NodeRamCriticalPercent.Key] = "70" };

            Assert.That(ResourceMeterRules.Thresholds(values), Is.EqualTo((85, 85)));
        }

        void Level_WhenStoppedOrTemplate_ShouldBeOffWhateverTheUsage(double ratio) =>
            Assert.That(ResourceMeterRules.Level(ratio, active: false, Health), Is.EqualTo(MeterLevel.Off));

        void Level_WhenThresholdsAreCustom_ShouldFollowThem() =>
            Assert.That(ResourceMeterRules.Level(0.72, active: true, (70, 90)), Is.EqualTo(MeterLevel.Warning));

        void Percent_ShouldRoundAndStayBetweenZeroAndAHundred(double ratio, int expected) =>
            Assert.That(ResourceMeterRules.Percent(ratio), Is.EqualTo(expected));

        void Cores_ShouldShowTheConfiguredCountOrADash(int cores, string expected) =>
            Assert.That(ResourceMeterRules.Cores(cores), Is.EqualTo(expected));

        void Thresholds_WhenNothingIsRead_ShouldBeTheHealthRamDefaults() =>
            Assert.That(ResourceMeterRules.Thresholds(null), Is.EqualTo((80, 95)));
    }
}
