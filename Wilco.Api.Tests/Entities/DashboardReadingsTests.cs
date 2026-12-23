using Entities.Constants;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class DashboardReadingsTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("For_WhenNoPilotageRole_ShouldNotOfferTheDirectionReading", For_WhenNoPilotageRole_ShouldNotOfferTheDirectionReading),
            ("All_ShouldBeValidLayoutsThatCanBeTakenOver", All_ShouldBeValidLayoutsThatCanBeTakenOver),
            ("All_WhenListed_ShouldOfferCapacityDirectionAndSupportOnly", All_WhenListed_ShouldOfferCapacityDirectionAndSupportOnly));

        void For_WhenNoPilotageRole_ShouldNotOfferTheDirectionReading()
        {
            var offered = DashboardReadings.For(set => set.Split(',').Contains(UserRoles.Proxmox));

            Assert.Multiple(() =>
            {
                Assert.That(offered.Select(r => r.Id), Does.Not.Contain(DashboardReadings.Direction).And.Contain(DashboardReadings.Capacity));
                Assert.That(DashboardReadings.Find(offered, DashboardReadings.Direction), Is.Null, "lecture demandée par l'adresse mais non permise");
            });
        }

        void All_ShouldBeValidLayoutsThatCanBeTakenOver()
        {
            foreach (var reading in DashboardReadings.All)
                Assert.That(DashboardLayouts.Validate(reading.Widgets, 30), Is.Null, reading.Id);
        }

        void All_WhenListed_ShouldOfferCapacityDirectionAndSupportOnly() =>
            Assert.That(DashboardReadings.All.Select(r => r.Id), Is.EqualTo(new[] { DashboardReadings.Capacity, DashboardReadings.Direction, DashboardReadings.Support }),
                "« Ma mise en page », Capacité, Direction ; Support en pastille");
    }
}
