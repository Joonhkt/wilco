using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class BackupPolicyTests
{
    private static GuestSummary Guest(string status = "running", bool template = false, params string[] tags) =>
        new() { DatacenterId = "dc", DatacenterName = "DC", VmId = 100, Status = status, IsTemplate = template, Tags = tags };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Classify_WhenBackupsHaveVariousAges_ShouldSplitMissingAndLate", Classify_WhenBackupsHaveVariousAges_ShouldSplitMissingAndLate),
            ("Classify_WhenLateThresholdExceedsMaxAge_ShouldReportOnlyMissing", Classify_WhenLateThresholdExceedsMaxAge_ShouldReportOnlyMissing),
            ("Classify_WhenAGuestIsThePbsItself_ShouldIgnoreIt", Classify_WhenAGuestIsThePbsItself_ShouldIgnoreIt),
            ("Classify_WhenGuestIsNotExpected_ShouldIgnoreIt", Classify_WhenGuestIsNotExpected_ShouldIgnoreIt),
            ("Missing_WhenTheDatacenterHasThePbsVm_ShouldNotTickIt", Missing_WhenTheDatacenterHasThePbsVm_ShouldNotTickIt),
            ("Expected_WhenRunningProductionVm_ShouldExpectABackup", Expected_WhenRunningProductionVm_ShouldExpectABackup),
            ("""Expected_WhenStoppedOrTemplate_ShouldNotExpectABackup ("stopped", false)""", () => Expected_WhenStoppedOrTemplate_ShouldNotExpectABackup("stopped", false)),
            ("""Expected_WhenStoppedOrTemplate_ShouldNotExpectABackup ("running", true)""", () => Expected_WhenStoppedOrTemplate_ShouldNotExpectABackup("running", true)),
            ("""Expected_WhenLaboOrExcludedByTag_ShouldNotExpectABackup ("labo")""", () => Expected_WhenLaboOrExcludedByTag_ShouldNotExpectABackup("labo")),
            ("""Expected_WhenLaboOrExcludedByTag_ShouldNotExpectABackup ("nobackup")""", () => Expected_WhenLaboOrExcludedByTag_ShouldNotExpectABackup("nobackup")),
            ("""Expected_WhenLaboOrExcludedByTag_ShouldNotExpectABackup ("NoBackup")""", () => Expected_WhenLaboOrExcludedByTag_ShouldNotExpectABackup("NoBackup")));

        void Classify_WhenBackupsHaveVariousAges_ShouldSplitMissingAndLate()
        {
            IReadOnlyList<GuestSummary> guests = [Vm(100), Vm(101), Vm(102), Vm(103), Vm(104)];
            var latest = new Dictionary<int, long> { [100] = HoursAgo(10), [101] = HoursAgo(50), [102] = HoursAgo(8 * 24), [104] = HoursAgo(48) };

            var (missing, late) = BackupPolicy.Classify(guests, latest, _Now, lateHours: 48, maxAgeDays: 7);

            Assert.Multiple(() =>
            {
                Assert.That(missing.Select(g => g.VmId), Is.EqualTo(new[] { 102, 103 }), "plus de 7 jours, ou jamais sauvegardée");
                Assert.That(late.Select(g => g.VmId), Is.EqualTo(new[] { 101 }), "plus de 48 h ; 48 h pile n'est pas encore en retard");
            });
        }

        void Classify_WhenLateThresholdExceedsMaxAge_ShouldReportOnlyMissing()
        {
            var (missing, late) = BackupPolicy.Classify([Vm(100)], new Dictionary<int, long> { [100] = HoursAgo(9 * 24) }, _Now, lateHours: 400, maxAgeDays: 7);

            Assert.Multiple(() =>
            {
                Assert.That(missing, Has.Count.EqualTo(1));
                Assert.That(late, Is.Empty);
            });
        }

        void Classify_WhenAGuestIsThePbsItself_ShouldIgnoreIt()
        {
            IReadOnlyList<GuestSummary> guests = [Vm(100) with { Name = "pbs-paris" }, Vm(101) with { Name = "gitlab" }, Vm(102) with { Name = "lyon" }];
            var latest = new Dictionary<int, long> { [102] = HoursAgo(50) };

            var (missing, late) = BackupPolicy.Classify(guests, latest, _Now, lateHours: 48, maxAgeDays: 7, pbsNames: ["PBS-Paris", "Lyon"]);

            Assert.That(missing.Concat(late).Select(g => g.Name), Is.EqualTo(new[] { "gitlab" }), "Santé : la VM du PBS grise, comme sur sa fiche et dans le rapport");
        }

        void Classify_WhenGuestIsNotExpected_ShouldIgnoreIt()
        {
            IReadOnlyList<GuestSummary> guests = [Vm(100, "stopped"), Vm(101, "running", "nobackup"), Vm(102, "running", "labo")];

            var (missing, late) = BackupPolicy.Classify(guests, new Dictionary<int, long>(), _Now, lateHours: 48, maxAgeDays: 7);

            Assert.That(missing.Concat(late), Is.Empty);
        }

        void Missing_WhenTheDatacenterHasThePbsVm_ShouldNotTickIt() =>
            Assert.That(InventoryPresetRules.Missing([Vm(100) with { Name = "pbs-paris" }, Vm(101) with { Name = "gitlab" }],
                new DatacenterBackupsDto { PbsNames = ["pbs-paris"] }, _Now, 7), Is.EqualTo(new[] { 101 }), "en-tête de la fiche datacenter, lien de l'inventaire");

        void Expected_WhenRunningProductionVm_ShouldExpectABackup() =>
            Assert.That(BackupPolicy.Expected(Guest(tags: ["prod", "app"])), Is.True);

        void Expected_WhenStoppedOrTemplate_ShouldNotExpectABackup(string status, bool template) =>
            Assert.That(BackupPolicy.Expected(Guest(status, template)), Is.False);

        void Expected_WhenLaboOrExcludedByTag_ShouldNotExpectABackup(string tag) =>
            Assert.That(BackupPolicy.Expected(Guest(tags: ["dev", tag])), Is.False);
    }

    // ------------------------------------------------------------------ Without backup / late (Health)

    private static readonly DateTimeOffset _Now = new(2026, 10, 8, 12, 0, 0, TimeSpan.Zero);

    private static GuestSummary Vm(int vmId, string status = "running", params string[] tags) =>
        new() { DatacenterId = "dc", DatacenterName = "DC", VmId = vmId, Status = status, Tags = tags };

    private static long HoursAgo(double hours) => _Now.AddHours(-hours).ToUnixTimeSeconds();
}
