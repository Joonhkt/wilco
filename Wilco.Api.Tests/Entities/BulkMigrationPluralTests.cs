using System.Globalization;
using Entities.Localization;
using Entities.Resources;

namespace Wilco.Api.Tests.Entities;

/// <summary>"Migrate" dialog of the inventory with a single VM: "Migrate 1 VMs" in English.</summary>
[TestFixture]
public sealed class BulkMigrationPluralTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("BulkMigrationDialog_WhenOneVm_ShouldPickTheSingularTexts", BulkMigrationDialog_WhenOneVm_ShouldPickTheSingularTexts),
            ("Titles_WhenOneVmMigrates_ShouldUseTheSingularInEnglish", Titles_WhenOneVmMigrates_ShouldUseTheSingularInEnglish),
            ("""English_WhenOneVmMigrates_ShouldUseTheSingular ("Migrer 1 VM", "Migrate 1 VM")""", () => English_WhenOneVmMigrates_ShouldUseTheSingular("Migrer 1 VM", "Migrate 1 VM")),
            ("""English_WhenOneVmMigrates_ShouldUseTheSingular ("Migrer 1 VM vers {0}", "Migrate 1 VM to {0}")""", () => English_WhenOneVmMigrates_ShouldUseTheSingular("Migrer 1 VM vers {0}", "Migrate 1 VM to {0}")),
            ("""English_WhenOneVmMigrates_ShouldUseTheSingular ("pilote 1 VM (en HA)", "drives 1 VM (under HA)")""", () => English_WhenOneVmMigrates_ShouldUseTheSingular("pilote 1 VM (en HA)", "drives 1 VM (under HA)")));

        void BulkMigrationDialog_WhenOneVm_ShouldPickTheSingularTexts()
        {
            var source = ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", "Vms", "BulkMigrationDialog.razor"));

            Assert.Multiple(() =>
            {
                Assert.That(source, Does.Contain("T(\"Migrer 1 VM\")"));
                Assert.That(source, Does.Contain("Messages.Ui_BulkMigrate_Title_One"));
                Assert.That(source, Does.Not.Contain("$\"{plan.GuestCount} VM\""));
            });
        }

        void Titles_WhenOneVmMigrates_ShouldUseTheSingularInEnglish()
        {
            using var _ = new CultureScope(Languages.EnglishCulture);

            Assert.Multiple(() =>
            {
                Assert.That(string.Format(CultureInfo.CurrentCulture, Messages.Ui_BulkMigrate_Title_One, "pve2"), Is.EqualTo("Migrate 1 VM to pve2"));
                Assert.That(string.Format(CultureInfo.CurrentCulture, Messages.Job_BulkMigration_Title_One, "pve2"), Is.EqualTo("Migration of 1 VM to pve2"));
            });
        }

        void English_WhenOneVmMigrates_ShouldUseTheSingular(string french, string english) =>
            Assert.That(Text.English.GetValueOrDefault(french), Is.EqualTo(english));
    }
}
