using Entities.Models;
using Entities.Services;
using Entities.Validation;

namespace Wilco.Api.Tests.Entities;

/// <summary>Maintenance window of a client: reading, "within the window now", readable text, validation.</summary>
[TestFixture]
public sealed class MaintenanceWindowTests
{
    // Mardi 6 octobre 2026.
    private static DateTime Tuesday(int hour, int minute = 0) => new(2026, 10, 6, hour, minute, 0, DateTimeKind.Local);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("IsOpen_ShouldFollowDaysHoursAndSlotsThatCrossMidnight", IsOpen_ShouldFollowDaysHoursAndSlotsThatCrossMidnight),
            ("Describe_WhenThreeDaysOrMoreFollowEachOther_ShouldAbbreviateRange", Describe_WhenThreeDaysOrMoreFollowEachOther_ShouldAbbreviateRange),
            ("Parse_WhenDaysAndHours_ShouldReadEachSlot", Parse_WhenDaysAndHours_ShouldReadEachSlot),
            ("Describe_ShouldGiveFrenchDaysAndHours", Describe_ShouldGiveFrenchDaysAndHours),
            ("Validator_ShouldAcceptEmptyOrReadableWindowAndRefuseTheRest", Validator_ShouldAcceptEmptyOrReadableWindowAndRefuseTheRest),
            ("""Parse_ShouldUnderstandRangesFullNamesAndEveryDay ("lun-ven 19h-7h", 5)""", () => Parse_ShouldUnderstandRangesFullNamesAndEveryDay("lun-ven 19h-7h", 5)),
            ("""Parse_ShouldUnderstandRangesFullNamesAndEveryDay ("Lundi, Mercredi 22:00-23:00", 2)""", () => Parse_ShouldUnderstandRangesFullNamesAndEveryDay("Lundi, Mercredi 22:00-23:00", 2)),
            ("""Parse_ShouldUnderstandRangesFullNamesAndEveryDay ("tous 22:00-06:00", 7)""", () => Parse_ShouldUnderstandRangesFullNamesAndEveryDay("tous 22:00-06:00", 7)),
            ("""Parse_ShouldUnderstandRangesFullNamesAndEveryDay ("ven-lun 01:00-02:00", 4)""", () => Parse_ShouldUnderstandRangesFullNamesAndEveryDay("ven-lun 01:00-02:00", 4)),
            ("""Parse_WhenUnreadable_ShouldBeNull ("")""", () => Parse_WhenUnreadable_ShouldBeNull("")),
            ("""Parse_WhenUnreadable_ShouldBeNull ("demain 20:00-23:00")""", () => Parse_WhenUnreadable_ShouldBeNull("demain 20:00-23:00")),
            ("""Parse_WhenUnreadable_ShouldBeNull ("mar 25:00-26:00")""", () => Parse_WhenUnreadable_ShouldBeNull("mar 25:00-26:00")),
            ("""Parse_WhenUnreadable_ShouldBeNull ("mar,jeu")""", () => Parse_WhenUnreadable_ShouldBeNull("mar,jeu")));

        void IsOpen_ShouldFollowDaysHoursAndSlotsThatCrossMidnight()
        {
            var evening = MaintenanceWindow.Parse("mar,jeu 20:00-23:00")!;
            var night = MaintenanceWindow.Parse("lun-ven 19h-7h")!;

            Assert.Multiple(() =>
            {
                Assert.That(MaintenanceWindow.IsOpen(evening, Tuesday(21)), Is.True);
                Assert.That(MaintenanceWindow.IsOpen(evening, Tuesday(23)), Is.False, "fin exclue");
                Assert.That(MaintenanceWindow.IsOpen(evening, Tuesday(21).AddDays(1)), Is.False, "mercredi");
                Assert.That(MaintenanceWindow.IsOpen(night, Tuesday(6)), Is.True, "lendemain matin de lundi soir");
                Assert.That(MaintenanceWindow.IsOpen(night, Tuesday(12)), Is.False);
                Assert.That(MaintenanceWindow.IsOpen(night, new DateTime(2026, 10, 11, 6, 0, 0, DateTimeKind.Local)), Is.False, "dimanche matin : samedi soir hors fenêtre");
                Assert.That(MaintenanceWindow.IsOpen(night, new DateTime(2026, 10, 10, 6, 0, 0, DateTimeKind.Local)), Is.True, "samedi matin : suite du vendredi soir");
            });
        }

        void Describe_WhenThreeDaysOrMoreFollowEachOther_ShouldAbbreviateRange()
        {
            Assert.Multiple(() =>
            {
                Assert.That(MaintenanceWindow.Describe(MaintenanceWindow.Parse("lun,mar,mer,jeu,ven 19:00-07:00")!), Is.EqualTo("lun.–ven., 19:00 – 07:00"));
                Assert.That(MaintenanceWindow.Describe(MaintenanceWindow.Parse("mer-sam 21h-23h")!), Is.EqualTo("mer.–sam., 21:00 – 23:00"));
                Assert.That(MaintenanceWindow.Describe(MaintenanceWindow.Parse("sam,dim 06:00-08:00")!), Is.EqualTo("samedi et dimanche, 06:00 – 08:00"), "deux jours : en entier");
                Assert.That(MaintenanceWindow.Describe(MaintenanceWindow.Parse("dim 06:00-10:00")!), Is.EqualTo("dimanche, 06:00 – 10:00"));
                Assert.That(MaintenanceWindow.Describe(MaintenanceWindow.Parse("lun,mer,ven 7h-8h")!), Is.EqualTo("lundi, mercredi et vendredi, 07:00 – 08:00"), "pas à la suite : en entier");
            });
        }

        void Parse_WhenDaysAndHours_ShouldReadEachSlot()
        {
            var slots = MaintenanceWindow.Parse("mar,jeu 20:00-23:00; sam 8h-12h30");

            Assert.Multiple(() =>
            {
                Assert.That(slots, Has.Count.EqualTo(2));
                Assert.That(slots![0].Days, Is.EquivalentTo(new[] { DayOfWeek.Tuesday, DayOfWeek.Thursday }));
                Assert.That((slots[0].Start, slots[0].End), Is.EqualTo((new TimeOnly(20, 0), new TimeOnly(23, 0))));
                Assert.That((slots[1].Start, slots[1].End), Is.EqualTo((new TimeOnly(8, 0), new TimeOnly(12, 30))));
            });
        }

        void Describe_ShouldGiveFrenchDaysAndHours()
        {
            Assert.Multiple(() =>
            {
                Assert.That(MaintenanceWindow.Describe(MaintenanceWindow.Parse("mar,jeu 20:00-23:00")!), Is.EqualTo("mardi et jeudi, 20:00 – 23:00"));
                Assert.That(MaintenanceWindow.Describe(MaintenanceWindow.Parse("lun,mer,ven 7h-8h")!), Is.EqualTo("lundi, mercredi et vendredi, 07:00 – 08:00"));
                Assert.That(MaintenanceWindow.Describe(MaintenanceWindow.Parse("tous 22:00-06:00")!), Is.EqualTo("tous les jours, 22:00 – 06:00"));
                Assert.That(MaintenanceWindow.Describe(MaintenanceWindow.Parse("lun-ven 19h-7h")!), Is.EqualTo("lun.–ven., 19:00 – 07:00"), "jours à la suite abrégés");
            });
        }

        void Validator_ShouldAcceptEmptyOrReadableWindowAndRefuseTheRest()
        {
            var request = new ClientUpsertRequest { Code = "acme", Name = "ACME", DatacenterId = "dc", Pool = "acme" };

            Assert.Multiple(() =>
            {
                Assert.That(ClientValidator.Upsert(request with { MaintenanceWindow = null }, isCreate: true), Is.Null);
                Assert.That(ClientValidator.Upsert(request with { MaintenanceWindow = "mar,jeu 20:00-23:00" }, isCreate: true), Is.Null);
                Assert.That(ClientValidator.Upsert(request with { MaintenanceWindow = "le soir" }, isCreate: true), Does.Contain("Fenêtre illisible"));
            });
        }

        void Parse_ShouldUnderstandRangesFullNamesAndEveryDay(string text, int days) =>
            Assert.That(MaintenanceWindow.Parse(text)?.Single().Days, Has.Count.EqualTo(days));

        void Parse_WhenUnreadable_ShouldBeNull(string text) => Assert.That(MaintenanceWindow.Parse(text), Is.Null);
    }
}
