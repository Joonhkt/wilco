using Entities.Models;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

[TestFixture]
public sealed class PendingConfigStoreTests
{
    private static readonly PendingConfigItem[] _Three =
        [new("memory", "1024", "2048", false), new("cores", "2", "4", false), new("agent", null, "1", false)];

    private static readonly PendingConfigItem[] _One = [new("cores", "2", "4", false)];

    private static GuestSummary Guest(int vmId, string status = "running") => new() { DatacenterId = "paris", DatacenterName = "Paris", VmId = vmId, Status = status };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("WithOs_WhenWatcherReadTheOsType_ShouldSetItOnTheVmAndKeepTheOthers", WithOs_WhenWatcherReadTheOsType_ShouldSetItOnTheVmAndKeepTheOthers),
            ("Set_WhenSameChanges_ShouldSayNothingChanged", Set_WhenSameChanges_ShouldSayNothingChanged),
            ("Apply_WhenRunningVmHasChanges_ShouldSetThemForTheTooltip", Apply_WhenRunningVmHasChanges_ShouldSetThemForTheTooltip),
            ("Replace_WhenDatacenterReread_ShouldDropVmsWithoutChanges", Replace_WhenDatacenterReread_ShouldDropVmsWithoutChanges),
            ("Apply_WhenVmStopped_ShouldShowNothing", Apply_WhenVmStopped_ShouldShowNothing),
            ("SetOsTypes_WhenTheVmHasNoOsType_ShouldKnowItWithoutAnIconNorANotice", SetOsTypes_WhenTheVmHasNoOsType_ShouldKnowItWithoutAnIconNorANotice),
            ("Replace_WhenAVmIsUnreadableThisRound_ShouldKeepItsKnownChanges", Replace_WhenAVmIsUnreadableThisRound_ShouldKeepItsKnownChanges));

        void SetOsTypes_WhenTheVmHasNoOsType_ShouldKnowItWithoutAnIconNorANotice()
        {
            var store = new PendingConfigStore();
            Assert.Multiple(() =>
            {
                Assert.That(store.SetOsTypes("paris", new Dictionary<int, string> { [103] = "" }), Is.False, "rien à montrer");
                Assert.That(store.KnowsOs("paris", 103), Is.True, "plus relue à chaque tour");
                Assert.That(store.WithOs(Guest(103, "stopped")).OsType, Is.Null);
            });
        }

        void Replace_WhenAVmIsUnreadableThisRound_ShouldKeepItsKnownChanges()
        {
            var store = new PendingConfigStore();
            store.Replace("paris", new Dictionary<int, IReadOnlyList<PendingConfigItem>> { [101] = _One, [102] = _One });

            var changed = store.Replace("paris", new Dictionary<int, IReadOnlyList<PendingConfigItem>> { [102] = _One }, new HashSet<int> { 101 });

            Assert.Multiple(() =>
            {
                Assert.That(changed, Is.False, "un tour illisible n'annonce rien aux pages");
                Assert.That(store.Apply(Guest(101)).PendingChanges, Is.EqualTo(_One));
            });
        }

        void WithOs_WhenWatcherReadTheOsType_ShouldSetItOnTheVmAndKeepTheOthers()
        {
            var store = new PendingConfigStore();
            Assert.That(store.KnowsOs("paris", 101), Is.False);
            Assert.That(store.SetOsTypes("paris", new Dictionary<int, string> { [101] = "win11" }), Is.True);

            Assert.Multiple(() =>
            {
                Assert.That(store.KnowsOs("paris", 101), Is.True);
                Assert.That(store.WithOs(Guest(101, "stopped")).OsType, Is.EqualTo("win11"), "une VM arrêtée a aussi son système");
                Assert.That(store.WithOs(Guest(102)).OsType, Is.Null);
                Assert.That(store.SetOsTypes("paris", new Dictionary<int, string> { [101] = "win11" }), Is.False, "rien n'a changé");
                Assert.That(store.SetOsTypes("paris", new Dictionary<int, string> { [102] = "debian" }), Is.True);
                Assert.That(store.WithOs(Guest(101)).OsType, Is.EqualTo("win11"), "une relecture partielle n'efface pas les autres");
                Assert.That(store.SetOsTypes("paris", new Dictionary<int, string> { [101] = "l26" }), Is.True, "ostype corrigé par l'outil");
                Assert.That(store.WithOs(Guest(101)).OsType, Is.EqualTo("l26"));
            });
        }

        void Set_WhenSameChanges_ShouldSayNothingChanged()
        {
            var store = WithChanges();

            Assert.Multiple(() =>
            {
                Assert.That(store.Set("paris", 101, [.. _Three]), Is.False);
                Assert.That(store.Set("paris", 101, [_Three[0], _Three[1], new("agent", null, "0", false)]), Is.True, "même nombre, autre valeur");
                Assert.That(store.Set("paris", 101, _One), Is.True);
                Assert.That(store.Forget("paris", 101), Is.True);
                Assert.That(store.Forget("paris", 101), Is.False);
            });
        }

        void Apply_WhenRunningVmHasChanges_ShouldSetThemForTheTooltip()
        {
            var store = new PendingConfigStore();
            store.Set("paris", 101, _Three);

            Assert.Multiple(() =>
            {
                Assert.That(store.Apply(Guest(101)).PendingConfigChanges, Is.EqualTo(3));
                Assert.That(store.Apply(Guest(101)).PendingChanges, Is.EqualTo(_Three), "le détail, pour l'infobulle");
                Assert.That(store.Apply(Guest(101)).HasPendingConfig, Is.True);
                Assert.That(store.Apply(Guest(102)).PendingConfigChanges, Is.Zero);
            });
        }

        void Replace_WhenDatacenterReread_ShouldDropVmsWithoutChanges()
        {
            var store = WithChanges();

            Assert.Multiple(() =>
            {
                Assert.That(store.Replace("paris", new Dictionary<int, IReadOnlyList<PendingConfigItem>> { [101] = _Three, [102] = [] }), Is.False);
                Assert.That(store.Replace("paris", new Dictionary<int, IReadOnlyList<PendingConfigItem>> { [102] = _One }), Is.True);
                Assert.That(store.Apply(Guest(101)).PendingConfigChanges, Is.Zero);
                Assert.That(store.Apply(Guest(102)).PendingConfigChanges, Is.EqualTo(1));
            });
        }

        void Apply_WhenVmStopped_ShouldShowNothing() =>
            Assert.That(WithChanges().Apply(Guest(101, "stopped")).HasPendingConfig, Is.False);
    }

    private static PendingConfigStore WithChanges()
    {
        var store = new PendingConfigStore();
        store.Set("paris", 101, _Three);
        return store;
    }
}
