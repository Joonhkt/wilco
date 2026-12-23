using Wilco.Connecteur.Proxmox;
using System.Globalization;
using System.Net;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;
using Wilco.Api.Tests.Support;

namespace Wilco.Api.Tests.Services;

/// <summary>Last Health actions: old snapshots, failed service, Ceph pool quota, corosync link, items without an action.</summary>
[TestFixture]
public sealed class HealthFixesRestTests
{
    private const long GiB = 1L << 30;

    private static HealthFixContext Context(string check, string? subject = null, IReadOnlyList<HealthItemDto>? items = null, string? shown = null) =>
        new(AppUser.System, "dc1", new HealthFindingDto { Category = "c", Title = "t", Detail = "d", Check = check, Subject = subject, Items = items ?? [] }, Shown: shown);

    [Test]
    public async Task AllRules()
    {
        await Scenarios.RunAsync(
            ("ExplainOnly_WhenDiagnosed_ShouldGiveNoGestureButTheReason", ExplainOnly_WhenDiagnosed_ShouldGiveNoGestureButTheReason),
            ("TasksFailedRerun_WhenTypesDiffer_ShouldKeepOnlyRedoableOnes", () => { TasksFailedRerun_WhenTypesDiffer_ShouldKeepOnlyRedoableOnes(); return Task.CompletedTask; }),
            ("Failed_WhenTheErrorLeftClusterTasks_ShouldTakeItFromTheArchiveOnce", () => { Failed_WhenTheErrorLeftClusterTasks_ShouldTakeItFromTheArchiveOnce(); return Task.CompletedTask; }),
            ("SnapshotOld_WhenTheListChanged_ShouldRefuseAndDeleteNothing", SnapshotOld_WhenTheListChanged_ShouldRefuseAndDeleteNothing),
            ("""ServiceRestart_WhenTheServiceCameBackBeforeTheClick_ShouldNotRestartIt ("running", false)""", () => ServiceRestart_WhenTheServiceCameBackBeforeTheClick_ShouldNotRestartIt("running", false)),
            ("""ServiceRestart_WhenTheServiceCameBackBeforeTheClick_ShouldNotRestartIt ("stopped", true)""", () => ServiceRestart_WhenTheServiceCameBackBeforeTheClick_ShouldNotRestartIt("stopped", true)),
            ("CephPoolQuota_WhenDiagnosed_ShouldProposeTheRaisedQuotaAndRefuseAChangedOne", CephPoolQuota_WhenDiagnosed_ShouldProposeTheRaisedQuotaAndRefuseAChangedOne),
            ("ServiceOf_WhenSubjectIsIllegible_ShouldBeNull", () => { ServiceOf_WhenSubjectIsIllegible_ShouldBeNull(); return Task.CompletedTask; }),
            ("LinkNodeOf_WhenSubjectIsNodeSlashLink_ShouldGiveTheNode", () => { LinkNodeOf_WhenSubjectIsNodeSlashLink_ShouldGiveTheNode(); return Task.CompletedTask; }),
            ("RaisedQuota_WhenUsageIsAtTheQuota_ShouldBringItBackTo60PercentRoundedUp", () => { RaisedQuota_WhenUsageIsAtTheQuota_ShouldBringItBackTo60PercentRoundedUp(); return Task.CompletedTask; }),
            ("""ServiceOf_WhenSubjectIsNodeSlashService_ShouldSplitIt ("pve1/chrony", "pve1", "chrony")""", () => { ServiceOf_WhenSubjectIsNodeSlashService_ShouldSplitIt("pve1/chrony", "pve1", "chrony"); return Task.CompletedTask; }),
            ("""ServiceOf_WhenSubjectIsNodeSlashService_ShouldSplitIt ("pve-2/pve-ha-lrm", "pve-2", "pve-ha-lrm")""", () => { ServiceOf_WhenSubjectIsNodeSlashService_ShouldSplitIt("pve-2/pve-ha-lrm", "pve-2", "pve-ha-lrm"); return Task.CompletedTask; }),
            ("SnapshotsShown_WhenUnordered_ShouldSortByVmThenName", () => { SnapshotsShown_WhenUnordered_ShouldSortByVmThenName(); return Task.CompletedTask; }),
            ("RaisedQuota_WhenTheWarningThresholdIsLow_ShouldLeaveTheUsageUnderIt (0.5)", () => { RaisedQuota_WhenTheWarningThresholdIsLow_ShouldLeaveTheUsageUnderIt(0.5); return Task.CompletedTask; }),
            ("RaisedQuota_WhenTheWarningThresholdIsLow_ShouldLeaveTheUsageUnderIt (0.3)", () => { RaisedQuota_WhenTheWarningThresholdIsLow_ShouldLeaveTheUsageUnderIt(0.3); return Task.CompletedTask; }),
            ("RaisedQuota_WhenUsageIsLow_ShouldStillRaiseByAtLeastOneGiB", () => { RaisedQuota_WhenUsageIsLow_ShouldStillRaiseByAtLeastOneGiB(); return Task.CompletedTask; }),
            ("RaisedQuota_WhenAlreadyAtTheLimit_ShouldBeNull", () => { RaisedQuota_WhenAlreadyAtTheLimit_ShouldBeNull(); return Task.CompletedTask; }));

        // Health: Tasks shows 3 errors less than 24 h old that /cluster/tasks no longer carries; the archive gives them, once each.
        void Failed_WhenTheErrorLeftClusterTasks_ShouldTakeItFromTheArchiveOnce()
        {
            var now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
            var since = now.AddHours(-24).ToUnixTimeSeconds();
            TaskDto Archived(string upid, TaskState state, int hoursAgo) => new()
            {
                Upid = upid, DatacenterId = "dc1", DatacenterName = "dc1", Node = "pve1", Type = "vzdump", TargetId = "106", StartedAt = now.AddHours(-hoursAgo),
                EndedAt = now.AddHours(-hoursAgo).AddMinutes(5), State = state, ExitStatus = state == TaskState.Error ? "job errors" : "OK"
            };
            PveTaskListItem[] live = [new() { Upid = "UPID:a", EndTime = now.AddHours(-1).ToUnixTimeSeconds(), Status = "unexpected status", Id = "106" }];
            TaskDto[] archived =
            [
                Archived("UPID:a", TaskState.Error, 1), Archived("UPID:b", TaskState.Error, 5), Archived("UPID:c", TaskState.Error, 30),
                Archived("UPID:d", TaskState.Ok, 2), Archived("LOCAL:e", TaskState.Error, 2)
            ];

            var failed = FailedTaskRules.Failed(live, archived, since);

            Assert.That(failed.Select(t => t.Upid), Is.EqualTo(new[] { "UPID:a", "UPID:b" }));
            Assert.That(failed[1].Status, Is.EqualTo("job errors"));
        }

        void TasksFailedRerun_WhenTypesDiffer_ShouldKeepOnlyRedoableOnes()
        {
            Assert.Multiple(() =>
            {
                Assert.That(TaskRerunRules.Of("vzdump", "114"), Is.EqualTo(new TaskRerun(TaskRerunKind.Backup, 114)));
                Assert.That(TaskRerunRules.Of("qmstart", "114")?.Kind, Is.EqualTo(TaskRerunKind.Start));
                Assert.That(TaskRerunRules.Of("pvesr", "114-0"), Is.EqualTo(new TaskRerun(TaskRerunKind.Replication, 114, "114-0")));
                Assert.That(TaskRerunRules.Of("vzdump", null), Is.Null);
                Assert.That(TaskRerunRules.Of("qmigrate", "114"), Is.Null);
            });
        }

        async Task ExplainOnly_WhenDiagnosed_ShouldGiveNoGestureButTheReason()
        {
            string[] checks =
            [
                "host-subscription",
                "ipmi-unreachable",
                "pbs-size-drop",
                "token-expiry",
                "pbs-unreachable",
            ];
            var fix = new HealthExplainOnlyFix();
            var fautes = new List<string>();
            foreach (var check in checks)
            {
                if (!fix.Checks.Contains(check))
                    fautes.Add($"({check}) : absent de Checks");
                var diagnosis = await fix.DiagnoseAsync(Context(check), CancellationToken.None);
                if (diagnosis.Gesture is not null)
                    fautes.Add($"({check}) : un geste est proposé");
                if (string.IsNullOrEmpty(diagnosis.Blocker))
                    fautes.Add($"({check}) : pas de raison");
                try
                {
                    await fix.ApplyAsync(Context(check), CancellationToken.None);
                    fautes.Add($"({check}) : Apply aurait dû refuser");
                }
                catch (ApiException)
                {
                }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        async Task SnapshotOld_WhenTheListChanged_ShouldRefuseAndDeleteNothing()
        {
            var guests = Substitute.For<IGuestOperationsService>();
            var inventory = Substitute.For<IInventoryService>();
            var settings = Substitute.For<ISettingsService>();
            settings.GetInteger(HealthSettings.SnapshotMaxDays).Returns(14);
            var now = new DateTimeOffset(2026, 11, 1, 12, 0, 0, TimeSpan.Zero);
            var time = Substitute.For<TimeProvider>();
            time.GetUtcNow().Returns(now);
            inventory.FindGuestAsync("dc1", 114, Arg.Any<CancellationToken>()).Returns(new GuestContext(
                null!, new GuestSummary { DatacenterId = "dc1", DatacenterName = "dc", VmId = 114, Name = "web", Node = "n1", Status = "running" }));
            inventory.FindGuestAsync("dc1", 115, Arg.Any<CancellationToken>()).Returns(new GuestContext(
                null!, new GuestSummary { DatacenterId = "dc1", DatacenterName = "dc", VmId = 115, Name = "db", Node = "n1", Status = "running" }));
            guests.GetSnapshotsAsync("dc1", 114, Arg.Any<CancellationToken>()).Returns([new SnapshotDto { Name = "avant-maj", Created = now.AddDays(-30) }]);
            guests.GetSnapshotsAsync("dc1", 115, Arg.Any<CancellationToken>()).Returns([new SnapshotDto { Name = "vieux", Created = now.AddDays(-40) }]);
            var fix = new SnapshotOldFix(guests, inventory, settings, time);
            HealthItemDto[] items = [new() { Label = "web (114)" }, new() { Label = "db (115)" }];

            var diagnosis = await fix.DiagnoseAsync(Context("snapshot-old", items: items), CancellationToken.None);
            Assert.That(diagnosis.Deletion, Is.True);
            Assert.That(diagnosis.Shown, Is.EqualTo("114:avant-maj,115:vieux"));
            Assert.That(fix.IsDeletion, Is.True);
            // One object per line: the sentence ends with ":", then one snapshot per line, in the dialog as on the target card.
            var lines = diagnosis.Cause.Split('\n');
            Assert.That(lines, Has.Length.EqualTo(3), diagnosis.Cause);
            Assert.That(lines[0], Does.EndWith(":"));
            Assert.That(lines[1], Does.StartWith("avant-maj ").And.Contain("web"));
            Assert.That(lines[2], Does.StartWith("vieux ").And.Contain("db"));
            Assert.That(diagnosis.TargetLabel, Is.EqualTo("avant-maj (web)\nvieux (db)"));

            await Assert.ThatAsync(() => fix.ApplyAsync(Context("snapshot-old", items: items, shown: "114:autre"), CancellationToken.None), Throws.InstanceOf<ApiException>());
            await guests.DidNotReceiveWithAnyArgs().DeleteSnapshotAsync(default!, default, default!, default!, default!, default);
            await fix.ApplyAsync(Context("snapshot-old", items: items, shown: diagnosis.Shown), CancellationToken.None);
            await guests.Received(1).DeleteSnapshotAsync("dc1", 114, "avant-maj", "web", Arg.Any<AppUser>(), Arg.Any<CancellationToken>());
            await guests.Received(1).DeleteSnapshotAsync("dc1", 115, "vieux", "db", Arg.Any<AppUser>(), Arg.Any<CancellationToken>());
        }

        // <summary>A service that came back on its own since the last pass is not restarted; a service still failing is.</summary>
        async Task ServiceRestart_WhenTheServiceCameBackBeforeTheClick_ShouldNotRestartIt(string state, bool restarted)
        {
            var posts = new List<string>();
            var handler = new ServicesHandler($$"""{"data":[{"service":"corosync","state":"{{state}}","unit-state":"enabled"}]}""", posts);
            var client = DirectProxmox.Client(new ProxmoxConnection
                {
                    DatacenterId = "dc1", DatacenterName = "Paris", ApiUrl = "http://pve.test:8006", TokenId = "manager@pve!test", TokenSecret = "s", VerifyTls = true
                }, new HttpClient(handler) { BaseAddress = new Uri("http://pve.test:8006/api2/json/"), Timeout = Timeout.InfiniteTimeSpan },
                new EntryFailover(["http://pve.test:8006"], TimeProvider.System), (_, _) => Task.CompletedTask, NullLogger.Instance, TimeSpan.FromSeconds(5));
            var inventory = Substitute.For<IInventoryService>();
            inventory.GetDatacenterAsync("dc1", Arg.Any<CancellationToken>()).Returns(TestData.Datacenter());
            var clients = Substitute.For<IProxmoxClientFactory>();
            clients.CreateReader(Arg.Any<DatacenterRecord>()).Returns(client);
            clients.CreateWriter(Arg.Any<DatacenterRecord>(), Arg.Any<AppUser>()).Returns(client);
            var fix = new NodeServiceRestartFix(inventory, clients, Substitute.For<IAuditService>());

            if (restarted)
                await fix.ApplyAsync(Context("service-failed", "pve1/corosync"), CancellationToken.None);
            else
                await Assert.ThatAsync(() => fix.ApplyAsync(Context("service-failed", "pve1/corosync"), CancellationToken.None), Throws.InstanceOf<ApiException>());
            Assert.That(posts.Count, Is.EqualTo(restarted ? 1 : 0));
        }

        async Task CephPoolQuota_WhenDiagnosed_ShouldProposeTheRaisedQuotaAndRefuseAChangedOne()
        {
            var ceph = Substitute.For<ICephService>();
            var setup = Substitute.For<ICephSetupService>();
            var pool = new CephPoolDto { Name = "vm", Size = 3, MinSize = 2, BytesUsed = 300 * GiB, QuotaBytes = 100 * GiB };
            ceph.GetOverviewAsync("dc1", true, Arg.Any<CancellationToken>()).Returns(new CephOverviewDto
            {
                Datacenter = new DatacenterRef("dc1", "DC", default), Hosts = [], Pools = [pool]
            });
            setup.SetQuotaAsync("dc1", "vm", Arg.Any<CephQuotaRequest>(), Arg.Any<AppUser>(), Arg.Any<CancellationToken>()).Returns(new OperationResult());
            var settings = Substitute.For<ISettingsService>();
            settings.GetInteger(CephSettings.PoolQuotaWarningPercent).Returns(80);
            var fix = new CephPoolQuotaFix(ceph, setup, settings);

            var diagnosis = await fix.DiagnoseAsync(Context("ceph-pool-quota", "vm"), CancellationToken.None);
            Assert.That(diagnosis.Gesture, Is.Not.Null);
            Assert.That(diagnosis.Shown, Is.EqualTo((167 * GiB).ToString(CultureInfo.InvariantCulture)));

            await Assert.ThatAsync(() => fix.ApplyAsync(Context("ceph-pool-quota", "vm", shown: "1"), CancellationToken.None), Throws.InstanceOf<ApiException>());
            await fix.ApplyAsync(Context("ceph-pool-quota", "vm", shown: diagnosis.Shown), CancellationToken.None);
            await setup.Received(1).SetQuotaAsync("dc1", "vm", Arg.Is<CephQuotaRequest>(r => r.Bytes == 167 * GiB), Arg.Any<AppUser>(), Arg.Any<CancellationToken>());
        }

        void ServiceOf_WhenSubjectIsIllegible_ShouldBeNull()
        {
            string?[] cases =
            [
                null,
                "pve1",
                "pve1/",
                "/chrony",
                "pve1/a b",
                "pve1/x;rm",
            ];
            var fautes = new List<string>();
            foreach (var subject in cases)
            {
                var obtenu = HealthFixRestRules.ServiceOf(subject);
                if (obtenu is not null)
                    fautes.Add($"({subject}) : attendu null, obtenu {obtenu}");
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void LinkNodeOf_WhenSubjectIsNodeSlashLink_ShouldGiveTheNode()
        {
            Assert.That(HealthFixRestRules.LinkNodeOf("pve2/1"), Is.EqualTo("pve2"));
            Assert.That(HealthFixRestRules.LinkNodeOf("pve2"), Is.Null);
        }

        void RaisedQuota_WhenUsageIsAtTheQuota_ShouldBringItBackTo60PercentRoundedUp()
        {
            // 100 GiB used out of a 100 GiB quota: 100 / 0.6 = 166.7 GiB -> 167 GiB.
            Assert.That(HealthFixRestRules.RaisedQuota(100 * GiB, 100 * GiB, 1L << 50, 0.8), Is.EqualTo(167 * GiB));
        }

        void ServiceOf_WhenSubjectIsNodeSlashService_ShouldSplitIt(string subject, string node, string service) =>
            Assert.That(HealthFixRestRules.ServiceOf(subject), Is.EqualTo((node, service)));

        void SnapshotsShown_WhenUnordered_ShouldSortByVmThenName() =>
            Assert.That(HealthFixRestRules.SnapshotsShown([(114, "b"), (7, "z"), (114, "a")]), Is.EqualTo("7:z,114:a,114:b"));

        // <summary>With a threshold set to 50%, the raised quota leaves the pool under the threshold (otherwise the item stays and the action is
        // offered again).</summary>
        void RaisedQuota_WhenTheWarningThresholdIsLow_ShouldLeaveTheUsageUnderIt(double warning) =>
            Assert.That(100 * GiB / (double)HealthFixRestRules.RaisedQuota(100 * GiB, 100 * GiB, 1L << 50, warning)!.Value, Is.LessThan(warning));

        void RaisedQuota_WhenUsageIsLow_ShouldStillRaiseByAtLeastOneGiB() =>
            Assert.That(HealthFixRestRules.RaisedQuota(10 * GiB, 100 * GiB, 1L << 50, 0.8), Is.EqualTo(101 * GiB));

        void RaisedQuota_WhenAlreadyAtTheLimit_ShouldBeNull() =>
            Assert.That(HealthFixRestRules.RaisedQuota(10 * GiB, 1L << 50, 1L << 50, 0.8), Is.Null);
    }

    private sealed class ServicesHandler(string services, List<string> posts) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Method == HttpMethod.Post)
            {
                posts.Add(request.RequestUri!.AbsolutePath);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"data":"UPID:x"}""") });
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(services) });
        }
    }
}
