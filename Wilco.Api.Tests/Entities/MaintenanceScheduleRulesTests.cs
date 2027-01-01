using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Scheduling a maintenance or an evacuation: accepted time, due date, input, edit link.</summary>
[TestFixture]
public sealed class MaintenanceScheduleRulesTests
{
    private static readonly DateTimeOffset _Now = new(2026, 10, 15, 14, 0, 0, TimeSpan.Zero);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("At_WhenTheHourDoesNotExistAtTheSpringChange_ShouldRefuseIt", At_WhenTheHourDoesNotExistAtTheSpringChange_ShouldRefuseIt),
            ("Validate_ShouldRefuseAPastHourAndOneTooFar", Validate_ShouldRefuseAPastHourAndOneTooFar),
            ("At_ShouldReadTheDayAndHourInTheGivenZone", At_ShouldReadTheDayAndHourInTheGivenZone),
            ("Due_ShouldKeepPendingOnesWhoseHourHasComeOldestFirst", Due_ShouldKeepPendingOnesWhoseHourHasComeOldestFirst),
            ("EditPath_ShouldReopenTheToolThatProgrammedIt (MaintenanceOperations.Evacuate, ToolIds.Maintenance)", () => EditPath_ShouldReopenTheToolThatProgrammedIt(MaintenanceOperations.Evacuate, ToolIds.Maintenance)),
            ("EditPath_ShouldReopenTheToolThatProgrammedIt (MaintenanceOperations.Evacuate | MaintenanceOperations.HaMaintenance, ToolIds.Maintenance)", () => EditPath_ShouldReopenTheToolThatProgrammedIt(MaintenanceOperations.Evacuate | MaintenanceOperations.HaMaintenance, ToolIds.Maintenance)),
            ("EditPath_ShouldReopenTheToolThatProgrammedIt (MaintenanceOperations.HaMaintenance, ToolIds.Maintenance)", () => EditPath_ShouldReopenTheToolThatProgrammedIt(MaintenanceOperations.HaMaintenance, ToolIds.Maintenance)),
            ("EditPath_ShouldReopenTheToolThatProgrammedIt (MaintenancePlanner.ReturnOnly, ToolIds.ReturnGuests)", () => EditPath_ShouldReopenTheToolThatProgrammedIt(MaintenancePlanner.ReturnOnly, ToolIds.ReturnGuests)),
            ("EditPath_ShouldReopenTheToolThatProgrammedIt (MaintenanceOperations.Control | MaintenanceOperations.Return, ToolIds.ReturnGuests)", () => EditPath_ShouldReopenTheToolThatProgrammedIt(MaintenanceOperations.Control | MaintenanceOperations.Return, ToolIds.ReturnGuests)),
            ("EditPath_ShouldReopenTheToolThatProgrammedIt (MaintenanceOperations.All, ToolIds.Maintenance)", () => EditPath_ShouldReopenTheToolThatProgrammedIt(MaintenanceOperations.All, ToolIds.Maintenance)));

        void At_WhenTheHourDoesNotExistAtTheSpringChange_ShouldRefuseIt()
        {
            var paris = TimeZoneInfo.FindSystemTimeZoneById(OperatingSystem.IsWindows() ? "Romance Standard Time" : "Europe/Paris");
            var springDay = new DateOnly(2027, 3, 28);

            Assert.Multiple(() =>
            {
                Assert.That(MaintenanceScheduleRules.At(springDay, new TimeOnly(2, 30), paris), Is.Null, "02:30 n'existe pas : jamais enregistrée 03:30");
                Assert.That(MaintenanceScheduleRules.NoSuchHour(springDay, new TimeOnly(2, 30), paris), Is.EqualTo(Messages.Maintenance_Schedule_NoSuchHour));
                Assert.That(MaintenanceScheduleRules.NoSuchHour(springDay, new TimeOnly(3, 30), paris), Is.Null);
                Assert.That(MaintenanceScheduleRules.At(springDay, new TimeOnly(3, 30), paris),
                    Is.EqualTo(new DateTimeOffset(2027, 3, 28, 1, 30, 0, TimeSpan.Zero)), "heure d'été : UTC+2");
            });
        }

        void Validate_ShouldRefuseAPastHourAndOneTooFar()
        {
            Assert.Multiple(() =>
            {
                Assert.That(MaintenanceScheduleRules.Validate(_Now.AddMinutes(-1), _Now, 30), Is.EqualTo(Messages.Maintenance_Schedule_Past));
                Assert.That(MaintenanceScheduleRules.Validate(_Now, _Now, 30), Is.EqualTo(Messages.Maintenance_Schedule_Past), "maintenant : « Maintenant »");
                Assert.That(MaintenanceScheduleRules.Validate(_Now.AddDays(31), _Now, 30), Does.Contain("30"));
                Assert.That(MaintenanceScheduleRules.Validate(_Now.AddHours(8), _Now, 30), Is.Null);
            });
        }

        void At_ShouldReadTheDayAndHourInTheGivenZone()
        {
            var paris = TimeZoneInfo.FindSystemTimeZoneById(OperatingSystem.IsWindows() ? "Romance Standard Time" : "Europe/Paris");

            Assert.Multiple(() =>
            {
                Assert.That(MaintenanceScheduleRules.At(new DateOnly(2026, 10, 16), new TimeOnly(22, 0), paris),
                    Is.EqualTo(new DateTimeOffset(2026, 10, 16, 20, 0, 0, TimeSpan.Zero)), "heure d'été : UTC+2");
                Assert.That(MaintenanceScheduleRules.At(null, new TimeOnly(22, 0), paris), Is.Null);
            });
        }

        void Due_ShouldKeepPendingOnesWhoseHourHasComeOldestFirst()
        {
            var late = Scheduled(1, _Now.AddMinutes(-1));
            var older = Scheduled(2, _Now.AddMinutes(-10));
            var refused = Scheduled(3, _Now.AddMinutes(-20)) with { State = ScheduledMaintenanceState.Failed };
            var later = Scheduled(4, _Now.AddMinutes(5));

            Assert.That(MaintenanceScheduleRules.Due([late, older, refused, later], _Now).Select(s => s.Id), Is.EqualTo(new[] { 2, 1 }));
        }

        void EditPath_ShouldReopenTheToolThatProgrammedIt(MaintenanceOperations operations, string tool) =>
            Assert.That(MaintenanceScheduleRules.EditPath(Scheduled(7, _Now) with { Maintenance = new MaintenanceRequest { Operations = operations } }),
                Is.EqualTo($"/tools?tool={tool}&dc=dc1&choice=pve3&schedule=7"));
    }

    private static ScheduledMaintenanceDto Scheduled(int id, DateTimeOffset runAt) => new() { Id = id, DatacenterId = "dc1", Node = "pve3", RunAt = runAt };

    [Test]
    public void ChosenVmIds_WhenTheRequestNamesVmsInSeveralChoices_ShouldGiveEachOnce()
    {
        var request = new MaintenanceRequest
        {
            ShutdownVmIds = [101], EjectCdVmIds = [101, 102], StoppedStayVmIds = [103], RunningStayVmIds = [104], MoveAnywayVmIds = [105], ReturnStayVmIds = [106],
            ReturnAnywayVmIds = [107], LocalDiskShutdownVmIds = [108], LocalDiskMoves = new Dictionary<int, string> { [109] = "ceph" },
            SnapshotsSeen = new Dictionary<int, IReadOnlyList<string>> { [110] = ["a"] }
        };

        Assert.Multiple(() =>
        {
            Assert.That(MaintenanceScheduleRules.ChosenVmIds(request), Is.EquivalentTo(Enumerable.Range(101, 10)));
            Assert.That(MaintenanceScheduleRules.ChosenVmIds(new MaintenanceRequest()), Is.Empty);
        });
    }
}
