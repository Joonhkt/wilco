using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Clients and support: what to tell the client, stop named, Ansible summary, notifications, Health, dashboard.</summary>
[TestFixture]
public sealed class ClientsDesignRulesTests
{
    private static readonly DateTimeOffset _Now = new(2026, 10, 18, 12, 0, 0, TimeSpan.Zero);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("HealthTag_WhenAFindingTargetsAClientVm_ShouldCarryTheClient", HealthTag_WhenAFindingTargetsAClientVm_ShouldCarryTheClient),
            ("LastStop_WhenTasks_ShouldGiveTheLatestSuccessfulStopAndItsAuthor", LastStop_WhenTasks_ShouldGiveTheLatestSuccessfulStopAndItsAuthor),
            ("Recap_WhenAnsiblePrintsItsRecap_ShouldCountHostsFailedAndChanged", Recap_WhenAnsiblePrintsItsRecap_ShouldCountHostsFailedAndChanged),
            ("AlertGroups_WhenOneVmIsStoppedOnTheSheet_ShouldNameItWithItsDuration", AlertGroups_WhenOneVmIsStoppedOnTheSheet_ShouldNameItWithItsDuration),
            ("DashboardSearch_WhenText_ShouldMatchTitleOrDescriptionIgnoringCaseAndAccents", DashboardSearch_WhenText_ShouldMatchTitleOrDescriptionIgnoringCaseAndAccents),
            ("DashboardSupport_WhenBuilt_ShouldBeClientWidgetsOfTheCatalog", DashboardSupport_WhenBuilt_ShouldBeClientWidgetsOfTheCatalog),
            ("LastStop_WhenTheVmWasStartedAfterItsLastStop_ShouldBeNull", LastStop_WhenTheVmWasStartedAfterItsLastStop_ShouldBeNull));

        void HealthTag_WhenAFindingTargetsAClientVm_ShouldCarryTheClient()
        {
            var clients = new Dictionary<(string, int), HealthClientRef> { [("metz", 5032)] = new("delta", "Delta Santé"), [("metz", 5033)] = new("delta", "Delta Santé") };
            var byLink = Finding(AppLinks.Guest("metz", 5032));
            var byItems = Finding(null) with
            {
                Items = [new HealthItemDto { Label = "a", Link = AppLinks.Guest("metz", 5032) }, new HealthItemDto { Label = "b", Link = AppLinks.Guest("metz", 5033) }]
            };
            var mixed = byItems with { Items = [.. byItems.Items, new HealthItemDto { Label = "c", Link = AppLinks.Guest("paris", 104) }] };

            Assert.Multiple(() =>
            {
                Assert.That(HealthClientRules.Tag(byLink, clients).ClientCode, Is.EqualTo("delta"));
                Assert.That(HealthClientRules.Tag(byItems, clients).ClientName, Is.EqualTo("Delta Santé"));
                Assert.That(HealthClientRules.Tag(mixed, clients).ClientCode, Is.Null, "une VM hors client : pas de pastille sur le point");
                Assert.That(HealthClientRules.Tag(mixed, clients).Items.Select(i => i.ClientCode), Is.EqualTo(new[] { "delta", "delta", null }),
                    "une pastille par VM d'un client");
                Assert.That(HealthClientRules.GuestOf("/datacenters/metz/vms/5032?tab=tasks"), Is.EqualTo(("metz", 5032)));
                Assert.That(HealthClientRules.GuestOf("/datacenters/metz/nodes/pve1"), Is.Null);
            });
        }

        void LastStop_WhenTasks_ShouldGiveTheLatestSuccessfulStopAndItsAuthor()
        {
            TaskDto[] tasks =
            [
                Task("qmshutdown", TaskState.Ok, _Now.AddHours(-5), by: "julie"),
                Task("qmstop", TaskState.Error, _Now.AddHours(-1)),
                Task("qmshutdown", TaskState.Ok, _Now.AddHours(-2), proxmoxUser: "sophie@pve"),
                Task("qmstart", TaskState.Ok, _Now.AddHours(-3))
            ];

            Assert.Multiple(() =>
            {
                Assert.That(ClientSayRules.LastStop(tasks), Is.EqualTo((_Now.AddHours(-2).AddSeconds(20), (string?)"sophie@pve")));
                Assert.That(ClientSayRules.LastStop([tasks[3]]), Is.Null);
            });
        }

        void Recap_WhenAnsiblePrintsItsRecap_ShouldCountHostsFailedAndChanged()
        {
            string[] lines =
            [
                "PLAY [all] *****", "TASK [maj] *****", "PLAY RECAP *********************************************************************",
                "srv-01                     : ok=5    changed=1    unreachable=0    failed=0    skipped=0    rescued=0    ignored=0",
                "srv-02                     : ok=3    changed=0    unreachable=1    failed=0    skipped=0    rescued=0    ignored=0",
                "srv-03                     : ok=4    changed=2    unreachable=0    failed=1    skipped=0    rescued=0    ignored=0"
            ];

            Assert.Multiple(() =>
            {
                Assert.That(ClientSayRules.Recap(lines), Is.EqualTo(new AnsibleRecapSummary(3, 2, 2)));
                Assert.That(ClientSayRules.Recap(lines.Take(2)), Is.Null);
            });
        }

        void AlertGroups_WhenOneVmIsStoppedOnTheSheet_ShouldNameItWithItsDuration()
        {
            ClientAlertDto[] alerts = [new() { Kind = ClientAlertKind.VmStopped, Subject = "delta-web-01", StoppedAt = _Now.AddHours(-2) }];

            Assert.Multiple(() =>
            {
                Assert.That(ClientBoard.AlertGroups(alerts, "delta", _Now).Single().Label,
                    Is.EqualTo(string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Clients_AlertGroup_VmStoppedSince, "delta-web-01",
                        GuestSheetRules.AgeLabel(TimeSpan.FromHours(2)))));
                Assert.That(ClientBoard.AlertGroups(alerts, "delta").Single().Label, Is.EqualTo(Messages.Clients_AlertKind_VmStopped), "accueil : inchangé");
                Assert.That(ClientBoard.AlertGroups([alerts[0] with { StoppedAt = null }], "delta", _Now).Single().Label,
                    Is.EqualTo(string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Clients_AlertGroup_VmStoppedNamed, "delta-web-01")));
            });
        }

        void DashboardSearch_WhenText_ShouldMatchTitleOrDescriptionIgnoringCaseAndAccents()
        {
            var all = DashboardCatalog.AllowedFor(set => set.Split(',').Contains(UserRoles.DevOps));
            var target = DashboardCatalog.Find(DashboardCatalog.ClientCertificates)!;

            Assert.Multiple(() =>
            {
                Assert.That(DashboardLayouts.Search(all, ""), Has.Count.EqualTo(all.Count));
                Assert.That(DashboardLayouts.Search(all, target.Title.ToUpperInvariant()), Does.Contain(target));
                Assert.That(DashboardLayouts.Search(all, "zzz-introuvable"), Is.Empty);
            });
        }

        void DashboardSupport_WhenBuilt_ShouldBeClientWidgetsOfTheCatalog()
        {
            var layout = DashboardLayouts.Support();

            Assert.Multiple(() =>
            {
                Assert.That(layout.All(w => DashboardCatalog.Find(w.Type) is not null), Is.True);
                Assert.That(layout.Select(w => w.Type), Does.Contain(DashboardCatalog.ClientIncidents));
                Assert.That(DashboardLayouts.Validate(layout, 30), Is.Null);
            });
        }

        void LastStop_WhenTheVmWasStartedAfterItsLastStop_ShouldBeNull()
        {
            // Restarted after Sophie's shutdown, then stopped without a task (from the OS): "stopped for 2 h by Sophie" would be wrong.
            TaskDto[] tasks = [Task("qmshutdown", TaskState.Ok, _Now.AddHours(-2), proxmoxUser: "sophie@pve"), Task("qmstart", TaskState.Ok, _Now.AddMinutes(-30))];

            Assert.That(ClientSayRules.LastStop(tasks), Is.Null);
        }
    }

    private static TaskDto Task(string type, TaskState state, DateTimeOffset start, string? by = null, string proxmoxUser = "root@pam") => new()
    {
        Upid = $"UPID:pve1:1:2:{start.ToUnixTimeSeconds():X8}:{type}:5032:{proxmoxUser}:", DatacenterId = "metz", DatacenterName = "Metz", Node = "pve1",
        Type = type, TargetId = "5032", State = state, StartedAt = start, EndedAt = start.AddSeconds(20), RequestedBy = by, ProxmoxUser = proxmoxUser
    };

    private static HealthFindingDto Finding(string? link) => new() { Category = "VM", Title = "VM arrêtée", Link = link };
}
