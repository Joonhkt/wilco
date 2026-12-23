using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Docker page: "By host" and "By stack" views, bulk actions depending on the state of ticked containers, CPU, RAM, Ports columns.</summary>
[TestFixture]
public sealed class DockerViewRulesTests
{
    private static readonly DockerHostDto _Docker1 = Host("lab", "Labo", 101, "docker-demo1");
    private static readonly DockerHostDto _Guac = Host("lab", "Labo", 102, "guac-demo");
    private static readonly DockerStackDto _Web = new() { Name = "web", Directory = "/opt/stacks/web", ComposeFile = "compose.yaml", Running = 2, Total = 2 };

    private static DockerHostDto Host(string datacenter, string name, int vmId, string vm) => new()
    {
        DatacenterId = datacenter, DatacenterName = name, VmId = vmId, VmName = vm, Address = "172.21.3.20", User = "wilco", StacksDir = "/opt/stacks"
    };

    private static DockerRow Row(DockerHostDto host, string name, string state = "running", string? stack = null, DockerStackDto? stackDto = null, string? service = null) =>
        new(host, new DockerContainerDto { Id = name, Name = name, State = state, Stack = stack, Service = service }, stackDto);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("GroupByStack_WhenAStackHasNoContainer_ShouldStillListIt", GroupByStack_WhenAStackHasNoContainer_ShouldStillListIt),
            ("StackLoad_WhenContainersUseTheHost_ShouldGiveAPercentOfTheHostBetweenZeroAndOne", StackLoad_WhenContainersUseTheHost_ShouldGiveAPercentOfTheHostBetweenZeroAndOne),
            ("StackState_WhenOneRunningContainerIsUnhealthy_ShouldShowTheWorstState", StackState_WhenOneRunningContainerIsUnhealthy_ShouldShowTheWorstState),
            ("RereadsHost_WhenANewStackJobEnds_ShouldRereadItsHost", RereadsHost_WhenANewStackJobEnds_ShouldRereadItsHost),
            ("ContainerMenu_WhenEnglish_ShouldKeepTheToneOfEachAction", ContainerMenu_WhenEnglish_ShouldKeepTheToneOfEachAction),
            ("ContainerMenu_ShouldOfferConsolePowerUpdateStackAndRemoveWithTheirTones", ContainerMenu_ShouldOfferConsolePowerUpdateStackAndRemoveWithTheirTones),
            ("ToggleStack_WhenStackFailed_ShouldKeepTheRememberedChoice", ToggleStack_WhenStackFailed_ShouldKeepTheRememberedChoice),
            ("ToggleGroup_WhenHostLine_ShouldFoldAndUnfoldAllItsStacksOnly", ToggleGroup_WhenHostLine_ShouldFoldAndUnfoldAllItsStacksOnly),
            ("PortUrl_ShouldLinkOnlyPublishedTcpPortsWithAWebInterface", PortUrl_ShouldLinkOnlyPublishedTcpPortsWithAWebInterface),
            ("HostLabel_WhenTwoHostsShareAName_ShouldAddTheDatacenterOrTheVmId", HostLabel_WhenTwoHostsShareAName_ShouldAddTheDatacenterOrTheVmId),
            ("ToggleStack_WhenStackIsHealthy_ShouldFlipTheRememberedChoice", ToggleStack_WhenStackIsHealthy_ShouldFlipTheRememberedChoice),
            ("GroupByHostAndStack_WhenTwoHosts_ShouldKeepHostOrderStacksByNameAndNoStackLast", GroupByHostAndStack_WhenTwoHosts_ShouldKeepHostOrderStacksByNameAndNoStackLast),
            ("SetAllOpen_WhenUnfolding_ShouldOpenPilesButNotAloneContainers", SetAllOpen_WhenUnfolding_ShouldOpenPilesButNotAloneContainers),
            ("IsAllowed_WhenOneCheckedContainerFits_ShouldEnableTheButton", IsAllowed_WhenOneCheckedContainerFits_ShouldEnableTheButton),
            ("HiddenNoteAndTargets_WhenSelectedRowsAreFiltered_ShouldSayHowManyAndWhich", HiddenNoteAndTargets_WhenSelectedRowsAreFiltered_ShouldSayHowManyAndWhich),
            ("IsOpen_WhenSearchingOrFailed_ShouldOpenWithoutTouchingTheChoice", IsOpen_WhenSearchingOrFailed_ShouldOpenWithoutTouchingTheChoice),
            ("GroupByHost_WhenRowsComeFromTwoVms_ShouldKeepHostOrderAndRowOrder", GroupByHost_WhenRowsComeFromTwoVms_ShouldKeepHostOrderAndRowOrder),
            ("ImageDateKey_WhenOldestOrNewestFirst_ShouldOrderDatesAndKeepUnknownLast", ImageDateKey_WhenOldestOrNewestFirst_ShouldOrderDatesAndKeepUnknownLast),
            ("GroupByHostAndStack_WhenStackIsEmpty_ShouldShowItUnderItsHostOnly", GroupByHostAndStack_WhenStackIsEmpty_ShouldShowItUnderItsHostOnly),
            ("GroupByHostAndStack_WhenHostHasOnlyAnEmptyStack_ShouldShowHostAndStack", GroupByHostAndStack_WhenHostHasOnlyAnEmptyStack_ShouldShowHostAndStack),
            ("ResetsSortOnView_WhenGoingToStacksWhileImageSorts_ShouldBeTrueForEveryRank", ResetsSortOnView_WhenGoingToStacksWhileImageSorts_ShouldBeTrueForEveryRank),
            ("GroupByStack_WhenFollowingTheSortOrder_ShouldRankStacksByTheirFirstRow", GroupByStack_WhenFollowingTheSortOrder_ShouldRankStacksByTheirFirstRow),
            ("CandidateStacks_ShouldListEveryStackUpToThreeThenCountThem", CandidateStacks_ShouldListEveryStackUpToThreeThenCountThem),
            ("GroupByStack_WhenOneVm_ShouldNameGroupsByStackOnly", GroupByStack_WhenOneVm_ShouldNameGroupsByStackOnly),
            ("IsOpen_WhenStackIsHealthyAndNotChosen_ShouldStayFolded", IsOpen_WhenStackIsHealthyAndNotChosen_ShouldStayFolded),
            ("IsOpen_WhenContainersAreAlone_ShouldAlwaysBeOpen", IsOpen_WhenContainersAreAlone_ShouldAlwaysBeOpen),
            ("GroupByStack_WhenSameStackRunsOnTwoVms_ShouldKeepThemApartAndPutNoStackLast", GroupByStack_WhenSameStackRunsOnTwoVms_ShouldKeepThemApartAndPutNoStackLast),
            ("ToggleGroup_WhenHostLineAndOneStackAlreadyFolded_ShouldFoldTheOthers", ToggleGroup_WhenHostLineAndOneStackAlreadyFolded_ShouldFoldTheOthers),
            ("ToggleGroup_WhenStackLine_ShouldFoldOnlyThatStack", ToggleGroup_WhenStackLine_ShouldFoldOnlyThatStack),
            ("Published_ShouldKeepHostPortsWithTheWebOnesFirst", Published_ShouldKeepHostPortsWithTheWebOnesFirst),
            ("IsAllowed_Update_ShouldNeedAServiceOfAKnownStack", IsAllowed_Update_ShouldNeedAServiceOfAKnownStack),
            ("Urls_ShouldLeadToTheHostAndTheStackPages", Urls_ShouldLeadToTheHostAndTheStackPages),
            ("GroupByHostAndStack_WhenSameStackNameOnTwoHosts_ShouldGiveUniqueKeys", GroupByHostAndStack_WhenSameStackNameOnTwoHosts_ShouldGiveUniqueKeys),
            ("StackState_ShouldTellAllPartOrNone (3, 3)", () => Assert.That(StackState_ShouldTellAllPartOrNone(3, 3), Is.EqualTo("3 / 3 en marche|ok"))),
            ("StackState_ShouldTellAllPartOrNone (1, 1)", () => Assert.That(StackState_ShouldTellAllPartOrNone(1, 1), Is.EqualTo("1 / 1 en marche|ok"))),
            ("StackState_ShouldTellAllPartOrNone (1, 2)", () => Assert.That(StackState_ShouldTellAllPartOrNone(1, 2), Is.EqualTo("1 / 2 en marche|partial"))),
            ("StackState_ShouldTellAllPartOrNone (0, 2)", () => Assert.That(StackState_ShouldTellAllPartOrNone(0, 2), Is.EqualTo("arrêtée|off"))),
            ("""Memory_WhenEnglish_ShouldDropTheTrailingZero (12L * 1024 * 1024, "12 MB")""", () => Memory_WhenEnglish_ShouldDropTheTrailingZero(12L * 1024 * 1024, "12 MB")),
            ("""Memory_WhenEnglish_ShouldDropTheTrailingZero (412L * 1024 * 1024 + 512 * 1024, "412.5 MB")""", () => Memory_WhenEnglish_ShouldDropTheTrailingZero(412L * 1024 * 1024 + 512 * 1024, "412.5 MB")),
            ("RowKey_ShouldDistinguishTheSameNameOnTwoVms", RowKey_ShouldDistinguishTheSameNameOnTwoVms),
            ("ShortFingerprint_ShouldKeepTheEnds", ShortFingerprint_ShouldKeepTheEnds),
            ("""Cpu_ShouldBeShort (0.12, "0,1 %")""", () => Cpu_ShouldBeShort(0.12, "0,1 %")),
            ("""Cpu_ShouldBeShort (1.26, "1,3 %")""", () => Cpu_ShouldBeShort(1.26, "1,3 %")),
            ("""Cpu_ShouldBeShort (104.5, "104 %")""", () => Cpu_ShouldBeShort(104.5, "104 %")),
            ("""Cpu_ShouldBeShort (null, "—")""", () => Cpu_ShouldBeShort(null, "—")),
            ("""Memory_ShouldBeShort (12L * 1024 * 1024, "12 Mo")""", () => Memory_ShouldBeShort(12L * 1024 * 1024, "12 Mo")),
            ("""Memory_ShouldBeShort (412L * 1024 * 1024 + 512 * 1024, "412,5 Mo")""", () => Memory_ShouldBeShort(412L * 1024 * 1024 + 512 * 1024, "412,5 Mo")),
            ("""Memory_ShouldBeShort (null, "—")""", () => Memory_ShouldBeShort(null, "—")),
            ("""Memory_ShouldBeShort (0L, "—")""", () => Memory_ShouldBeShort(0L, "—")));

        void GroupByStack_WhenAStackHasNoContainer_ShouldStillListIt()
        {
            // The list showed 2 stacks when the host page counted 3 (one never started).
            var neuve = new DockerStackDto { Name = "neuve", Directory = "/opt/stacks/neuve", ComposeFile = "compose.yaml" };
            var read = new DockerHostReadDto
            {
                DatacenterId = "lab", VmId = 101, Stacks = [_Web, neuve],
                Containers = [new DockerContainerDto { Id = "n", Name = "web-nginx-1", State = "running", Stack = "web" }]
            };
            var rows = new[] { Row(_Docker1, "web-nginx-1", stack: "web", stackDto: _Web) };

            var empty = DockerViewRules.EmptyStacks(_Docker1, read).ToList();
            var groups = DockerViewRules.GroupByStack(rows, empty);

            Assert.Multiple(() =>
            {
                Assert.That(empty.Select(e => e.Stack.Name), Is.EqualTo(new[] { "neuve" }));
                Assert.That(groups.Select(g => (g.Label, g.Items.Count)), Is.EqualTo(new[] { ("neuve", 0), ("web", 1) }), "par nom, la pile vide comprise");
                Assert.That(groups[0].Stack, Is.SameAs(neuve));
                Assert.That(DockerViewRules.StackState([]), Is.EqualTo(("vide", "off")));
            });
        }

        void StackLoad_WhenContainersUseTheHost_ShouldGiveAPercentOfTheHostBetweenZeroAndOne()
        {
            var host = Host("lab", "Labo", 101, "docker-demo1") with { CpuCores = 4, MemTotal = 8_000_000_000 };
            DockerContainerDto[] containers =
            [
                new() { Id = "a", Name = "a", CpuPercent = 50, MemoryBytes = 1_000_000_000 },
                new() { Id = "b", Name = "b", CpuPercent = 70, MemoryBytes = 2_000_000_000 },
                new() { Id = "c", Name = "c" }
            ];

            var (cpu, memory) = DockerViewRules.StackLoad(host, containers);
            var (_, over) = DockerViewRules.StackLoad(host with { MemTotal = 1_000 }, containers);
            var unknown = DockerViewRules.StackLoad(Host("lab", "Labo", 101, "docker-demo1"), containers);

            Assert.Multiple(() =>
            {
                Assert.That(cpu, Is.EqualTo(0.3).Within(1e-9));
                Assert.That(memory, Is.EqualTo(0.375).Within(1e-9));
                Assert.That(over, Is.EqualTo(1));
                Assert.That(unknown, Is.EqualTo((0.0, 0.0)));
            });
        }

        void StackState_WhenOneRunningContainerIsUnhealthy_ShouldShowTheWorstState()
        {
            DockerContainerDto Container(string name, string state, string status) => new() { Id = name, Name = name, State = state, Status = status };
            var unhealthy = new[] { Container("web", "running", "Up 2 hours (healthy)"), Container("worker", "running", "Up 2 hours (unhealthy)") };
            var looping = new[] { Container("web", "running", "Up 2 hours"), Container("db", "restarting", "Restarting (1) 3 seconds ago") };
            var healthy = new[] { Container("web", "running", "Up 2 hours (healthy)"), Container("db", "running", "Up 2 hours") };

            Assert.Multiple(() =>
            {
                Assert.That(DockerViewRules.StackState(unhealthy), Is.EqualTo(("1 / 2 en échec", "error")), "tous tournent, un en échec : la pile en échec");
                Assert.That(DockerViewRules.StackState(looping), Is.EqualTo(("1 / 2 en échec", "error")), "redémarre en boucle");
                Assert.That(DockerViewRules.StackState(unhealthy[1..]), Is.EqualTo(("en échec", "error")));
                Assert.That(DockerViewRules.StackState(healthy), Is.EqualTo(("2 / 2 en marche", "ok")));
                Assert.That(DockerOutput.StackState(unhealthy), Is.EqualTo(DockerStackState.Failed));
                Assert.That(DockerOutput.StackState(healthy), Is.EqualTo(DockerStackState.Running));
                Assert.That(DockerRules.StateLabel(DockerStackState.Failed), Is.EqualTo("en échec"));
                Assert.That(DockerRules.StackTone(DockerStackState.Failed), Is.EqualTo("error"));
            });
        }

        void RereadsHost_WhenANewStackJobEnds_ShouldRereadItsHost()
        {
            var url = DockerRules.HostUrl("lab", 101);
            JobDto Job(string tool, JobState state, string? origin) => new()
            {
                Id = "j", Tool = tool, Title = "t", DatacenterId = "lab", DatacenterName = "Labo", RequestedBy = "a", State = state, Origin = origin
            };

            Assert.Multiple(() =>
            {
                Assert.That(DockerViewRules.RereadsHost(Job(ToolIds.NewStack, JobState.Ok, url), url), Is.True, "nouvelle pile : relue à la fin, pas au lancement");
                Assert.That(DockerViewRules.RereadsHost(Job(ToolIds.NewStack, JobState.Error, url), url), Is.True, "en échec aussi (dossier retiré)");
                Assert.That(DockerViewRules.RereadsHost(Job(ToolIds.Docker, JobState.Ok, url), url), Is.True);
                Assert.That(DockerViewRules.RereadsHost(Job(ToolIds.DockerRevert, JobState.Ok, url), url), Is.True, "après « Revenir », la pile relue : ses actions remarchent");
                Assert.That(DockerViewRules.RereadsHost(Job(ToolIds.NewStack, JobState.Running, url), url), Is.False);
                Assert.That(DockerViewRules.RereadsHost(Job(ToolIds.NewStack, JobState.Ok, DockerRules.HostUrl("lab", 102)), url), Is.False, "autre hôte");
                Assert.That(DockerViewRules.RereadsHost(Job(ToolIds.NewVm, JobState.Ok, url), url), Is.False);
            });
        }

        void ContainerMenu_WhenEnglish_ShouldKeepTheToneOfEachAction()
        {
            var running = new DockerContainerDto { Id = "c1", Name = "prometheus", Image = "prom/prometheus", State = "running", Status = "Up", Stack = "monitoring" };

            var menu = global::Entities.Localization.LanguageScope.Render(global::Entities.Localization.Languages.English,
                () => DockerViewRules.ContainerMenu(running, null, "/docker/pile", canConsole: true, canPower: true, canConfigure: true));

            Assert.Multiple(() =>
            {
                Assert.That(menu.Items.Single(i => i.Command == DockerViewRules.MenuStart).ToneCss, Is.EqualTo("act-green"));
                Assert.That(menu.Items.Single(i => i.Command == DockerViewRules.MenuStop).ToneCss, Is.EqualTo("act-red"));
                Assert.That(menu.Items.Single(i => i.Command == DockerViewRules.MenuRestart).ToneCss, Is.EqualTo("act-yellow"));
                Assert.That(menu.Items.Single(i => i.Command == DockerViewRules.MenuUpdate).ToneCss, Is.EqualTo("act-blue"));
                Assert.That(menu.Items.Single(i => i.Command == DockerViewRules.MenuRemove).ToneCss, Is.EqualTo("act-red"));
                Assert.That(menu.Items.Single(i => i.Command == DockerViewRules.MenuLogs).ToneCss, Is.Null);
            });
        }

        void ContainerMenu_ShouldOfferConsolePowerUpdateStackAndRemoveWithTheirTones()
        {
            var running = new DockerContainerDto { Id = "c1", Name = "prometheus", Image = "prom/prometheus", State = "running", Status = "Up", Stack = "monitoring" };

            var menu = DockerViewRules.ContainerMenu(running, null, "/docker/pile", canConsole: true, canPower: true, canConfigure: true);
            var readOnly = DockerViewRules.ContainerMenu(running with { State = "exited" }, null, null, canConsole: true, canPower: false, canConfigure: false);

            Assert.Multiple(() =>
            {
                Assert.That(menu.Items.Where(i => i.Kind != ContextMenuKind.Separator).Select(i => i.Label),
                    Is.EqualTo(new[] { "Journaux", "Terminal", "Démarrer", "Arrêter", "Redémarrer", "Mettre à jour", "Ouvrir la pile monitoring", "Supprimer" }));
                Assert.That(menu.Items.Single(i => i.Command == DockerViewRules.MenuStart).Enabled, Is.False, "déjà en marche");
                Assert.That(menu.Items.Single(i => i.Command == DockerViewRules.MenuStop).ToneCss, Is.Not.Null, "couleur de l'action");
                Assert.That(readOnly.Items.Select(i => i.Label), Is.EqualTo(new[] { "Journaux", "Terminal" }));
                Assert.That(readOnly.Items.Single(i => i.Label == "Terminal").Enabled, Is.False, "conteneur arrêté");
            });
        }

        void ToggleStack_WhenStackFailed_ShouldKeepTheRememberedChoice()
        {
            var group = Group("web");
            var opened = new HashSet<string>();
            var folded = new HashSet<string>();

            DockerViewRules.ToggleStack(group, opened, folded, false, true);
            var afterFold = DockerViewRules.IsOpen(group, opened, folded, false, true);
            DockerViewRules.ToggleStack(group, opened, folded, false, true);

            Assert.Multiple(() =>
            {
                Assert.That(afterFold, Is.False);
                Assert.That(DockerViewRules.IsOpen(group, opened, folded, false, true), Is.True);
                Assert.That(opened, Is.Empty);
            });
        }

        void ToggleGroup_WhenHostLine_ShouldFoldAndUnfoldAllItsStacksOnly()
        {
            var rows = new[] { Row(_Docker1, "a", stack: "web"), Row(_Docker1, "b", stack: "outils"), Row(_Guac, "c", stack: "app") };
            var groups = DockerViewRules.GroupByHostAndStack(rows, []);
            var collapsed = new HashSet<string>();
            var hostLine = groups.First(g => g.Host == _Docker1 && g.FirstOfHost).Key;

            DockerViewRules.ToggleGroup(groups, hostLine, collapsed);
            var afterFold = collapsed.Count;
            DockerViewRules.ToggleGroup(groups, hostLine, collapsed);

            Assert.Multiple(() =>
            {
                Assert.That(afterFold, Is.EqualTo(2));
                Assert.That(collapsed, Is.Empty);
            });
        }

        void PortUrl_ShouldLinkOnlyPublishedTcpPortsWithAWebInterface()
        {
            Assert.Multiple(() =>
            {
                Assert.That(DockerViewRules.PortUrl("172.21.3.20", new DockerPortDto { HostPort = 8080, ContainerPort = 80, Web = "http" }), Is.EqualTo("http://172.21.3.20:8080/"));
                Assert.That(DockerViewRules.PortUrl("172.21.3.20", new DockerPortDto { HostPort = 9443, ContainerPort = 9443, Web = "https" }),
                    Is.EqualTo("https://172.21.3.20:9443/"), "n'importe quel port, https constaté");
                Assert.That(DockerViewRules.PortUrl("fd00::20", new DockerPortDto { HostPort = 8080, ContainerPort = 80, Web = "http" }), Is.EqualTo("http://[fd00::20]:8080/"));
                Assert.That(DockerViewRules.PortUrl("172.21.3.20", new DockerPortDto { HostPort = 5432, ContainerPort = 5432 }), Is.Null, "publié, pas de web");
                Assert.That(DockerViewRules.PortUrl("172.21.3.20", new DockerPortDto { ContainerPort = 6379, Web = "http" }), Is.Null, "interne");
                Assert.That(DockerViewRules.PortUrl("172.21.3.20", new DockerPortDto { HostPort = 53, ContainerPort = 53, Protocol = "udp", Web = "http" }), Is.Null);
                Assert.That(DockerViewRules.PortUrl("", new DockerPortDto { HostPort = 8080, ContainerPort = 80, Web = "http" }), Is.Null);
            });
        }

        void HostLabel_WhenTwoHostsShareAName_ShouldAddTheDatacenterOrTheVmId()
        {
            var paris = Host("paris", "Paris DC1", 101, "docker-demo1");
            var twin = Host("lab", "Labo", 140, "docker-demo1");
            var rows = new[] { Row(_Docker1, "nginx", stack: "web"), Row(paris, "nginx", stack: "web") };

            Assert.Multiple(() =>
            {
                Assert.That(DockerViewRules.HostLabel(_Docker1, [_Docker1, _Guac]), Is.EqualTo("docker-demo1"));
                Assert.That(DockerViewRules.HostLabel(_Docker1, [_Docker1, paris]), Is.EqualTo("docker-demo1 (Labo)"));
                Assert.That(DockerViewRules.HostLabel(_Docker1, [_Docker1, twin]), Is.EqualTo("docker-demo1 (101)"), "même datacenter : le VMID");
                Assert.That(DockerViewRules.GroupByHost(rows).Select(g => g.Label), Is.EqualTo(new[] { "docker-demo1 (Labo)", "docker-demo1 (Paris DC1)" }));
                Assert.That(DockerViewRules.GroupByStack(rows).Select(g => g.Label), Is.EquivalentTo(new[] { "web · docker-demo1 (Labo)", "web · docker-demo1 (Paris DC1)" }));
            });
        }

        void ToggleStack_WhenStackIsHealthy_ShouldFlipTheRememberedChoice()
        {
            var group = Group("web");
            var opened = new HashSet<string>();
            var folded = new HashSet<string>();

            DockerViewRules.ToggleStack(group, opened, folded, false, false);
            var first = opened.Contains(group.Key);
            DockerViewRules.ToggleStack(group, opened, folded, false, false);

            Assert.Multiple(() =>
            {
                Assert.That(first, Is.True);
                Assert.That(opened, Is.Empty);
            });
        }

        void GroupByHostAndStack_WhenTwoHosts_ShouldKeepHostOrderStacksByNameAndNoStackLast()
        {
            var rows = new[]
            {
                Row(_Docker1, "agent"), Row(_Docker1, "web-nginx-1", stack: "web"), Row(_Guac, "web-app-1", stack: "web"), Row(_Docker1, "outils-redis-1", stack: "outils")
            };

            var groups = DockerViewRules.GroupByHostAndStack(rows, []);

            Assert.Multiple(() =>
            {
                Assert.That(groups.Select(g => $"{g.Host.VmName}/{g.Label}"), Is.EqualTo(new[] { "docker-demo1/outils", "docker-demo1/web", "docker-demo1/Hors pile", "guac-demo/web" }));
                Assert.That(groups.Select(g => g.FirstOfHost), Is.EqualTo(new[] { true, false, false, true }));
            });
        }

        void SetAllOpen_WhenUnfolding_ShouldOpenPilesButNotAloneContainers()
        {
            var groups = DockerViewRules.GroupByStack([Row(_Docker1, "a", stack: "web"), Row(_Docker1, "b", stack: "db"), Row(_Docker1, "c")]);
            var opened = new HashSet<string>();

            DockerViewRules.SetAllOpen(groups, true, opened, new HashSet<string>());
            var count = opened.Count;
            DockerViewRules.SetAllOpen(groups, false, opened, new HashSet<string>());

            Assert.Multiple(() =>
            {
                Assert.That(count, Is.EqualTo(2));
                Assert.That(opened, Is.Empty);
            });
        }

        void IsAllowed_WhenOneCheckedContainerFits_ShouldEnableTheButton()
        {
            var rows = new[] { Row(_Docker1, "nginx"), Row(_Docker1, "redis", "exited") };

            Assert.Multiple(() =>
            {
                Assert.That(DockerViewRules.IsAllowed(DockerAction.Start, rows), Is.True);
                Assert.That(DockerViewRules.Runnable(DockerAction.Start, rows).Select(r => r.Container.Name), Is.EqualTo(new[] { "redis" }));
                Assert.That(DockerViewRules.Runnable(DockerAction.Stop, rows).Select(r => r.Container.Name), Is.EqualTo(new[] { "nginx" }));
                Assert.That(DockerViewRules.IsAllowed(DockerAction.Start, [Row(_Docker1, "nginx")]), Is.False, "tous en marche : Démarrer grisé");
                Assert.That(DockerViewRules.IsAllowed(DockerAction.Start, []), Is.False);
            });
        }

        // <summary>Containers ticked then hidden by a filter were sent without warning; the bar and the dialog say so.</summary>
        void HiddenNoteAndTargets_WhenSelectedRowsAreFiltered_ShouldSayHowManyAndWhich()
        {
            Assert.Multiple(() =>
            {
                Assert.That(DockerViewRules.HiddenNote(0), Is.Null);
                Assert.That(DockerViewRules.HiddenNote(1), Is.EqualTo("dont 1 masqué"));
                Assert.That(DockerViewRules.HiddenNote(3), Is.EqualTo("dont 3 masqués"));
                Assert.That(DockerViewRules.HiddenTargets([]), Is.Null);
                Assert.That(DockerViewRules.HiddenTargets(["web-nginx-1", "outils-redis-1"]),
                    Is.EqualTo("Cochés mais masqués par la recherche ou un filtre (2) :\nweb-nginx-1\noutils-redis-1"));
            });
        }

        void IsOpen_WhenSearchingOrFailed_ShouldOpenWithoutTouchingTheChoice()
        {
            var group = Group("web");
            var opened = new HashSet<string>();
            var folded = new HashSet<string>();

            Assert.Multiple(() =>
            {
                Assert.That(DockerViewRules.IsOpen(group, opened, folded, true, false), Is.True, "recherche");
                Assert.That(DockerViewRules.IsOpen(group, opened, folded, false, true), Is.True, "en échec");
                Assert.That(opened, Is.Empty, "choix mémorisé inchangé");
            });
        }

        void GroupByHost_WhenRowsComeFromTwoVms_ShouldKeepHostOrderAndRowOrder()
        {
            var rows = new[] { Row(_Docker1, "nginx"), Row(_Docker1, "whoami"), Row(_Guac, "guacd") };

            var groups = DockerViewRules.GroupByHost(rows);

            Assert.Multiple(() =>
            {
                Assert.That(groups.Select(g => g.Label), Is.EqualTo(new[] { "docker-demo1", "guac-demo" }));
                Assert.That(groups[0].Items.Select(r => r.Container.Name), Is.EqualTo(new[] { "nginx", "whoami" }));
                Assert.That(groups[0].Key, Is.Not.EqualTo(groups[1].Key));
            });
        }

        void ImageDateKey_WhenOldestOrNewestFirst_ShouldOrderDatesAndKeepUnknownLast()
        {
            var old = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
            var recent = new DateTimeOffset(2026, 10, 1, 0, 0, 0, TimeSpan.Zero);

            Assert.Multiple(() =>
            {
                Assert.That(DockerViewRules.ImageDateKey(old, false), Is.LessThan(DockerViewRules.ImageDateKey(recent, false)));
                Assert.That(DockerViewRules.ImageDateKey(null, false), Is.GreaterThan(DockerViewRules.ImageDateKey(recent, false)));
                Assert.That(DockerViewRules.ImageDateKey(null, true), Is.LessThan(DockerViewRules.ImageDateKey(old, true)));
            });
        }

        void GroupByHostAndStack_WhenStackIsEmpty_ShouldShowItUnderItsHostOnly()
        {
            var rows = new[] { Row(_Docker1, "web-nginx-1", stack: "web", stackDto: _Web), Row(_Guac, "app", stack: "app") };
            var down = new DockerStackDto { Name = "archive", Directory = "/opt/stacks/archive", ComposeFile = "compose.yaml" };

            var groups = DockerViewRules.GroupByHostAndStack(rows, [(_Docker1, down), (_Docker1, _Web)]);

            Assert.Multiple(() =>
            {
                Assert.That(groups.Select(g => $"{g.Host.VmName}/{g.Label}"), Is.EqualTo(new[] { "docker-demo1/archive", "docker-demo1/web", "guac-demo/app" }));
                Assert.That(groups[0].Items, Is.Empty);
            });
        }

        void GroupByHostAndStack_WhenHostHasOnlyAnEmptyStack_ShouldShowHostAndStack()
        {
            var rows = new[] { Row(_Guac, "app", stack: "app") };
            var down = new DockerStackDto { Name = "archive", Directory = "/opt/stacks/archive", ComposeFile = "compose.yaml" };

            var groups = DockerViewRules.GroupByHostAndStack(rows, [(_Docker1, down)]);

            Assert.Multiple(() =>
            {
                Assert.That(groups.Select(g => $"{g.Host.VmName}/{g.Label}"), Is.EqualTo(new[] { "guac-demo/app", "docker-demo1/archive" }));
                Assert.That(groups[1].FirstOfHost, Is.True);
            });
        }

        void ResetsSortOnView_WhenGoingToStacksWhileImageSorts_ShouldBeTrueForEveryRank()
        {
            Assert.Multiple(() =>
            {
                Assert.That(DockerViewRules.ResetsSortOnView(DockerViewRules.ByStack, 0), Is.True);
                Assert.That(DockerViewRules.ResetsSortOnView(DockerViewRules.ByStack, 1), Is.True);
                Assert.That(DockerViewRules.ResetsSortOnView(DockerViewRules.ByStack, -1), Is.False);
                Assert.That(DockerViewRules.ResetsSortOnView(DockerViewRules.ByHost, 0), Is.False);
            });
        }

        void GroupByStack_WhenFollowingTheSortOrder_ShouldRankStacksByTheirFirstRow()
        {
            var rows = new[] { Row(_Docker1, "z-1", stack: "zeta"), Row(_Docker1, "a-1", stack: "alpha"), Row(_Docker1, "z-2", stack: "zeta"), Row(_Docker1, "m-1", stack: "mid") };

            Assert.Multiple(() =>
            {
                Assert.That(DockerViewRules.GroupByStack(rows, [], true).Select(g => g.Label), Is.EqualTo(new[] { "zeta", "alpha", "mid" }));
                Assert.That(DockerViewRules.GroupByStack(rows, [], false).Select(g => g.Label), Is.EqualTo(new[] { "alpha", "mid", "zeta" }));
                Assert.That(DockerViewRules.GroupByHostAndStack(rows, [], true).Select(g => g.Label), Is.EqualTo(new[] { "zeta", "alpha", "mid" }));
            });
        }

        void CandidateStacks_ShouldListEveryStackUpToThreeThenCountThem()
        {
            Assert.Multiple(() =>
            {
                Assert.That(DockerViewRules.CandidateStacks(["outils", "web"]), Is.EqualTo("outils, web"), "toutes les piles, pas seulement la première");
                Assert.That(DockerViewRules.CandidateStacks(["a", "b", "c", "d"]), Is.EqualTo("4 piles"));
                Assert.That(DockerViewRules.CandidateStacks([]), Is.Empty);
            });
        }

        void GroupByStack_WhenOneVm_ShouldNameGroupsByStackOnly()
        {
            var groups = DockerViewRules.GroupByStack([Row(_Docker1, "web-nginx-1", stack: "web", stackDto: _Web)]);

            Assert.Multiple(() =>
            {
                Assert.That(groups.Single().Label, Is.EqualTo("web"));
                Assert.That(groups.Single().Stack, Is.SameAs(_Web), "la pile du groupe porte son menu (journaux, compose.yaml)");
            });
        }

        void IsOpen_WhenStackIsHealthyAndNotChosen_ShouldStayFolded()
        {
            var group = Group("web");

            Assert.Multiple(() =>
            {
                Assert.That(DockerViewRules.IsOpen(group, new HashSet<string>(), new HashSet<string>(), false, false), Is.False, "repliée par défaut");
                Assert.That(DockerViewRules.IsOpen(group, new HashSet<string> { group.Key }, new HashSet<string>(), false, false), Is.True, "choix mémorisé");
            });
        }

        void IsOpen_WhenContainersAreAlone_ShouldAlwaysBeOpen()
        {
            var group = Group("");

            Assert.Multiple(() =>
            {
                Assert.That(DockerViewRules.IsPile(group), Is.False);
                Assert.That(DockerViewRules.IsOpen(group, new HashSet<string>(), new HashSet<string>(), false, false), Is.True);
            });
        }

        void GroupByStack_WhenSameStackRunsOnTwoVms_ShouldKeepThemApartAndPutNoStackLast()
        {
            var rows = new[]
            {
                Row(_Docker1, "agent"), Row(_Docker1, "web-nginx-1", stack: "web"), Row(_Guac, "web-app-1", stack: "web"), Row(_Docker1, "outils-redis-1", stack: "outils")
            };

            var groups = DockerViewRules.GroupByStack(rows);

            Assert.That(groups.Select(g => g.Label), Is.EqualTo(new[] { "outils · docker-demo1", "web · docker-demo1", "web · guac-demo", "Hors pile · docker-demo1" }));
        }

        void ToggleGroup_WhenHostLineAndOneStackAlreadyFolded_ShouldFoldTheOthers()
        {
            var rows = new[] { Row(_Docker1, "a", stack: "web"), Row(_Docker1, "b", stack: "outils") };
            var groups = DockerViewRules.GroupByHostAndStack(rows, []);
            var hostLine = groups.First(g => g.FirstOfHost).Key;
            var collapsed = new HashSet<string> { hostLine };

            DockerViewRules.ToggleGroup(groups, hostLine, collapsed);

            Assert.That(collapsed, Has.Count.EqualTo(2));
        }

        void ToggleGroup_WhenStackLine_ShouldFoldOnlyThatStack()
        {
            var rows = new[] { Row(_Docker1, "a", stack: "web"), Row(_Docker1, "b", stack: "outils") };
            var groups = DockerViewRules.GroupByHostAndStack(rows, []);
            var collapsed = new HashSet<string>();
            var stackLine = groups.First(g => !g.FirstOfHost).Key;

            DockerViewRules.ToggleGroup(groups, stackLine, collapsed);

            Assert.That(collapsed, Is.EquivalentTo(new[] { stackLine }));
        }

        void Published_ShouldKeepHostPortsWithTheWebOnesFirst()
        {
            var ports = DockerViewRules.Published(
            [
                new DockerPortDto { HostPort = 5432, ContainerPort = 5432 }, new DockerPortDto { ContainerPort = 6379 },
                new DockerPortDto { HostPort = 9443, ContainerPort = 9443, Web = "https" }, new DockerPortDto { HostPort = 8081, ContainerPort = 80, Web = "http" }
            ]);

            Assert.That(ports.Select(p => p.HostPort), Is.EqualTo(new int?[] { 8081, 9443, 5432 }));
        }

        void IsAllowed_Update_ShouldNeedAServiceOfAKnownStack()
        {
            Assert.Multiple(() =>
            {
                Assert.That(DockerViewRules.IsAllowed(DockerAction.Update, [Row(_Docker1, "agent")]), Is.False, "hors pile");
                Assert.That(DockerViewRules.IsAllowed(DockerAction.Update, [Row(_Docker1, "web-nginx-1", stack: "web", stackDto: _Web, service: "nginx")]), Is.True);
            });
        }

        void Urls_ShouldLeadToTheHostAndTheStackPages()
        {
            Assert.Multiple(() =>
            {
                Assert.That(DockerRules.HostUrl("dc 1", 104), Is.EqualTo("/docker/dc%201/104"));
                Assert.That(DockerRules.StackUrl("dc", 104, "web", "terminal"), Is.EqualTo("/docker/dc/104/web?tab=terminal"));
            });
        }

        void GroupByHostAndStack_WhenSameStackNameOnTwoHosts_ShouldGiveUniqueKeys()
        {
            var rows = new[] { Row(_Docker1, "a", stack: "web"), Row(_Guac, "b", stack: "web") };

            var groups = DockerViewRules.GroupByHostAndStack(rows, []);

            Assert.That(groups.Select(g => g.Key).Distinct().Count(), Is.EqualTo(2));
        }

        string StackState_ShouldTellAllPartOrNone(int running, int total)
        {
            var (text, tone) = DockerViewRules.StackState(running, total);
            return $"{text}|{tone}";
        }

        void Memory_WhenEnglish_ShouldDropTheTrailingZero(long bytes, string expected) =>
            Assert.That(global::Entities.Localization.LanguageScope.Render(global::Entities.Localization.Languages.English, () => DockerViewRules.Memory(bytes)),
                Is.EqualTo(expected));

        void RowKey_ShouldDistinguishTheSameNameOnTwoVms() =>
            Assert.That(DockerViewRules.RowKey(Row(_Docker1, "nginx")), Is.Not.EqualTo(DockerViewRules.RowKey(Row(_Guac, "nginx"))));

        void ShortFingerprint_ShouldKeepTheEnds() =>
            Assert.That(DockerViewRules.ShortFingerprint("SHA256:9f2cAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAa41e"), Is.EqualTo("SHA256:9f2c…a41e"));

        void Cpu_ShouldBeShort(double? percent, string expected) => Assert.That(DockerViewRules.Cpu(percent), Is.EqualTo(expected));

        void Memory_ShouldBeShort(long? bytes, string expected) => Assert.That(DockerViewRules.Memory(bytes), Is.EqualTo(expected));
    }

    private static DockerRowGroup Group(string stack) =>
        DockerViewRules.GroupByStack([Row(_Docker1, stack + "-1", stack: stack.Length == 0 ? null : stack)]).Single();
}
