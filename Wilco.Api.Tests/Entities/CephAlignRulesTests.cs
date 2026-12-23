using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>"Align": plan of a lagging node, order of services (monitor, manager, OSD), refusals, return of a service, final check.</summary>
[TestFixture]
public sealed class CephAlignRulesTests
{
    private static readonly DatacenterRef _Dc = new("dc", "Paris", DatacenterProtection.Test);

    private static CephOsdHostDto Host(string name, string version, params int[] osds) =>
        new() { Name = name, Version = version, Osds = [.. osds.Select(i => new CephOsdDto { Id = i, Name = $"osd.{i}", Status = "up", In = true, Version = version })] };

    private static CephOverviewDto Overview(string[]? flags = null, int unclean = 0, bool monitorOut = false, string version = "19.2.2") => new()
    {
        Datacenter = _Dc, Installed = true, Health = "HEALTH_OK",
        Hosts = [Host("pve-02", "19.2.3", 4, 5), Host("pve-01", version, 3, 0, 2, 1), Host("pve-03", "19.2.3", 6, 7)],
        Monitors =
        [
            new CephMonDto { Name = "pve-01", InQuorum = true }, new CephMonDto { Name = "pve-02", InQuorum = !monitorOut }, new CephMonDto { Name = "pve-03", InQuorum = true }
        ],
        Managers = new CephManagersDto { Active = "pve-02", Available = true, Standbys = ["pve-01", "pve-03"] },
        Flags = [.. (flags ?? []).Select(f => new CephFlagDto { Name = f })],
        Pgs = new CephPgSummaryDto
        {
            States = unclean == 0
                ? [new CephPgStateDto { State = "active+clean", Count = 128 }]
                : [new CephPgStateDto { State = "active+clean", Count = 100 }, new CephPgStateDto { State = "active+undersized+degraded", Count = unclean }]
        }
    };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("LeftNoout_ShouldOnlyHoldANooutTheJobSetAndNeverRemoved", LeftNoout_ShouldOnlyHoldANooutTheJobSetAndNeverRemoved),
            ("RestartPlan_ShouldListEveryDaemonOfTheNodeMdsLastAndRefuseANodeWithout", RestartPlan_ShouldListEveryDaemonOfTheNodeMdsLastAndRefuseANodeWithout),
            ("IsBack_ShouldReadEachKindOfServiceFromCeph", IsBack_ShouldReadEachKindOfServiceFromCeph),
            ("Refusals_WhenSomethingIsWrong_ShouldSayEveryReason", Refusals_WhenSomethingIsWrong_ShouldSayEveryReason),
            ("Plan_WhenANodeIsBehind_ShouldRestartTheMonitorThenTheManagerThenTheOsdsOneByOne", Plan_WhenANodeIsBehind_ShouldRestartTheMonitorThenTheManagerThenTheOsdsOneByOne),
            ("Operation_ShouldHaveCode3281AndCountAsACephJob", Operation_ShouldHaveCode3281AndCountAsACephJob),
            ("IsSettled_ShouldWaitForCleanPgsAndAllOsdsUp", IsSettled_ShouldWaitForCleanPgsAndAllOsdsUp),
            ("Verify_ShouldPassOnceTheNodeHasTheNewestVersion", Verify_ShouldPassOnceTheNodeHasTheNewestVersion),
            ("Service_ShouldBeNamedTheWayProxmoxRestartsIt", Service_ShouldBeNamedTheWayProxmoxRestartsIt),
            ("Plan_WhenCephIsUnreadableOrNotMixed_ShouldBeNull", Plan_WhenCephIsUnreadableOrNotMixed_ShouldBeNull),
            ("Refusals_WhenCephIsHealthy_ShouldBeEmptyEvenWithNooutAlreadySet", Refusals_WhenCephIsHealthy_ShouldBeEmptyEvenWithNooutAlreadySet),
            ("Plan_WhenTheNodeHasNoMonitorNorManager_ShouldOnlyListItsOsds", Plan_WhenTheNodeHasNoMonitorNorManager_ShouldOnlyListItsOsds),
            ("""Plan_WhenTheNodeIsNotBehind_ShouldBeNull ("pve-02") : à jour""", () => Plan_WhenTheNodeIsNotBehind_ShouldBeNull("pve-02")),
            ("""Plan_WhenTheNodeIsNotBehind_ShouldBeNull ("pve-99") : inconnu""", () => Plan_WhenTheNodeIsNotBehind_ShouldBeNull("pve-99")));

        void LeftNoout_ShouldOnlyHoldANooutTheJobSetAndNeverRemoved()
        {
            static JobDto Job(string tool, JobState state, string setMessage, JobState endState, string? endMessage = null) => new()
            {
                Id = "j", Tool = tool, Title = "t", DatacenterId = "dc", DatacenterName = "Paris", RequestedBy = "a", State = state,
                Steps =
                [
                    new JobStepDto { Index = 0, Label = Messages.CephAlign_Step_Noout, State = JobState.Ok, Message = setMessage },
                    new JobStepDto { Index = 1, Label = Messages.CephAlign_Step_NooutEnd, State = endState, Message = endMessage }
                ]
            };

            Assert.Multiple(() =>
            {
                Assert.That(CephAlignRules.LeftNoout(Job(ToolIds.CephRestart, JobState.Interrupted, Messages.CephAlign_NooutSet, JobState.Skipped)), Is.True,
                    "posé par lui, interrompu avant sa fin");
                Assert.That(CephAlignRules.LeftNoout(Job(ToolIds.CephAlign, JobState.Error, Messages.CephAlign_NooutSet, JobState.Error)), Is.True, "retrait en échec");
                Assert.That(CephAlignRules.LeftNoout(Job(ToolIds.CephRestart, JobState.Interrupted, Messages.CephAlign_NooutSet, JobState.Ok, Messages.Maintenance_NooutUnset)),
                    Is.False, "déjà retiré");
                Assert.That(CephAlignRules.LeftNoout(Job(ToolIds.CephRestart, JobState.Interrupted, Messages.CephOsd_NooutAlready, JobState.Skipped)), Is.False,
                    "posé par quelqu'un d'autre : jamais à lui");
                Assert.That(CephAlignRules.LeftNoout(Job(ToolIds.CephRestart, JobState.Running, Messages.CephAlign_NooutSet, JobState.Pending)), Is.False, "il tourne : sa fin le retire");
                Assert.That(CephAlignRules.LeftNoout(Job(ToolIds.Maintenance, JobState.Interrupted, Messages.CephAlign_NooutSet, JobState.Skipped)), Is.False, "autre outil");
            });
        }

        void RestartPlan_ShouldListEveryDaemonOfTheNodeMdsLastAndRefuseANodeWithout()
        {
            CephMdsDto[] mds = [new() { Name = "pve-02", Host = "pve-02", State = "up:active" }, new() { Name = "pve-03", Host = "pve-03", State = "up:standby" }];
            var upToDate = CephAlignRules.RestartPlan(Overview(), "pve-02", mds)!;

            Assert.Multiple(() =>
            {
                Assert.That(upToDate.Services.Select(s => s.Name), Is.EqualTo(new[] { "mon.pve-02", "mgr.pve-02", "osd.4", "osd.5", "mds.pve-02" }), "à jour : mon, mgr, OSD, MDS en dernier");
                Assert.That(upToDate.Services.Select(s => s.StopId), Is.EqualTo(new[] { "pve-02", null, "4", "5", "pve-02" }), "manager : Ceph n'a pas d'ok-to-stop");
                Assert.That(CephAlignRules.RestartPlan(Overview(), "pve-99", mds), Is.Null);
                Assert.That(CephAlignRules.RestartRefusals(Overview(), "pve-99", mds), Is.EqualTo(new[] { string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.CephRestart_NoDaemon, "pve-99") }));
                Assert.That(CephAlignRules.RestartRefusals(Overview(), "pve-02", mds), Is.Empty, "pas en retard : pas une raison de refuser");
                Assert.That(CephAlignRules.RestartRefusals(Overview(monitorOut: true), "pve-03", mds), Has.Count.EqualTo(1));
                Assert.That(CephAlignRules.Plan(Overview(), "pve-01", mds)!.Services.Select(s => s.Name), Is.EqualTo(new[] { "mon.pve-01", "mgr.pve-01", "osd.0", "osd.1", "osd.2", "osd.3" }), "Aligner : nœud sans MDS inchangé");
                Assert.That((CephAlignRules.IsActiveMds(mds, "pve-02"), CephAlignRules.HasStandbyMds(mds, "pve-02"), CephAlignRules.HasStandbyMds(mds, "pve-03")), Is.EqualTo((true, true, false)));
                Assert.That(CephAlignRules.IsBack(Overview(), upToDate.Mds[0], mds: mds), Is.True);
                Assert.That(CephAlignRules.IsBack(Overview(), upToDate.Mds[0], mds: [mds[1]]), Is.False, "MDS pas encore relisté");
            });
        }

        void IsBack_ShouldReadEachKindOfServiceFromCeph()
        {
            var overview = Overview(monitorOut: false);
            var down = overview with
            {
                Hosts = [Host("pve-01", "19.2.2", 0) with { Osds = [new CephOsdDto { Id = 0, Name = "osd.0", Status = "down", In = true }] }],
                Monitors = [new CephMonDto { Name = "pve-01", InQuorum = false }],
                Managers = new CephManagersDto { Active = "pve-02", Standbys = [] }
            };

            Assert.Multiple(() =>
            {
                Assert.That(CephAlignRules.IsBack(overview, new CephAlignService(CephAlignKind.Monitor, "pve-01")), Is.True);
                Assert.That(CephAlignRules.IsBack(overview, new CephAlignService(CephAlignKind.Manager, "pve-01")), Is.True, "en attente");
                Assert.That(CephAlignRules.IsBack(overview, new CephAlignService(CephAlignKind.Osd, "pve-01", 3)), Is.True);
                Assert.That(CephAlignRules.IsBack(down, new CephAlignService(CephAlignKind.Monitor, "pve-01")), Is.False);
                Assert.That(CephAlignRules.IsBack(down, new CephAlignService(CephAlignKind.Manager, "pve-01")), Is.False);
                Assert.That(CephAlignRules.IsBack(down, new CephAlignService(CephAlignKind.Osd, "pve-01", 0)), Is.False);
                Assert.That(CephAlignRules.IsBack(down, new CephAlignService(CephAlignKind.Osd, "pve-01", 9)), Is.False, "OSD introuvable");
            });
        }

        void Refusals_WhenSomethingIsWrong_ShouldSayEveryReason()
        {
            Assert.Multiple(() =>
            {
                Assert.That(CephAlignRules.Refusals(Overview(unclean: 3), "pve-01"), Is.EqualTo(new[] { string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.CephOsd_Health_Pgs, 3) }));
                Assert.That(CephAlignRules.Refusals(Overview(monitorOut: true), "pve-01"), Is.EqualTo(new[] { string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.CephAlign_MonitorOut, ObjectList.Block(["pve-02"])) }));
                Assert.That(CephAlignRules.Refusals(Overview(flags: ["norecover"]), "pve-01"), Has.Count.EqualTo(1), "reconstruction suspendue");
                Assert.That(CephAlignRules.Refusals(Overview(unclean: 3, monitorOut: true), "pve-01"), Has.Count.EqualTo(2));
                Assert.That(CephAlignRules.Refusals(Overview(), "pve-02"), Is.EqualTo(new[] { string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.CephAlign_NotBehind, "pve-02") }));
                Assert.That(CephAlignRules.Refusals(Overview() with { Error = "timeout" }, "pve-01"), Is.EqualTo(new[] { Messages.CephOsd_Health_Unreadable }));
            });
        }

        void Plan_WhenANodeIsBehind_ShouldRestartTheMonitorThenTheManagerThenTheOsdsOneByOne()
        {
            var plan = CephAlignRules.Plan(Overview(), "pve-01")!;

            Assert.Multiple(() =>
            {
                Assert.That((plan.From, plan.To), Is.EqualTo(("19.2.2", "19.2.3")));
                Assert.That(plan.Services.Select(s => s.Name), Is.EqualTo(new[] { "mon.pve-01", "mgr.pve-01", "osd.0", "osd.1", "osd.2", "osd.3" }), "mon, mgr, puis les OSD par numéro");
                Assert.That(plan.HasMonitor && plan.HasManager, Is.True);
                Assert.That(plan.Osds.Select(o => o.OsdId), Is.EqualTo(new int?[] { 0, 1, 2, 3 }));
            });
        }

        void Operation_ShouldHaveCode3281AndCountAsACephJob()
        {
            Assert.Multiple(() =>
            {
                Assert.That(OperationCodes.ForTool(ToolIds.CephAlign).ToString(), Is.EqualTo("3281"), "docs/numeros.md : Ceph, mettre à jour");
                Assert.That(OperationCodes.ForAudit(AuditActions.CephAlign, null)!.Value.ToString(), Is.EqualTo("3281"));
                Assert.That(CephSetupRules.TouchesCeph(ToolIds.CephAlign), Is.True, "une seule opération Ceph à la fois");
                Assert.That(HealthRefreshRules.AfterJob(ToolIds.CephAlign), Is.True);
            });
        }

        void IsSettled_ShouldWaitForCleanPgsAndAllOsdsUp() =>
            Assert.Multiple(() =>
            {
                Assert.That(CephAlignRules.IsSettled(Overview()), Is.True);
                Assert.That(CephAlignRules.IsSettled(Overview(unclean: 2)), Is.False);
                Assert.That(CephAlignRules.IsSettled(Overview() with { Hosts = [Host("pve-01", "19.2.2", 0) with { Osds = [new CephOsdDto { Id = 0, Name = "osd.0", Status = "down" }] }] }), Is.False);
                Assert.That(CephAlignRules.IsSettled(Overview() with { Error = "x" }), Is.False);
            });

        void Verify_ShouldPassOnceTheNodeHasTheNewestVersion() =>
            Assert.Multiple(() =>
            {
                Assert.That(CephAlignRules.Verify(Overview(version: "19.2.3"), "pve-01"), Is.Null);
                Assert.That(CephAlignRules.Verify(Overview(), "pve-01"), Does.Contain("19.2.2").And.Contain("19.2.3").And.Contain("pve-01"));
                Assert.That(CephAlignRules.Verify(Overview() with { Error = "x" }, "pve-01"), Is.EqualTo(Messages.CephOsd_Health_Unreadable));
            });

        void Service_ShouldBeNamedTheWayProxmoxRestartsIt() =>
            Assert.Multiple(() =>
            {
                Assert.That(new CephAlignService(CephAlignKind.Monitor, "pve-01").Name, Is.EqualTo("mon.pve-01"));
                Assert.That(new CephAlignService(CephAlignKind.Manager, "pve-01").Name, Is.EqualTo("mgr.pve-01"));
                Assert.That(new CephAlignService(CephAlignKind.Osd, "pve-01", 12).Name, Is.EqualTo("osd.12"));
            });

        void Plan_WhenCephIsUnreadableOrNotMixed_ShouldBeNull() =>
            Assert.Multiple(() =>
            {
                Assert.That(CephAlignRules.Plan(Overview() with { Error = "timeout" }, "pve-01"), Is.Null);
                Assert.That(CephAlignRules.Plan(Overview(version: "19.2.3"), "pve-01"), Is.Null);
            });

        void Refusals_WhenCephIsHealthy_ShouldBeEmptyEvenWithNooutAlreadySet() =>
            Assert.Multiple(() =>
            {
                Assert.That(CephAlignRules.Refusals(Overview(), "pve-01"), Is.Empty);
                Assert.That(CephAlignRules.Refusals(Overview(flags: ["noout"]), "pve-01"), Is.Empty, "noout posé par quelqu'un : laissé tel quel");
            });

        void Plan_WhenTheNodeHasNoMonitorNorManager_ShouldOnlyListItsOsds()
        {
            var overview = Overview() with { Monitors = [new CephMonDto { Name = "pve-02", InQuorum = true }], Managers = new CephManagersDto { Active = "pve-02", Standbys = [] } };

            Assert.That(CephAlignRules.Plan(overview, "pve-01")!.Services.Select(s => s.Name), Is.EqualTo(new[] { "osd.0", "osd.1", "osd.2", "osd.3" }));
        }

        void Plan_WhenTheNodeIsNotBehind_ShouldBeNull(string node) => Assert.That(CephAlignRules.Plan(Overview(), node), Is.Null);
    }

    [Test]
    public void LeftNoout_WhenTheJobWasWrittenInAnotherLanguage_ShouldStillReadItsSteps()
    {
        static JobDto Job(bool removed) => new()
        {
            Id = "j", Tool = ToolIds.CephRestart, Title = "t", DatacenterId = "dc", DatacenterName = "Paris", RequestedBy = "a", State = JobState.Interrupted,
            Steps =
            [
                new JobStepDto { Index = 0, Label = Messages.CephAlign_Step_Noout, State = JobState.Ok, Message = Messages.CephAlign_NooutSet },
                new JobStepDto
                {
                    Index = 1, Label = Messages.CephAlign_Step_NooutEnd, State = removed ? JobState.Ok : JobState.Skipped,
                    Message = removed ? Messages.Maintenance_NooutUnset : null
                }
            ]
        };

        var leftInEnglish = LanguageScope.Render("en", () => Job(removed: false));
        var removedInEnglish = LanguageScope.Render("en", () => Job(removed: true));

        Assert.Multiple(() =>
        {
            Assert.That(LanguageScope.Render("fr", () => CephAlignRules.LeftNoout(leftInEnglish)), Is.True, "posé en anglais, relu en français");
            Assert.That(LanguageScope.Render("fr", () => CephAlignRules.LeftNoout(removedInEnglish)), Is.False, "retiré en anglais, relu en français");
        });
    }
}
