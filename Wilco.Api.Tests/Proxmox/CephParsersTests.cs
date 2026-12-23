using System.Text.Json;
using Entities.Models;
using Wilco.Api.Proxmox;
using Wilco.Api.Tests.Support;

namespace Wilco.Api.Tests.Proxmox;

/// <summary>Reading of the Ceph answers from Proxmox (status, OSD tree, CRUSH map, flags) on real JSON from Reef, Squid and Nautilus.</summary>
[TestFixture]
public sealed class CephParsersTests
{
    private static readonly DatacenterRef _Dc = new("dc", "Paris", DatacenterProtection.Production);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("CrushRules_ShouldReadTheSplitLevelOfEachRule", CrushRules_ShouldReadTheSplitLevelOfEachRule),
            ("CrushRules_WhenAStretchRuleTakesTwoSitesOneByOne_ShouldReadEachTakeWithItsDomain", CrushRules_WhenAStretchRuleTakesTwoSitesOneByOne_ShouldReadEachTakeWithItsDomain),
            ("Build_ShouldAssembleOverviewWithPgCalculationByCrushRule", Build_ShouldAssembleOverviewWithPgCalculationByCrushRule),
            ("OsdTree_ShouldGroupOsdsByHostWithUsageLatencyAndState", OsdTree_ShouldGroupOsdsByHostWithUsageLatencyAndState),
            ("Pgs_ShouldSortStatesAndReadRecoveryAndProgress", Pgs_ShouldSortStatesAndReadRecoveryAndProgress),
            ("Checks_WhenReefStatus_ShouldReadCodeSeverityMessageCountAndDetails", Checks_WhenReefStatus_ShouldReadCodeSeverityMessageCountAndDetails),
            ("Monitors_ShouldReadAddressesRanksAndQuorum", Monitors_ShouldReadAddressesRanksAndQuorum),
            ("OsdTree_WhenHostsAreInRoomBucketsUnderTheirSite_ShouldGiveEachHostItsZone", OsdTree_WhenHostsAreInRoomBucketsUnderTheirSite_ShouldGiveEachHostItsZone),
            ("OsdTree_WhenHostsAreInDatacenterBuckets_ShouldGiveEachHostItsSite", OsdTree_WhenHostsAreInDatacenterBuckets_ShouldGiveEachHostItsSite),
            ("OsdTree_WhenSitesAreZoneBuckets_ShouldStillGiveEachHostItsSite", OsdTree_WhenSitesAreZoneBuckets_ShouldStillGiveEachHostItsSite),
            ("Spread_WhenRuleSplitsByZoneAndEachZoneIsASite_ShouldSpread", Spread_WhenRuleSplitsByZoneAndEachZoneIsASite_ShouldSpread),
            ("Capacity_ShouldReadRawFiguresAndStoredData", Capacity_ShouldReadRawFiguresAndStoredData),
            ("Presence_WhenStatusOnly_ShouldSummarizeHealthCapacityOsdsPgsAlertsAndFlags", Presence_WhenStatusOnly_ShouldSummarizeHealthCapacityOsdsPgsAlertsAndFlags),
            ("OsdTree_WhenPercentOnlyOrMissingIn_ShouldStayTolerant", OsdTree_WhenPercentOnlyOrMissingIn_ShouldStayTolerant),
            ("OsdTree_WhenAnOsdIsDown_ShouldHaveNoSizeNorUsage", OsdTree_WhenAnOsdIsDown_ShouldHaveNoSizeNorUsage),
            ("CrushRules_ShouldReadNamesIdsAndTakeStepsWithDeviceClass", CrushRules_ShouldReadNamesIdsAndTakeStepsWithDeviceClass),
            ("Managers_ShouldReadActiveAndStandbysEvenFromReducedStatus", Managers_ShouldReadActiveAndStandbysEvenFromReducedStatus),
            ("Build_WhenCrushRulesUnreadable_ShouldCountAllOsdsAndSayIt", Build_WhenCrushRulesUnreadable_ShouldCountAllOsdsAndSayIt),
            ("Flags_ShouldReadApiListOsdDumpListAndHealthMessage", Flags_ShouldReadApiListOsdDumpListAndHealthMessage),
            ("Checks_WhenSquidStatusHasMutedCheck_ShouldKeepItMarkedAsMuted", Checks_WhenSquidStatusHasMutedCheck_ShouldKeepItMarkedAsMuted),
            ("Checks_WhenNautilusStatus_ShouldPutErrorsFirstAndToleratesMissingFields", Checks_WhenNautilusStatus_ShouldPutErrorsFirstAndToleratesMissingFields),
            ("Report_ShouldKeepDataPoolsAndActiveChecksOnly", Report_ShouldKeepDataPoolsAndActiveChecksOnly),
            ("Build_WhenFlagsAndTreeUnread_ShouldTakeFlagsFromHealthCheck", Build_WhenFlagsAndTreeUnread_ShouldTakeFlagsFromHealthCheck),
            ("Build_WhenNotInstalledOrUnreadable_ShouldReturnEmptyOverview", Build_WhenNotInstalledOrUnreadable_ShouldReturnEmptyOverview),
            ("Presence_WhenMutedCheck_ShouldNotCountItAsAnAlert", Presence_WhenMutedCheck_ShouldNotCountItAsAnAlert),
            ("Presence_WhenNotInstalledOrUnreadable_ShouldOnlyTellPresenceAndError", Presence_WhenNotInstalledOrUnreadable_ShouldOnlyTellPresenceAndError),
            ("Build_WhenQuotaNotRead_ShouldFlagQuotaUnknownNotNone", Build_WhenQuotaNotRead_ShouldFlagQuotaUnknownNotNone),
            ("Osds_ShouldReadFlatAndNestedOsdmap", Osds_ShouldReadFlatAndNestedOsdmap),
            ("MaxAvailable_ShouldFollowCephDfFormula (12L << 40, 1.0 / 3, 3.0, 8L << 40)", () => MaxAvailable_ShouldFollowCephDfFormula(12L << 40, 1.0 / 3, 3.0, 8L << 40)),
            ("MaxAvailable_ShouldFollowCephDfFormula (27L << 40, 27.0 / 51, 3.0, 8L << 40)", () => MaxAvailable_ShouldFollowCephDfFormula(27L << 40, 27.0 / 51, 3.0, 8L << 40)),
            ("MaxAvailable_ShouldFollowCephDfFormula (0L, 0.0, 3.0, null)", () => MaxAvailable_ShouldFollowCephDfFormula(0L, 0.0, 3.0, null)),
            ("MaxAvailable_ShouldFollowCephDfFormula (100L, 1.0, 3.0, null)", () => MaxAvailable_ShouldFollowCephDfFormula(100L, 1.0, 3.0, null)),
            ("MaxAvailable_ShouldFollowCephDfFormula (100L, 0.5, 0.0, null)", () => MaxAvailable_ShouldFollowCephDfFormula(100L, 0.5, 0.0, null)));

        void CrushRules_ShouldReadTheSplitLevelOfEachRule()
        {
            const string map = """
                rule replicated_rule {
                    id 0
                    type replicated
                    step take default
                    step chooseleaf firstn 0 type host
                    step emit
                }
                rule wilco_sites_1 {
                    id 2
                    type replicated
                    step take default
                    step chooseleaf firstn 0 type datacenter
                    step emit
                }
                rule wilco_sites_2 {
                    id 3
                    type replicated
                    step take default
                    step choose firstn 0 type datacenter
                    step chooseleaf firstn 2 type host
                    step emit
                }
                rule wilco_sites_2z {
                    id 4
                    type replicated
                    step take default
                    step choose firstn 0 type datacenter
                    step chooseleaf firstn 2 type room
                    step emit
                }
                rule one_dc {
                    id 5
                    type replicated
                    step take default
                    step choose firstn 1 type datacenter
                    step chooseleaf firstn 0 type host
                    step emit
                }
                """;

            var rules = CephCrushMapParser.Rules(map);

            // Distribution level: the first choose/chooseleaf step after the step take (distribution across sites is judged with the tree);
            // a "firstn 1" step only chooses one bucket (all copies in it): the following step distributes.
            Assert.That(rules.Select(r => (r.Name, r.Takes[0].Domain)),
                Is.EqualTo(new[] { ("replicated_rule", "host"), ("wilco_sites_1", "datacenter"), ("wilco_sites_2", "datacenter"), ("wilco_sites_2z", "datacenter"),
                    ("one_dc", "host") }));
            Assert.That(rules.Select(r => r.Takes[0].PerBucket), Is.EqualTo(new int?[] { null, null, 2, 2, null }), "copies par bucket du niveau");
        }

        void CrushRules_WhenAStretchRuleTakesTwoSitesOneByOne_ShouldReadEachTakeWithItsDomain()
        {
            const string map = """
                datacenter site1 {
                    id -10
                    alg straw2
                    item pve1 weight 1.00000
                }
                datacenter site2 {
                    id -11
                    alg straw2
                    item pve2 weight 1.00000
                }
                rule stretch_rule {
                    id 1
                    type replicated
                    step take site1
                    step chooseleaf firstn 2 type host
                    step emit
                    step take site2
                    step chooseleaf firstn 2 type host
                    step emit
                }
                rule one_site {
                    id 2
                    type replicated
                    step take site1
                    step chooseleaf firstn 0 type host
                    step emit
                }
                rule ec_rule {
                    id 3
                    type erasure
                    step set_chooseleaf_tries 5
                    step take default class hdd
                    step chooseleaf indep 0 type host
                    step emit
                }
                rule ssd_primary {
                    id 4
                    type replicated
                    step take default class ssd
                    step chooseleaf firstn 1 type host
                    step emit
                    step take default class hdd
                    step chooseleaf firstn -1 type host
                    step emit
                }
                rule sites {
                    id 5
                    type replicated
                    step take default
                    step choose firstn 0 type datacenter
                    step chooseleaf firstn 2 type host
                    step emit
                }
                """;

            var rules = CephCrushMapParser.Rules(map);

            Assert.That(rules.Take(3).Select(r => (r.Name, string.Join(" ", r.Takes.Select(t => $"{t.Bucket}:{t.Domain}")))),
                Is.EqualTo(new[] { ("stretch_rule", "site1:host site2:host"), ("one_site", "site1:host"), ("ec_rule", "default:host") }));
            // CRUSH Rules tab: type read, and only the form created by "New rule" is "simple" (editable); only a simple rule, sites or
            // one-level erasure are stated in plain words (several starting points: "to be read in Ceph").
            Assert.That(rules.Select(r => (r.Type, r.Simple, r.Readable)), Is.EqualTo(new[]
            {
                ("replicated", false, false), ("replicated", true, true), ("erasure", false, true), ("replicated", false, false), ("replicated", false, true)
            }));
        }

        void Build_ShouldAssembleOverviewWithPgCalculationByCrushRule()
        {
            var overview = CephOverviewBuilder.Build(_Dc, Snapshot(), DateTimeOffset.UnixEpoch);
            var ssd = overview.Pools.Single(p => p.Name == "vm-ssd");
            var hdd = overview.Pools.Single(p => p.Name == "bulk-hdd");

            Assert.Multiple(() =>
            {
                Assert.That(overview.Available, Is.True);
                Assert.That(overview.Node, Is.EqualTo("pve1"));
                Assert.That(overview.Versions, Is.EqualTo(new[] { "18.2.2", "18.2.4" }), "versions differentes pendant une mise a jour");
                Assert.That(overview.Release, Is.EqualTo("reef"));
                Assert.That(overview.Pools.Select(p => p.Name), Is.EqualTo(new[] { "vm-ssd", "bulk-hdd", ".mgr" }), "pools internes a la fin");
                Assert.That(overview.Pools.Single(p => p.Name == ".mgr").System, Is.True);
                Assert.That(overview.Pools.Single(p => p.Name == ".mgr").Advice, Is.EqualTo(CephPgAdvice.Unknown));
                Assert.That((ssd.CrushRule, ssd.DeviceClass, ssd.Osds), Is.EqualTo(("replicated_ssd", "ssd", 5)), "osd.4 est sorti");
                Assert.That((hdd.DeviceClass, hdd.Osds), Is.EqualTo(("hdd", 3)));
                Assert.That(ssd.RecommendedPg, Is.EqualTo(128));
                Assert.That(hdd.RecommendedPg, Is.EqualTo(128));
                Assert.That(hdd.BytesUsed, Is.EqualTo(3599719464960), "nombre en texte accepte");
                Assert.That(hdd.TargetRatio, Is.Null, "ratio 0 = pas de ratio");
                Assert.That(ssd.Applications, Is.EqualTo(new[] { "rbd" }));
                Assert.That(ssd.PgNumFinal, Is.EqualTo(128));
                Assert.That(overview.OsdsByRule, Is.True);
                Assert.That(overview.Flags.Select(f => f.Name), Is.EqualTo(new[] { "noout", "norebalance" }));
                Assert.That(overview.Hosts, Has.Count.EqualTo(3));
                Assert.That(overview.Checks, Has.Count.EqualTo(3));
                Assert.That(overview.CheckedAt, Is.EqualTo(DateTimeOffset.UnixEpoch));
            });
        }

        void OsdTree_ShouldGroupOsdsByHostWithUsageLatencyAndState()
        {
            var tree = CephOsdTreeParser.Parse(CephFixtures.Parse(CephFixtures.OsdTree), "Hors hôte");
            var osds = tree.Hosts.SelectMany(h => h.Osds).ToList();
            var down = osds.Single(o => o.Id == 4);
            var first = osds.Single(o => o.Id == 0);

            Assert.Multiple(() =>
            {
                Assert.That(tree.Hosts.Select(h => h.Name), Is.EqualTo(new[] { "pve1", "pve2", "pve3" }));
                Assert.That(tree.Hosts.Select(h => h.Version), Is.EqualTo(new[] { "18.2.4", "18.2.4", "18.2.2" }));
                Assert.That(osds, Has.Count.EqualTo(9));
                Assert.That(first.UsedRatio, Is.EqualTo(230445463552.0 / 1920378863616).Within(1e-9), "octets plutot que percent_used (pourcentage)");
                Assert.That((first.Host, first.DeviceClass, first.Pgs, first.ApplyLatencyMs, first.Store), Is.EqualTo(("pve1", "ssd", 65, 1.0, "bluestore")));
                Assert.That((down.Up, down.In, down.Status, down.UsedRatio), Is.EqualTo((false, false, "down", (double?)null)));
                Assert.That(tree.Placements.Single(p => p.Id == 2).Buckets, Is.EqualTo(new[] { "default", "pve1" }));
                Assert.That(tree.Placements.Single(p => p.Id == 2).DeviceClass, Is.EqualTo("hdd"));
                Assert.That(tree.Flags, Does.Contain("noout").And.Contain("sortbitwise"));
            });
        }

        void Pgs_ShouldSortStatesAndReadRecoveryAndProgress()
        {
            var squid = CephStatusParser.Pgs(CephFixtures.Parse(CephFixtures.SquidStatus));
            var reef = CephStatusParser.Pgs(CephFixtures.Parse(CephFixtures.ReefStatus));

            Assert.Multiple(() =>
            {
                Assert.That(squid.Total, Is.EqualTo(128));
                Assert.That(squid.States.Select(s => s.State), Is.EqualTo(new[] { "active+clean", "active+remapped+backfilling", "active+remapped+backfill_wait" }));
                Assert.That(squid.Clean, Is.EqualTo(121));
                Assert.That(squid.MisplacedObjects, Is.EqualTo(5121));
                Assert.That(squid.RecoveringBytesPerSecond, Is.EqualTo(171966464));
                Assert.That(squid.Progress.Single().Message, Is.EqualTo("Global Recovery Event (1m)"), "premiere ligne seulement");
                Assert.That(squid.Progress.Single().Progress, Is.EqualTo(0.2857).Within(1e-4));
                Assert.That(reef.States[0].State, Is.EqualTo("active+clean"), "le plus frequent d'abord");
                Assert.That(reef.DegradedObjects, Is.EqualTo(41503));
                Assert.That(reef.WriteOpsPerSecond, Is.EqualTo(340));
            });
        }

        void Checks_WhenReefStatus_ShouldReadCodeSeverityMessageCountAndDetails()
        {
            var checks = CephStatusParser.Checks(CephFixtures.Parse(CephFixtures.ReefStatus));

            var degraded = checks.Single(c => c.Code == "PG_DEGRADED");
            Assert.Multiple(() =>
            {
                Assert.That(CephStatusParser.Health(CephFixtures.Parse(CephFixtures.ReefStatus)), Is.EqualTo("HEALTH_WARN"));
                Assert.That(checks.Select(c => c.Code), Is.EqualTo(new[] { "OSDMAP_FLAGS", "OSD_DOWN", "PG_DEGRADED" }), "tries par code, ordinal");
                Assert.That(degraded.Severity, Is.EqualTo("HEALTH_WARN"));
                Assert.That(degraded.Message, Does.StartWith("Degraded data redundancy: 41503/1245090 objects degraded"));
                Assert.That(degraded.Count, Is.EqualTo(66));
                Assert.That(degraded.Details, Has.Count.EqualTo(2).And.Some.Contains("pg 2.7 is stuck undersized"));
                Assert.That(checks.Single(c => c.Code == "OSDMAP_FLAGS").Details, Is.Empty);
                Assert.That(checks.Any(c => c.Muted), Is.False);
            });
        }

        void Monitors_ShouldReadAddressesRanksAndQuorum()
        {
            var reef = CephStatusParser.Monitors(CephFixtures.Parse(CephFixtures.ReefStatus));
            var squid = CephStatusParser.Monitors(CephFixtures.Parse(CephFixtures.SquidStatus));
            var nautilus = CephStatusParser.Monitors(CephFixtures.Parse(CephFixtures.NautilusStatus));

            Assert.Multiple(() =>
            {
                Assert.That(reef.Select(m => m.Name), Is.EqualTo(new[] { "pve1", "pve2", "pve3" }));
                Assert.That(reef[0].Address, Is.EqualTo("172.21.10.11:6789"), "sans le nonce « /0 »");
                Assert.That(reef.All(m => m.InQuorum), Is.True);
                Assert.That(squid[1].Address, Is.EqualTo("192.168.40.2:3300"), "adresse de addrvec a defaut de public_addr");
                Assert.That(nautilus.Single(m => m.Name == "pve2").InQuorum, Is.False, "absent de quorum_names");
                Assert.That(nautilus.Count(m => m.InQuorum), Is.EqualTo(2));
                Assert.That(CephStatusParser.Release(CephFixtures.Parse(CephFixtures.SquidStatus)), Is.EqualTo("squid"));
            });
        }

        void OsdTree_WhenHostsAreInRoomBucketsUnderTheirSite_ShouldGiveEachHostItsZone()
        {
            const string json = """
                { "root": { "children": [ { "name": "default", "type": "root", "children": [
                  { "name": "paris", "type": "datacenter", "children": [
                    { "name": "s1", "type": "room", "children": [
                      { "name": "pve1", "type": "host", "children": [ { "id": 0, "name": "osd.0", "type": "osd", "status": "up", "in": 1 } ] } ] },
                    { "name": "pve2", "type": "host", "children": [ { "id": 1, "name": "osd.1", "type": "osd", "status": "up", "in": 1 } ] } ] } ] } ] } }
                """;

            var tree = CephOsdTreeParser.Parse(CephFixtures.Parse(json), "Hors hôte");

            Assert.Multiple(() =>
            {
                Assert.That(tree.Hosts.Select(h => (h.Name, h.Site, h.Zone)), Is.EqualTo(new[] { ("pve1", (string?)"paris", (string?)"s1"), ("pve2", "paris", null) }));
                Assert.That(tree.Placements.Single(p => p.Id == 0).Buckets, Is.EqualTo(new[] { "default", "paris", "s1", "pve1" }));
            });
        }

        void OsdTree_WhenHostsAreInDatacenterBuckets_ShouldGiveEachHostItsSite()
        {
            const string json = """
                { "root": { "children": [ { "name": "default", "type": "root", "children": [
                  { "name": "paris", "type": "datacenter", "children": [
                    { "name": "pve1", "type": "host", "children": [ { "id": 0, "name": "osd.0", "type": "osd", "status": "up", "in": 1 } ] } ] },
                  { "name": "pve3", "type": "host", "children": [ { "id": 2, "name": "osd.2", "type": "osd", "status": "up", "in": 1 } ] } ] } ] } }
                """;

            var tree = CephOsdTreeParser.Parse(CephFixtures.Parse(json), "Hors hôte");

            Assert.Multiple(() =>
            {
                Assert.That(tree.Hosts.Select(h => (h.Name, h.Site)), Is.EqualTo(new[] { ("pve1", (string?)"paris"), ("pve3", null) }));
                Assert.That(tree.Placements.Single(p => p.Id == 0).Buckets, Is.EqualTo(new[] { "default", "paris", "pve1" }), "calcul des PG : la racine reste en tête");
            });
        }

        void Spread_WhenRuleSplitsByZoneAndEachZoneIsASite_ShouldSpread()
        {
            // Map with zones: root default → 3 zones → 7 hosts with 6 ssd OSDs; rep-zone rule zone by zone.
            (string Zone, string[] Hosts)[] zones =
                [("zone-a", ["ceph-h6", "ceph-h7"]), ("zone-b", ["ceph-h5", "ceph-h8"]), ("zone-c", ["ceph-h2", "ceph-h4", "ceph-h9"])];
            var id = 0;
            var root = new { name = "default", type = "root", children = zones.Select(z => new
            {
                name = z.Zone, type = "zone", children = z.Hosts.Select(h => new
                {
                    name = h, type = "host", children = Enumerable.Range(0, 6).Select(_ => new
                        { id, name = $"osd.{id++}", type = "osd", device_class = "ssd", status = "up", @in = 1 }).ToList()
                }).ToList()
            }).ToList() };
            var tree = CephOsdTreeParser.Parse(CephFixtures.Parse(JsonSerializer.Serialize(new { root = new { children = new[] { root } } })), "Hors hôte");
            const string map = """
                rule rep-zone {
                    id 1
                    type replicated
                    step take default
                    step chooseleaf firstn 0 type zone
                    step emit
                }
                """;

            var verdict = CephCrushMapParser.Rules(map).Single().Spread(tree.Chains);

            Assert.Multiple(() =>
            {
                Assert.That(tree.Hosts.Select(h => h.Site).Distinct().Order(), Is.EqualTo(new[] { "zone-a", "zone-b", "zone-c" }));
                Assert.That(verdict, Is.EqualTo(new CephSpreadVerdict(true)), "aucune alerte « même site » sur rep-zone");
                Assert.That(global::Entities.Services.CephSiteRules.NeedsSpread(new CephPoolDto { Name = "ceph-data", CrushRule = "rep-zone", SpreadsSites = verdict!.Spreads }, 3),
                    Is.False);
            });
        }

        void OsdTree_WhenSitesAreZoneBuckets_ShouldStillGiveEachHostItsSite()
        {
            // Sites arranged as CRUSH "zone" (not "datacenter") were not read.
            const string json = """
                { "root": { "children": [ { "name": "default", "type": "root", "children": [
                  { "name": "lyon", "type": "zone", "children": [
                    { "name": "pve1", "type": "host", "children": [ { "id": 0, "name": "osd.0", "type": "osd", "status": "up", "in": 1 } ] } ] },
                  { "name": "paris", "type": "zone", "children": [
                    { "name": "baie2", "type": "rack", "children": [
                      { "name": "pve2", "type": "host", "children": [ { "id": 1, "name": "osd.1", "type": "osd", "status": "up", "in": 1 } ] } ] } ] } ] } ] } }
                """;

            var tree = CephOsdTreeParser.Parse(CephFixtures.Parse(json), "Hors hôte");

            Assert.That(tree.Hosts.Select(h => (h.Name, h.Site, h.Zone)),
                Is.EqualTo(new[] { ("pve1", (string?)"lyon", (string?)null), ("pve2", "paris", "baie2") }));
        }

        void Capacity_ShouldReadRawFiguresAndStoredData()
        {
            var capacity = CephStatusParser.Capacity(CephFixtures.Parse(CephFixtures.ReefStatus))!;

            Assert.Multiple(() =>
            {
                Assert.That(capacity.Total, Is.EqualTo(46183580246791));
                Assert.That(capacity.Used, Is.EqualTo(5172345678901));
                Assert.That(capacity.Available, Is.EqualTo(41011234567890));
                Assert.That(capacity.Stored, Is.EqualTo(1701456789012));
                Assert.That(capacity.UsedRatio, Is.EqualTo(5172345678901.0 / 46183580246791).Within(1e-12));
                Assert.That(capacity.NearfullRatio, Is.EqualTo(0.85), "seuil par defaut de Ceph");
                Assert.That(CephStatusParser.Capacity(CephFixtures.Parse("""{"pgmap":{"bytes_total":0}}""")), Is.Null);
            });
        }

        void Presence_WhenStatusOnly_ShouldSummarizeHealthCapacityOsdsPgsAlertsAndFlags()
        {
            // The status alone, as read for the presence of Ceph: no pools, tree, API flags or CRUSH map.
            var presence = CephOverviewBuilder.Presence(_Dc, new CephSnapshot { Installed = true, Node = "pve1", Status = CephFixtures.Parse(CephFixtures.ReefStatus) });

            Assert.Multiple(() =>
            {
                Assert.That((presence.Datacenter, presence.Installed, presence.Error, presence.Health), Is.EqualTo((_Dc, true, (string?)null, "HEALTH_WARN")));
                Assert.That((presence.Capacity!.Total, presence.Capacity.Used), Is.EqualTo((46183580246791L, 5172345678901L)));
                Assert.That((presence.Osds!.Total, presence.Osds.Up, presence.Osds.In), Is.EqualTo((9, 8, 8)));
                Assert.That((presence.PgsTotal, presence.PgsClean), Is.EqualTo((129, 96)));
                Assert.That(presence.Alerts, Is.EqualTo(3), "OSDMAP_FLAGS, OSD_DOWN, PG_DEGRADED");
                Assert.That(presence.Flags, Is.EqualTo(new[] { "noout" }), "cités par l'alerte OSDMAP_FLAGS");
            });
        }

        void OsdTree_WhenPercentOnlyOrMissingIn_ShouldStayTolerant()
        {
            var tree = CephOsdTreeParser.Parse(CephFixtures.Parse("""
                { "root": { "leaf": 0, "children": [ { "id": 0, "name": "osd.0", "type": "osd", "status": "up", "percent_used": 42.5 } ] } }
                """), "Hors hôte");
            var osd = tree.Hosts.Single().Osds.Single();

            Assert.Multiple(() =>
            {
                Assert.That(tree.Hosts.Single().Name, Is.EqualTo("Hors hôte"));
                Assert.That(osd.UsedRatio, Is.EqualTo(0.425).Within(1e-9), "percent_used en pourcentage");
                Assert.That(osd.In, Is.True, "« in » absent : pas d'OSD sorti suppose");
                Assert.That(tree.Flags, Is.Empty);
            });
        }

        void OsdTree_WhenAnOsdIsDown_ShouldHaveNoSizeNorUsage()
        {
            var tree = CephOsdTreeParser.Parse(CephFixtures.Parse("""
                { "root": { "leaf": 0, "children": [ { "id": 3, "name": "osd.3", "type": "osd", "status": "down", "in": 0, "total_space": 1024,
                  "bytes_used": 0, "percent_used": 0 } ] } }
                """), "Hors hôte");
            var osd = tree.Hosts.Single().Osds.Single();

            Assert.Multiple(() =>
            {
                Assert.That((osd.Total, osd.Used, osd.UsedRatio), Is.EqualTo(((long?)null, (long?)null, (double?)null)),
                    "restes sans valeur de Proxmox (1 Kio, 0 %) : « — »");
                Assert.That(tree.Placements.Single().Total, Is.EqualTo(1024), "le calcul des PG garde la taille donnée");
            });
        }

        void CrushRules_ShouldReadNamesIdsAndTakeStepsWithDeviceClass()
        {
            var rules = CephCrushMapParser.Rules(CephFixtures.CrushMap);

            Assert.Multiple(() =>
            {
                Assert.That(rules.Select(r => r.Name), Is.EqualTo(new[] { "replicated_rule", "replicated_ssd", "replicated_hdd", "ec-archive", "old_rule" }));
                Assert.That(rules[0].Takes.Single(), Is.EqualTo(new CephCrushTake("default", null, "host")));
                Assert.That(rules[1].Takes.Single(), Is.EqualTo(new CephCrushTake("default", "ssd", "host")));
                Assert.That((rules[3].Id, rules[3].Takes.Single().DeviceClass), Is.EqualTo(((int?)3, "hdd")), "regle EC");
                Assert.That((rules[4].Id, rules[4].Takes.Single().Bucket), Is.EqualTo(((int?)4, "pve1")), "ruleset d'avant Luminous, bucket hote");
                Assert.That(CephCrushMapParser.Rules(null), Is.Empty);
            });
        }

        void Managers_ShouldReadActiveAndStandbysEvenFromReducedStatus()
        {
            var reef = CephStatusParser.Managers(CephFixtures.Parse(CephFixtures.ReefStatus));
            var nautilus = CephStatusParser.Managers(CephFixtures.Parse(CephFixtures.NautilusStatus));

            Assert.Multiple(() =>
            {
                Assert.That(reef.Active, Is.EqualTo("pve1"));
                Assert.That(reef.Available, Is.True);
                Assert.That(reef.Standbys, Is.EqualTo(new[] { "pve2", "pve3" }));
                Assert.That(nautilus.Active, Is.Null);
                Assert.That(nautilus.StandbyCount, Is.EqualTo(2), "num_standbys du statut reduit");
            });
        }

        void Build_WhenCrushRulesUnreadable_ShouldCountAllOsdsAndSayIt()
        {
            var overview = CephOverviewBuilder.Build(_Dc, Snapshot() with { CrushMap = null, Unread = ["Règles CRUSH : lecture impossible (403)"] }, DateTimeOffset.UnixEpoch);
            var report = CephOverviewBuilder.Report(overview);

            Assert.Multiple(() =>
            {
                Assert.That(overview.OsdsByRule, Is.False);
                Assert.That(report.Pools.Select(p => p.Osds), Is.All.EqualTo(8), "tous les OSD « in », toutes classes confondues");
                Assert.That(report.Pools.Single(p => p.Name == "bulk-hdd").RecommendedPg, Is.EqualTo(256), "part des donnees sur 8 OSD");
                Assert.That(report.Notes, Has.Count.EqualTo(2));
                Assert.That(report.Notes[1], Does.Contain("toutes classes confondues"));
            });
        }

        void Flags_ShouldReadApiListOsdDumpListAndHealthMessage()
        {
            var api = CephFlagsParser.FromApi(CephFixtures.Parse(CephFixtures.Flags));

            Assert.Multiple(() =>
            {
                Assert.That(api.Select(f => f.Name), Is.EqualTo(new[] { "noout", "norebalance" }));
                Assert.That(api[0].Description, Does.Contain("marked out"));
                Assert.That(CephFlagsParser.FromList(["noout", "sortbitwise", "pauserd", "pausewr"]).Select(f => f.Name), Is.EqualTo(new[] { "noout", "pause" }));
                Assert.That(CephFlagsParser.FromCheck("noout,nodeep-scrub flag(s) set"), Is.EqualTo(new[] { "noout", "nodeep-scrub" }));
                Assert.That(CephFlagsParser.FromCheck("1 osds down"), Is.Empty);
            });
        }

        void Checks_WhenSquidStatusHasMutedCheck_ShouldKeepItMarkedAsMuted()
        {
            var status = CephFixtures.Parse(CephFixtures.SquidStatus);
            var check = CephStatusParser.Checks(status).Single();

            Assert.Multiple(() =>
            {
                Assert.That(CephStatusParser.Health(status), Is.EqualTo("HEALTH_OK"), "une alerte en sourdine ne compte pas dans le statut");
                Assert.That(check.Code, Is.EqualTo("RECENT_CRASH"));
                Assert.That(check.Muted, Is.True);
                Assert.That(check.Details.Single(), Does.Contain("osd.3 crashed"));
            });
        }

        void Checks_WhenNautilusStatus_ShouldPutErrorsFirstAndToleratesMissingFields()
        {
            var status = CephFixtures.Parse(CephFixtures.NautilusStatus);
            var checks = CephStatusParser.Checks(status);

            Assert.Multiple(() =>
            {
                Assert.That(CephStatusParser.Health(status), Is.EqualTo("HEALTH_ERR"));
                Assert.That(checks.Select(c => c.Code), Is.EqualTo(new[] { "PG_DAMAGED", "MON_CLOCK_SKEW" }), "erreurs d'abord");
                Assert.That(checks[0].Severity, Is.EqualTo("HEALTH_ERR"));
                Assert.That(checks.All(c => c.Count is null && c.Details.Count == 0 && !c.Muted), Is.True);
            });
        }

        void Report_ShouldKeepDataPoolsAndActiveChecksOnly()
        {
            var report = CephOverviewBuilder.Report(CephOverviewBuilder.Build(_Dc, Snapshot() with { Status = CephFixtures.Parse(CephFixtures.SquidStatus) },
                DateTimeOffset.UnixEpoch));

            Assert.Multiple(() =>
            {
                Assert.That(report.Pools.Select(p => p.Name), Is.EqualTo(new[] { "vm-ssd", "bulk-hdd" }));
                Assert.That(report.HealthChecks, Is.Empty, "RECENT_CRASH est en sourdine");
                Assert.That(report.Health, Is.EqualTo("HEALTH_OK"));
                Assert.That(report.TargetPgPerOsd, Is.EqualTo(100));
            });
        }

        void Build_WhenFlagsAndTreeUnread_ShouldTakeFlagsFromHealthCheck()
        {
            var overview = CephOverviewBuilder.Build(_Dc, Snapshot() with { Flags = null, OsdTree = null }, DateTimeOffset.UnixEpoch);

            Assert.Multiple(() =>
            {
                Assert.That(overview.Flags.Select(f => f.Name), Is.EqualTo(new[] { "noout" }), "OSDMAP_FLAGS : « noout flag(s) set »");
                Assert.That(overview.Hosts, Is.Empty);
                Assert.That(overview.Osds.Total, Is.EqualTo(9), "compteurs du statut");
                Assert.That(overview.OsdsByRule, Is.False);
            });
        }

        void Build_WhenNotInstalledOrUnreadable_ShouldReturnEmptyOverview()
        {
            var missing = CephOverviewBuilder.Build(_Dc, new CephSnapshot { Installed = false }, DateTimeOffset.UnixEpoch);
            var failed = CephOverviewBuilder.Build(_Dc, new CephSnapshot { Error = "Droits insuffisants" }, DateTimeOffset.UnixEpoch);

            Assert.Multiple(() =>
            {
                Assert.That((missing.Installed, missing.Available, missing.Error), Is.EqualTo((false, false, (string?)null)));
                Assert.That((failed.Available, failed.Error), Is.EqualTo((false, "Droits insuffisants")));
                Assert.That(CephOverviewBuilder.Report(missing).Available, Is.False);
            });
        }

        void Presence_WhenMutedCheck_ShouldNotCountItAsAnAlert()
        {
            var full = CephOverviewBuilder.Build(_Dc, new CephSnapshot { Installed = true, Status = CephFixtures.Parse(CephFixtures.SquidStatus) }, DateTimeOffset.UnixEpoch);
            var presence = CephOverviewBuilder.Presence(_Dc, new CephSnapshot { Installed = true, Status = CephFixtures.Parse(CephFixtures.SquidStatus) });

            Assert.Multiple(() =>
            {
                Assert.That(full.Checks.Any(c => c.Muted), Is.True, "RECENT_CRASH en sourdine dans la fixture");
                Assert.That(presence.Alerts, Is.EqualTo(full.Checks.Count(c => !c.Muted)));
                Assert.That(presence.Health, Is.EqualTo("HEALTH_OK"));
            });
        }

        void Presence_WhenNotInstalledOrUnreadable_ShouldOnlyTellPresenceAndError()
        {
            var missing = CephOverviewBuilder.Presence(_Dc, new CephSnapshot { Installed = false });
            var failed = CephOverviewBuilder.Presence(_Dc, new CephSnapshot { Error = "Droits insuffisants" });

            Assert.Multiple(() =>
            {
                Assert.That((missing.Installed, missing.Health, missing.Capacity, missing.Osds), Is.EqualTo((false, (string?)null, (CephCapacityDto?)null, (CephOsdCountsDto?)null)));
                Assert.That((missing.PgsTotal, missing.Alerts, missing.Flags.Count), Is.EqualTo((0, 0, 0)));
                Assert.That((failed.Installed, failed.Error, failed.Health), Is.EqualTo((false, "Droits insuffisants", (string?)null)));
            });
        }

        void Build_WhenQuotaNotRead_ShouldFlagQuotaUnknownNotNone()
        {
            var snapshot = Snapshot();
            var unread = CephOverviewBuilder.Build(_Dc, snapshot, DateTimeOffset.UnixEpoch).Pools;
            var none = CephOverviewBuilder.Build(_Dc, snapshot with { Pools = [.. snapshot.Pools!.Select(p => p with { QuotaBytes = 0 })] }, DateTimeOffset.UnixEpoch).Pools;

            Assert.Multiple(() =>
            {
                Assert.That(unread.Select(p => p.QuotaUnknown), Is.All.True, "quota non lu : inconnu");
                Assert.That(none.Select(p => p.QuotaUnknown), Is.All.False, "quota lu à 0 : aucun");
            });
        }

        void Osds_ShouldReadFlatAndNestedOsdmap()
        {
            var reef = CephStatusParser.Osds(CephFixtures.Parse(CephFixtures.ReefStatus));
            var nautilus = CephStatusParser.Osds(CephFixtures.Parse(CephFixtures.NautilusStatus));

            Assert.Multiple(() =>
            {
                Assert.That((reef.Total, reef.Up, reef.In, reef.Down, reef.Out), Is.EqualTo((9, 8, 8, 1, 1)));
                Assert.That((nautilus.Total, nautilus.Up, nautilus.In), Is.EqualTo((3, 3, 3)));
            });
        }

        void MaxAvailable_ShouldFollowCephDfFormula(long used, double percent, double rate, long? expected)
        {
            var maxAvailable = CephOverviewBuilder.MaxAvailable(used, percent, rate);
            if (expected is null)
                Assert.That(maxAvailable, Is.Null);
            else
                Assert.That((double)maxAvailable!.Value, Is.EqualTo((double)expected.Value).Within(expected.Value * 1e-9));
        }
    }

    /// <summary>Answers read on pve1: Reef status, pools, mixed SSD / HDD tree, flags, CRUSH map.</summary>
    private static CephSnapshot Snapshot() => new()
    {
        Installed = true,
        Node = "pve1",
        Status = CephFixtures.Parse(CephFixtures.ReefStatus),
        Pools = CephFixtures.Parse(CephFixtures.Pools).Deserialize<List<PveCephPool>>(PveJson.Options),
        OsdTree = CephFixtures.Parse(CephFixtures.OsdTree),
        Flags = CephFixtures.Parse(CephFixtures.Flags),
        CrushMap = CephFixtures.CrushMap
    };
}
