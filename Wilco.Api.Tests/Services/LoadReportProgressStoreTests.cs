using Entities.Services;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

[TestFixture]
public sealed class LoadReportProgressStoreTests
{
    private static LoadReportProgressStore Store() => new(TimeProvider.System);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Snapshot_WhenStepsEntered_ShouldGiveRankTotalAndKey", Snapshot_WhenStepsEntered_ShouldGiveRankTotalAndKey),
            ("Snapshot_WhenAStepFailsAmongSeveralDatacenters_ShouldKeepWhichDatacenterAndWhetherItWasWhole", Snapshot_WhenAStepFailsAmongSeveralDatacenters_ShouldKeepWhichDatacenterAndWhetherItWasWhole),
            ("Fail_WhenStepFailed_ShouldStayReportedAfterNextSteps", Fail_WhenStepFailed_ShouldStayReportedAfterNextSteps),
            ("Skip_WhenDatacenterUnreadable_ShouldAdvanceTheRank", Skip_WhenDatacenterUnreadable_ShouldAdvanceTheRank),
            ("Enter_WhenNoReadOpen_ShouldDoNothing", Enter_WhenNoReadOpen_ShouldDoNothing),
            ("Snapshot_WhenSeveralDatacenters_ShouldNameTheDatacenter", Snapshot_WhenSeveralDatacenters_ShouldNameTheDatacenter),
            ("Begin_WhenNoIdentifier_ShouldTrackNothing", Begin_WhenNoIdentifier_ShouldTrackNothing),
            ("Overall_WhenLastStepRunning_ShouldStayBelowFull", Overall_WhenLastStepRunning_ShouldStayBelowFull),
            ("Snapshot_WhenReadUnknown_ShouldNotBeKnown", Snapshot_WhenReadUnknown_ShouldNotBeKnown));

        void Snapshot_WhenStepsEntered_ShouldGiveRankTotalAndKey()
        {
            var store = Store();
            using (store.Begin("r1", 30))
            {
                store.Plan(LoadReportStepRules.Total(1));
                store.Enter(LoadReportStepRules.Rrd, "Labo");
                store.Enter(LoadReportStepRules.Hardware, "Labo");
                store.Percent(60);
                var snap = store.Snapshot("r1");
                Assert.That((snap.Known, snap.Done, snap.Step, snap.Total, snap.Key, snap.StepPercent), Is.EqualTo((true, false, 2, 5, "hardware", 60)));
                Assert.That(snap.Datacenter, Is.Null, "un seul datacenter : pas de nom");
            }
            Assert.That(store.Snapshot("r1").Done, Is.True);
        }

        void Snapshot_WhenAStepFailsAmongSeveralDatacenters_ShouldKeepWhichDatacenterAndWhetherItWasWhole()
        {
            var store = Store();
            using (store.Begin("r1", 30))
            {
                store.Plan(LoadReportStepRules.Total(2));
                store.Enter(LoadReportStepRules.Rrd, "Lyon");
                store.FailDatacenter();
                store.Enter(LoadReportStepRules.Rrd, "Paris");
                store.Fail();
                var snap = store.Snapshot("r1");

                Assert.That((snap.Failed, snap.FailedDatacenter, snap.FailedWhole, snap.FailedKey), Is.EqualTo((true, "Lyon", true, LoadReportStepRules.Rrd)), "le premier échec garde son datacenter");
            }
        }

        void Fail_WhenStepFailed_ShouldStayReportedAfterNextSteps()
        {
            var store = Store();
            using var read = store.Begin("r3", 30);
            store.Plan(5);
            store.Enter(LoadReportStepRules.Ceph, "Labo");
            store.Fail();
            store.Enter(LoadReportStepRules.Storages, "Labo");
            var snap = store.Snapshot("r3");
            Assert.That((snap.Failed, snap.FailedKey, snap.Key), Is.EqualTo((true, "ceph", "storages")));
        }

        void Skip_WhenDatacenterUnreadable_ShouldAdvanceTheRank()
        {
            var store = Store();
            using var read = store.Begin("r4", 30);
            store.Plan(5);
            store.Enter(LoadReportStepRules.Rrd, "Labo");
            store.Fail();
            store.Skip(3);
            Assert.That(store.Snapshot("r4").Step, Is.EqualTo(4));
        }

        void Enter_WhenNoReadOpen_ShouldDoNothing()
        {
            var store = Store();
            Assert.DoesNotThrow(() =>
            {
                store.Plan(5);
                store.Enter(LoadReportStepRules.Rrd, "a");
                store.Fail();
            });
        }

        void Snapshot_WhenSeveralDatacenters_ShouldNameTheDatacenter()
        {
            var store = Store();
            using var read = store.Begin("r2", 30);
            store.Plan(LoadReportStepRules.Total(2));
            store.Enter(LoadReportStepRules.Rrd, "Prod");
            Assert.That(store.Snapshot("r2").Datacenter, Is.EqualTo("Prod"));
        }

        void Begin_WhenNoIdentifier_ShouldTrackNothing()
        {
            var store = Store();
            using (store.Begin(" ", 30))
                store.Enter(LoadReportStepRules.Rrd, "x");
            Assert.That(store.Snapshot(" ").Known, Is.False);
        }

        void Overall_WhenLastStepRunning_ShouldStayBelowFull()
        {
            Assert.That(LoadReportStepRules.Overall(5, 5, 1), Is.EqualTo(99));
            Assert.That(LoadReportStepRules.Overall(3, 6, 0.6), Is.EqualTo(43));
            Assert.That(LoadReportStepRules.Total(2), Is.EqualTo(9));
        }

        void Snapshot_WhenReadUnknown_ShouldNotBeKnown() => Assert.That(Store().Snapshot("nope").Known, Is.False);
    }
}
