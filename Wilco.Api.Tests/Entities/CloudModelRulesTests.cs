using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Cloud-init templates (pure core): tracked images, template mark, state of a box, old template, refresh due date.</summary>
[TestFixture]
public sealed class CloudModelRulesTests
{
    private static readonly CloudModelEntry _Debian = new(CloudImages.Find("debian-12")!, 9201);
    private static readonly DateOnly _Oct14 = new(2026, 10, 14);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Latest_ShouldGiveTheNewestModelImageItsVersionAndTheDatacentersThatHaveIt", Latest_ShouldGiveTheNewestModelImageItsVersionAndTheDatacentersThatHaveIt),
            ("ToggleCatalog_WhenAnImageIsCheckedOrUnchecked_ShouldGiveItTheNextNumberOrDropIt", ToggleCatalog_WhenAnImageIsCheckedOrUnchecked_ShouldGiveItTheNextNumberOrDropIt),
            ("IsLinkedCloneOf_ShouldSpotADiskBuiltOnTheModelBaseDisk", IsLinkedCloneOf_ShouldSpotADiskBuiltOnTheModelBaseDisk),
            ("NextSlot_WhenBeforeOrAfterTheHourOfTheDay_ShouldGiveThisWeekOrTheNext", NextSlot_WhenBeforeOrAfterTheHourOfTheDay_ShouldGiveThisWeekOrTheNext),
            ("Mark_WhenWrittenThenRead_ShouldGiveTheImageAndItsDate", Mark_WhenWrittenThenRead_ShouldGiveTheImageAndItsDate),
            ("DueSlot_WhenTheSlotIsPassedWithinTheWindowOrNot_ShouldGiveItOrNull", DueSlot_WhenTheSlotIsPassedWithinTheWindowOrNot_ShouldGiveItOrNull),
            ("OldMark_WhenWrittenThenRead_ShouldGiveTheReplacementDay", OldMark_WhenWrittenThenRead_ShouldGiveTheReplacementDay),
            ("State_WhenTheModelImageIsOlderThanThePublishedOne_ShouldBeStaleWithItsDate", State_WhenTheModelImageIsOlderThanThePublishedOne_ShouldBeStaleWithItsDate),
            ("AutoRefreshes_ShouldOnlyTouchAStaleModelOfATestDatacenter", AutoRefreshes_ShouldOnlyTouchAStaleModelOfATestDatacenter),
            ("Expired_WhenTheKeepingDelayIsReached_ShouldBeTrue", Expired_WhenTheKeepingDelayIsReached_ShouldBeTrue),
            ("State_WhenAVmOrTheModelOfAnotherImageHoldsTheNumber_ShouldBeTaken", State_WhenAVmOrTheModelOfAnotherImageHoldsTheNumber_ShouldBeTaken),
            ("OldName_ShouldAddTheDayAndStayAValidVmName", OldName_ShouldAddTheDayAndStayAValidVmName),
            ("Day_WhenReadOrUnreadable_ShouldGiveTheDayOrSunday", Day_WhenReadOrUnreadable_ShouldGiveTheDayOrSunday),
            ("ParseCatalog_WhenEntriesAreValidUnknownOrRepeated_ShouldKeepTheFirstValidOnes", ParseCatalog_WhenEntriesAreValidUnknownOrRepeated_ShouldKeepTheFirstValidOnes),
            ("State_WhenTheTemplateHasNoMark_ShouldUseItsCreationDate", State_WhenTheTemplateHasNoMark_ShouldUseItsCreationDate),
            ("State_WhenNothingIsUnderTheNumber_ShouldBeAbsent", State_WhenNothingIsUnderTheNumber_ShouldBeAbsent),
            ("IsLinkedCloneOf_ShouldIgnoreWhatIsNotADisk", IsLinkedCloneOf_ShouldIgnoreWhatIsNotADisk),
            ("Version_ShouldBeTheDateOfTheImportedFile", Version_ShouldBeTheDateOfTheImportedFile),
            ("ParseCatalog_WhenEmpty_ShouldGiveNothing", ParseCatalog_WhenEmpty_ShouldGiveNothing));

        void Latest_ShouldGiveTheNewestModelImageItsVersionAndTheDatacentersThatHaveIt()
        {
            var ubuntu = new CloudModelEntry(CloudImages.Find("ubuntu-2404")!, 9202);
            var rocky = new CloudModelEntry(CloudImages.Find("rocky-9")!, 9203);
            IReadOnlyList<CloudModelCellDto> lyon =
            [
                new() { ImageId = "debian-12", State = CloudModelState.UpToDate, ImageDate = _Oct14 },
                new() { ImageId = "ubuntu-2404", State = CloudModelState.Taken },
                new() { ImageId = "rocky-9", State = CloudModelState.Absent }
            ];
            IReadOnlyList<CloudModelCellDto> paris =
            [
                new() { ImageId = "debian-12", State = CloudModelState.Stale, ImageDate = new DateOnly(2026, 10, 2) },
                new() { ImageId = "ubuntu-2404", State = CloudModelState.Linked, ImageDate = new DateOnly(2026, 9, 30) }
            ];

            var latest = CloudModelRules.Latest([_Debian, ubuntu, rocky], [lyon, paris, lyon]);

            Assert.That(latest, Is.EqualTo(new[]
            {
                new CloudImageLatestDto { Id = "debian-12", Date = _Oct14, Version = "20261014", Datacenters = 2, Total = 3 },
                new CloudImageLatestDto { Id = "ubuntu-2404", Date = new DateOnly(2026, 9, 30), Version = "20260930", Datacenters = 1, Total = 3 },
                new CloudImageLatestDto { Id = "rocky-9", Total = 3 }
            }));
        }

        void ToggleCatalog_WhenAnImageIsCheckedOrUnchecked_ShouldGiveItTheNextNumberOrDropIt()
        {
            const string catalog = "debian-12=9201, ubuntu-2404=9202, rocky-9=9203";

            Assert.Multiple(() =>
            {
                Assert.That(CloudModelRules.ToggleCatalog(catalog, "debian-13", true, 9201), Is.EqualTo("debian-12=9201, ubuntu-2404=9202, rocky-9=9203, debian-13=9204"));
                Assert.That(CloudModelRules.ToggleCatalog(catalog, "ubuntu-2404", false, 9201), Is.EqualTo("debian-12=9201, rocky-9=9203"), "les autres gardent leur n°");
                Assert.That(CloudModelRules.ToggleCatalog("", "alma-9", true, 9201), Is.EqualTo("alma-9=9201"), "premier n° sans aucune image");
                Assert.That(CloudModelRules.ToggleCatalog(catalog, "debian-12", true, 9201), Is.EqualTo(catalog), "déjà cochée");
                Assert.That(CloudModelRules.ToggleCatalog(catalog, "inconnue", true, 9201), Is.EqualTo(catalog));
                Assert.That(CloudModelRules.ToggleCatalog("debian-12=9201;ubuntu-2404 = 9300", "rocky-9", true, 9201), Is.EqualTo("debian-12=9201, ubuntu-2404=9300, rocky-9=9301"),
                    "texte relu et réécrit au propre");
            });
        }

        void IsLinkedCloneOf_ShouldSpotADiskBuiltOnTheModelBaseDisk()
        {
            var fautes = new List<string>();
            foreach (var (disk, expected) in IsLinkedCloneOf_ShouldSpotADiskBuiltOnTheModelBaseDiskCases)
            {
                try { Check(disk, expected); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({disk}, {expected}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(string disk, bool expected)
            {
                Assert.That(CloudModelRules.IsLinkedCloneOf(9201, new Dictionary<string, string> { ["scsi0"] = disk, ["name"] = "base-9201-disk-0/x" }), Is.EqualTo(expected));
            }
        }

        void NextSlot_WhenBeforeOrAfterTheHourOfTheDay_ShouldGiveThisWeekOrTheNext()
        {
            var sunday0300 = new DateTime(2026, 10, 18, 3, 0, 0);
            var sunday0500 = new DateTime(2026, 10, 18, 5, 0, 0);
            var tuesday = new DateTime(2026, 10, 20, 12, 0, 0);

            Assert.Multiple(() =>
            {
                Assert.That(CloudModelRules.NextSlot(sunday0300, DayOfWeek.Sunday, 4), Is.EqualTo(new DateTime(2026, 10, 18, 4, 0, 0)));
                Assert.That(CloudModelRules.NextSlot(sunday0500, DayOfWeek.Sunday, 4), Is.EqualTo(new DateTime(2026, 10, 25, 4, 0, 0)));
                Assert.That(CloudModelRules.NextSlot(tuesday, DayOfWeek.Sunday, 4), Is.EqualTo(new DateTime(2026, 10, 25, 4, 0, 0)));
            });
        }

        void Mark_WhenWrittenThenRead_ShouldGiveTheImageAndItsDate()
        {
            var description = $"Modèle\n{CloudModelRules.Mark("debian-12", _Oct14)}";

            Assert.Multiple(() =>
            {
                Assert.That(CloudModelRules.Mark("debian-12", _Oct14), Is.EqualTo("wilco-modele=debian-12;image=2026-10-14"));
                Assert.That(CloudModelRules.ReadMark(description), Is.EqualTo(("debian-12", _Oct14)));
                Assert.That(CloudModelRules.ReadMark("Template à la main"), Is.Null);
                Assert.That(CloudModelRules.ReadOldMark(description), Is.Null, "un modèle n'est pas un ancien modèle");
            });
        }

        void DueSlot_WhenTheSlotIsPassedWithinTheWindowOrNot_ShouldGiveItOrNull()
        {
            var window = TimeSpan.FromHours(6);

            Assert.Multiple(() =>
            {
                Assert.That(CloudModelRules.DueSlot(new DateTime(2026, 10, 18, 4, 0, 0), DayOfWeek.Sunday, 4, window), Is.EqualTo(new DateTime(2026, 10, 18, 4, 0, 0)));
                Assert.That(CloudModelRules.DueSlot(new DateTime(2026, 10, 18, 9, 30, 0), DayOfWeek.Sunday, 4, window), Is.EqualTo(new DateTime(2026, 10, 18, 4, 0, 0)));
                Assert.That(CloudModelRules.DueSlot(new DateTime(2026, 10, 18, 11, 0, 0), DayOfWeek.Sunday, 4, window), Is.Null, "créneau trop ancien");
                Assert.That(CloudModelRules.DueSlot(new DateTime(2026, 10, 18, 3, 59, 0), DayOfWeek.Sunday, 4, window), Is.Null, "pas encore l'heure");
            });
        }

        void OldMark_WhenWrittenThenRead_ShouldGiveTheReplacementDay()
        {
            var mark = CloudModelRules.OldMark("debian-12", 9201, new DateOnly(2026, 10, 20));

            Assert.Multiple(() =>
            {
                Assert.That(mark, Is.EqualTo("wilco-ancien=debian-12;n=9201;remplace=2026-10-20"));
                Assert.That(CloudModelRules.ReadOldMark(mark), Is.EqualTo(new DateOnly(2026, 10, 20)));
                Assert.That(CloudModelRules.ReadMark(mark), Is.Null, "un ancien modèle n'est plus le modèle");
            });
        }

        void State_WhenTheModelImageIsOlderThanThePublishedOne_ShouldBeStaleWithItsDate()
        {
            var found = new CloudModelFound(true, "debian-12", new DateOnly(2026, 10, 2), null);

            Assert.Multiple(() =>
            {
                Assert.That(CloudModelRules.State(_Debian, found, _Oct14), Is.EqualTo((CloudModelState.Stale, (DateOnly?)new DateOnly(2026, 10, 2))));
                Assert.That(CloudModelRules.State(_Debian, found, new DateOnly(2026, 10, 2)).State, Is.EqualTo(CloudModelState.UpToDate), "même image");
                Assert.That(CloudModelRules.State(_Debian, found, null).State, Is.EqualTo(CloudModelState.UpToDate), "date de publication inconnue");
            });
        }

        void AutoRefreshes_ShouldOnlyTouchAStaleModelOfATestDatacenter()
        {
            Assert.Multiple(() =>
            {
                Assert.That(CloudModelRules.AutoRefreshes(CloudModelState.Stale, DatacenterProtection.Test), Is.True);
                Assert.That(CloudModelRules.AutoRefreshes(CloudModelState.Stale, DatacenterProtection.Production), Is.False, "production : armement");
                Assert.That(CloudModelRules.AutoRefreshes(CloudModelState.Absent, DatacenterProtection.Test), Is.False, "absent : créé d'un clic seulement");
            });
        }

        void Expired_WhenTheKeepingDelayIsReached_ShouldBeTrue()
        {
            var replaced = new DateOnly(2026, 10, 13);

            Assert.Multiple(() =>
            {
                Assert.That(CloudModelRules.Expired(replaced, new DateOnly(2026, 10, 19), 7), Is.False);
                Assert.That(CloudModelRules.Expired(replaced, new DateOnly(2026, 10, 20), 7), Is.True);
            });
        }

        void State_WhenAVmOrTheModelOfAnotherImageHoldsTheNumber_ShouldBeTaken()
        {
            Assert.Multiple(() =>
            {
                Assert.That(CloudModelRules.State(_Debian, new CloudModelFound(false, null, null, null), _Oct14).State, Is.EqualTo(CloudModelState.Taken));
                Assert.That(CloudModelRules.State(_Debian, new CloudModelFound(true, "rocky-9", _Oct14, null), _Oct14).State, Is.EqualTo(CloudModelState.Taken));
            });
        }

        void OldName_ShouldAddTheDayAndStayAValidVmName()
        {
            Assert.Multiple(() =>
            {
                Assert.That(CloudModelRules.OldName("tpl-debian-12", new DateOnly(2026, 10, 20)), Is.EqualTo("tpl-debian-12-ancien-1020"));
                Assert.That(CloudModelRules.OldName(new string('a', 63), new DateOnly(2026, 10, 20)), Has.Length.EqualTo(63));
            });
        }

        void Day_WhenReadOrUnreadable_ShouldGiveTheDayOrSunday()
        {
            Assert.Multiple(() =>
            {
                Assert.That(CloudModelRules.Day("1"), Is.EqualTo(DayOfWeek.Monday));
                Assert.That(CloudModelRules.Day("x"), Is.EqualTo(DayOfWeek.Sunday));
            });
        }

        void ParseCatalog_WhenEntriesAreValidUnknownOrRepeated_ShouldKeepTheFirstValidOnes()
        {
            var catalog = CloudModelRules.ParseCatalog("debian-12=9201, Ubuntu-2404 = 9202; inconnue=9300, rocky-9=abc, alma-9=9201, debian-12=9204, rocky-9=50");

            Assert.That(catalog.Select(e => (e.Image.Id, e.VmId)), Is.EqualTo(new[] { ("debian-12", 9201), ("ubuntu-2404", 9202) }));
        }

        void State_WhenTheTemplateHasNoMark_ShouldUseItsCreationDate()
        {
            var handMade = new CloudModelFound(true, null, null, new DateOnly(2026, 9, 1), "tpl-debian-12");

            Assert.That(CloudModelRules.State(_Debian, handMade, _Oct14), Is.EqualTo((CloudModelState.Stale, (DateOnly?)new DateOnly(2026, 9, 1))));
        }

        void State_WhenNothingIsUnderTheNumber_ShouldBeAbsent() =>
            Assert.That(CloudModelRules.State(_Debian, null, _Oct14), Is.EqualTo((CloudModelState.Absent, (DateOnly?)null)));

        void IsLinkedCloneOf_ShouldIgnoreWhatIsNotADisk() =>
            Assert.That(CloudModelRules.IsLinkedCloneOf(9201, new Dictionary<string, string> { ["description"] = "copie de base-9201-disk-0/vm-1-disk-0" }), Is.False);

        void Version_ShouldBeTheDateOfTheImportedFile() =>
            Assert.That(CloudImages.ImportFileName(_Debian.Image, _Oct14), Does.Contain(CloudModelRules.Version(_Oct14)));

        void ParseCatalog_WhenEmpty_ShouldGiveNothing() => Assert.That(CloudModelRules.ParseCatalog(null), Is.Empty);
    }

    private static readonly (string disk, bool expected)[] IsLinkedCloneOf_ShouldSpotADiskBuiltOnTheModelBaseDiskCases =
    [
        ("ceph-vm:base-9201-disk-0/vm-1009213-disk-0,discard=on,size=20G", true),
        ("local:9201/base-9201-disk-0.qcow2/123/vm-123-disk-0.qcow2,size=8G", true),
        ("local-lvm:base-9201-disk-1/vm-123-disk-1", true),
        ("ceph-vm:base-92011-disk-0/vm-123-disk-0", false),
        ("ceph-vm:vm-123-disk-0,size=20G", false),
        ("ceph-vm:base-9201-disk-0,size=3G", false),
    ];
}
