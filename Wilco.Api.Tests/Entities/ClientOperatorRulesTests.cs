using Entities.Localization;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Client page "operator view": order of the chained runs, "Start all", "recommended", totals, disk, named problems.</summary>
[TestFixture]
public sealed class ClientOperatorRulesTests
{
    private static readonly DateTimeOffset _Now = new(2026, 10, 7, 9, 0, 0, TimeSpan.Zero);

    private static ClientVmDto Vm(int id, string? role, string status = "running", int cores = 4, long mem = 8L << 30, long storage = 100L << 30) =>
        new() { VmId = id, Name = $"vm-{id}", Role = role, Status = status, CpuCores = cores, MemTotal = mem, StorageBytes = storage };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Problems_WhenServicesAndVpnAreDown_ShouldNameThemOnce", Problems_WhenServicesAndVpnAreDown_ShouldNameThemOnce),
            ("RelaunchOutcome_WhenTheRelaunchEnds_ShouldSayItsResultAndWhatIsStillDown", RelaunchOutcome_WhenTheRelaunchEnds_ShouldSayItsResultAndWhatIsStillDown),
            ("Date_WhenTheProbeGivesTheOutageStart_ShouldKeepItRatherThanWhenTheAppFirstSawIt", Date_WhenTheProbeGivesTheOutageStart_ShouldKeepItRatherThanWhenTheAppFirstSawIt),
            ("MainDisk_ShouldBeTheFullestVolumeOfTheVm", MainDisk_ShouldBeTheFullestVolumeOfTheVm),
            ("Reached_ShouldWaitForTheStateTheStepAimsAt", Reached_ShouldWaitForTheStateTheStepAimsAt),
            ("InLanguage_WhenReadInEnglish_ShouldTranslateTheLabelsAndKeepTheDates", InLanguage_WhenReadInEnglish_ShouldTranslateTheLabelsAndKeepTheDates),
            ("RelaunchAdvised_WhenAServiceIsDown_ShouldBeAdvised", RelaunchAdvised_WhenAServiceIsDown_ShouldBeAdvised),
            ("Date_WhenAProblemIsKnown_ShouldKeepItsFirstSighting", Date_WhenAProblemIsKnown_ShouldKeepItsFirstSighting),
            ("IsLevel2_WhenRelaunch_ShouldBeLevel1", IsLevel2_WhenRelaunch_ShouldBeLevel1),
            ("Targets_WhenTheDatabaseIsPostgreSql_ShouldTreatItLikeMariaDb", Targets_WhenTheDatabaseIsPostgreSql_ShouldTreatItLikeMariaDb),
            ("BannerLines_WhenThePoolIsMissing_ShouldSayItWithoutASentenceForTheClient", BannerLines_WhenThePoolIsMissing_ShouldSayItWithoutASentenceForTheClient),
            ("VpnDown_WhenStateAndPingGiven_ShouldMatchTheHomePage (ClientVpnState.TunnelDown, 0, true, false)", () => VpnDown_WhenStateAndPingGiven_ShouldMatchTheHomePage(ClientVpnState.TunnelDown, 0, true, false)),
            ("VpnDown_WhenStateAndPingGiven_ShouldMatchTheHomePage (ClientVpnState.PingFailed, 0, true, false)", () => VpnDown_WhenStateAndPingGiven_ShouldMatchTheHomePage(ClientVpnState.PingFailed, 0, true, false)),
            ("VpnDown_WhenStateAndPingGiven_ShouldMatchTheHomePage (ClientVpnState.PingFailed, 1, false, true)", () => VpnDown_WhenStateAndPingGiven_ShouldMatchTheHomePage(ClientVpnState.PingFailed, 1, false, true)),
            ("VpnDown_WhenStateAndPingGiven_ShouldMatchTheHomePage (ClientVpnState.Up, 4, false, false)", () => VpnDown_WhenStateAndPingGiven_ShouldMatchTheHomePage(ClientVpnState.Up, 4, false, false)),
            ("VpnDown_WhenStateAndPingGiven_ShouldMatchTheHomePage (ClientVpnState.Failed, 0, false, false)", () => VpnDown_WhenStateAndPingGiven_ShouldMatchTheHomePage(ClientVpnState.Failed, 0, false, false)),
            ("HasVpn_WhenNoPeerAndNeverChecked_ShouldBeFalse", HasVpn_WhenNoPeerAndNeverChecked_ShouldBeFalse),
            ("Targets_WhenStarting_ShouldOnlyTakeStoppedVms", Targets_WhenStarting_ShouldOnlyTakeStoppedVms),
            ("""AppUrl_ShouldGiveAClickableAddressAndItsShortText ("https://app.acme.example", "https://app.acme.example", "app.acme.example")""", () => AppUrl_ShouldGiveAClickableAddressAndItsShortText("https://app.acme.example", "https://app.acme.example", "app.acme.example")),
            ("""AppUrl_ShouldGiveAClickableAddressAndItsShortText ("app.acme.example", "https://app.acme.example", "app.acme.example")""", () => AppUrl_ShouldGiveAClickableAddressAndItsShortText("app.acme.example", "https://app.acme.example", "app.acme.example")),
            ("""AppUrl_ShouldGiveAClickableAddressAndItsShortText ("https://app.acme.example/", "https://app.acme.example/", "app.acme.example")""", () => AppUrl_ShouldGiveAClickableAddressAndItsShortText("https://app.acme.example/", "https://app.acme.example/", "app.acme.example")),
            ("Problems_WhenThePingIsPartlyLost_ShouldNameTheVpnUnstable", Problems_WhenThePingIsPartlyLost_ShouldNameTheVpnUnstable),
            ("BannerLines_WhenWeKnowWhoStoppedTheVm_ShouldNameThem", BannerLines_WhenWeKnowWhoStoppedTheVm_ShouldNameThem),
            ("OffersStart_WhenOneVmIsStopped_ShouldOfferStartAll", OffersStart_WhenOneVmIsStopped_ShouldOfferStartAll),
            ("""CardPower_ShouldOfferRestartOrStartToWhoCanOperateTheVm ("running", true, PowerAction.Reboot)""", () => CardPower_ShouldOfferRestartOrStartToWhoCanOperateTheVm("running", true, PowerAction.Reboot)),
            ("""CardPower_ShouldOfferRestartOrStartToWhoCanOperateTheVm ("stopped", true, PowerAction.Start)""", () => CardPower_ShouldOfferRestartOrStartToWhoCanOperateTheVm("stopped", true, PowerAction.Start)),
            ("""CardPower_ShouldOfferRestartOrStartToWhoCanOperateTheVm ("running", false, null)""", () => CardPower_ShouldOfferRestartOrStartToWhoCanOperateTheVm("running", false, null)),
            ("""CardPower_ShouldOfferRestartOrStartToWhoCanOperateTheVm ("stopped", false, null)""", () => CardPower_ShouldOfferRestartOrStartToWhoCanOperateTheVm("stopped", false, null)),
            ("Targets_WhenRestartOrStart_ShouldPutTheDatabaseFirst", Targets_WhenRestartOrStart_ShouldPutTheDatabaseFirst),
            ("Targets_WhenStopping_ShouldPutTheDatabaseLast (ClientActionKind.ShutdownAll)", () => Targets_WhenStopping_ShouldPutTheDatabaseLast(ClientActionKind.ShutdownAll)),
            ("Targets_WhenStopping_ShouldPutTheDatabaseLast (ClientActionKind.StopAll)", () => Targets_WhenStopping_ShouldPutTheDatabaseLast(ClientActionKind.StopAll)),
            ("Totals_ShouldSumWhatIsAllocated", Totals_ShouldSumWhatIsAllocated),
            ("Problems_WhenAllIsWell_ShouldBeEmpty", Problems_WhenAllIsWell_ShouldBeEmpty),
            ("CardPower_WhenTheVmIsBusyWithATask_ShouldOfferNothing", CardPower_WhenTheVmIsBusyWithATask_ShouldOfferNothing),
            ("""ConsoleState_ShouldHideWithoutVmAccessAndGreyAStoppedVm ("running", true, ClientConsoleState.Ready)""", () => ConsoleState_ShouldHideWithoutVmAccessAndGreyAStoppedVm("running", true, ClientConsoleState.Ready)),
            ("""ConsoleState_ShouldHideWithoutVmAccessAndGreyAStoppedVm ("stopped", true, ClientConsoleState.Stopped)""", () => ConsoleState_ShouldHideWithoutVmAccessAndGreyAStoppedVm("stopped", true, ClientConsoleState.Stopped)),
            ("""ConsoleState_ShouldHideWithoutVmAccessAndGreyAStoppedVm ("running", false, ClientConsoleState.Hidden)""", () => ConsoleState_ShouldHideWithoutVmAccessAndGreyAStoppedVm("running", false, ClientConsoleState.Hidden)),
            ("""ConsoleState_ShouldHideWithoutVmAccessAndGreyAStoppedVm ("stopped", false, ClientConsoleState.Hidden)""", () => ConsoleState_ShouldHideWithoutVmAccessAndGreyAStoppedVm("stopped", false, ClientConsoleState.Hidden)),
            ("Confirmation_WhenTheButtonCutsTheWholeClient_ShouldAskTheCodeLikeTheCatalogue (ClientActionKind.ShutdownAll)", () => Assert.That(Confirmation_WhenTheButtonCutsTheWholeClient_ShouldAskTheCodeLikeTheCatalogue(ClientActionKind.ShutdownAll), Is.EqualTo(ClientOperationConfirmation.RetypeArmed))),
            ("Confirmation_WhenTheButtonCutsTheWholeClient_ShouldAskTheCodeLikeTheCatalogue (ClientActionKind.RestartAll)", () => Assert.That(Confirmation_WhenTheButtonCutsTheWholeClient_ShouldAskTheCodeLikeTheCatalogue(ClientActionKind.RestartAll), Is.EqualTo(ClientOperationConfirmation.RetypeArmed))),
            ("Confirmation_WhenTheButtonCutsTheWholeClient_ShouldAskTheCodeLikeTheCatalogue (ClientActionKind.StopAll)", () => Assert.That(Confirmation_WhenTheButtonCutsTheWholeClient_ShouldAskTheCodeLikeTheCatalogue(ClientActionKind.StopAll), Is.EqualTo(ClientOperationConfirmation.RetypeArmed))),
            ("Confirmation_WhenTheButtonCutsTheWholeClient_ShouldAskTheCodeLikeTheCatalogue (ClientActionKind.StartAll)", () => Assert.That(Confirmation_WhenTheButtonCutsTheWholeClient_ShouldAskTheCodeLikeTheCatalogue(ClientActionKind.StartAll), Is.EqualTo(ClientOperationConfirmation.Simple))),
            ("Confirmation_WhenTheButtonCutsTheWholeClient_ShouldAskTheCodeLikeTheCatalogue (ClientActionKind.RelaunchApp)", () => Assert.That(Confirmation_WhenTheButtonCutsTheWholeClient_ShouldAskTheCodeLikeTheCatalogue(ClientActionKind.RelaunchApp), Is.EqualTo(ClientOperationConfirmation.Simple))),
            ("AppUrl_WhenEmpty_ShouldBeNull (null)", () => AppUrl_WhenEmpty_ShouldBeNull(null)),
            ("""AppUrl_WhenEmpty_ShouldBeNull ("  ")""", () => AppUrl_WhenEmpty_ShouldBeNull("  ")));

        void Problems_WhenServicesAndVpnAreDown_ShouldNameThemOnce()
        {
            var checks = new ClientChecksDto
            {
                Code = "acme",
                Services = new ClientServicesDto
                {
                    State = ClientConnectorState.Ok,
                    Services =
                    [
                        new ClientServiceDto { Name = "acme · API", Family = "API", Status = UptimeStatus.Down },
                        new ClientServiceDto { Name = "acme · API 2", Family = "API", Status = UptimeStatus.Down },
                        new ClientServiceDto { Name = "acme · Web", Family = "Web", Status = UptimeStatus.Up },
                        new ClientServiceDto { Name = "acme · Partage", Status = UptimeStatus.Down }
                    ]
                },
                Vpn = new ClientVpnDto { State = ClientVpnState.TunnelDown },
                Certificate = new ClientCertificateDto { DaysLeft = -2 }
            };

            var problems = ClientOperatorRules.Problems(checks);

            Assert.Multiple(() =>
            {
                Assert.That(problems.Select(p => p.Key), Is.EqualTo(new[] { "service:API", "service:acme · Partage", "vpn", "certificate" }));
                Assert.That(problems.Select(p => p.Label), Is.EqualTo(new[] { "API en panne", "acme · Partage en panne", "VPN coupé", "Certificat expiré" }));
            });
        }

        void RelaunchOutcome_WhenTheRelaunchEnds_ShouldSayItsResultAndWhatIsStillDown()
        {
            var run = new ClientRunDto { Label = "Relance des services de l'application", Status = SemaphoreTaskStatus.Success };
            var checks = new ClientChecksDto
            {
                Code = "citadel",
                Services = new ClientServicesDto
                {
                    Services = [new ClientServiceDto { Name = "citadel-web", Family = "Web", Status = UptimeStatus.Down }, new ClientServiceDto { Name = "api", Status = UptimeStatus.Up }]
                }
            };

            var down = ClientOperatorRules.RelaunchOutcome(ClientActionKind.RelaunchApp, run, checks, "00:02");
            var notRead = ClientOperatorRules.RelaunchOutcome(ClientActionKind.RelaunchApp, run, null, null);
            var failed = ClientOperatorRules.RelaunchOutcome(ClientActionKind.RelaunchApp, run with { Status = SemaphoreTaskStatus.Error, Message = "unreachable." },
                checks, "00:02");

            Assert.Multiple(() =>
            {
                Assert.That(down, Is.EqualTo((true, true, "Relance des services de l'application réussie, relu à 00:02, toujours en panne : Web")));
                Assert.That(notRead.Success && !notRead.StillDown, Is.True);
                Assert.That(failed, Is.EqualTo((false, false, "Relance des services de l'application en échec : unreachable.")));
            });
        }

        void Date_WhenTheProbeGivesTheOutageStart_ShouldKeepItRatherThanWhenTheAppFirstSawIt()
        {
            var start = new DateTimeOffset(2026, 10, 22, 21, 46, 0, TimeSpan.Zero);
            var checks = new ClientChecksDto
            {
                Code = "citadel",
                Services = new ClientServicesDto
                {
                    State = ClientConnectorState.Ok,
                    Services = [new ClientServiceDto { Name = "citadel · Web", Family = "Web", Status = UptimeStatus.Down, DownSince = start }]
                }
            };

            var (problems, seen) = ClientOperatorRules.Date(ClientOperatorRules.Problems(checks), new Dictionary<string, DateTimeOffset>(), start.AddMinutes(12));

            Assert.Multiple(() =>
            {
                Assert.That(problems[0].Since, Is.EqualTo(start), "« depuis » lu sur la sonde : un redémarrage de l'application ne le remet pas à zéro");
                Assert.That(seen["service:Web"], Is.EqualTo(start));
            });
        }

        void MainDisk_ShouldBeTheFullestVolumeOfTheVm()
        {
            var disks = new[]
            {
                new ClientDiskDto { VmId = 1, Mount = "C:\\", TotalBytes = 100, UsedBytes = 40 },
                new ClientDiskDto { VmId = 1, Mount = "D:\\", TotalBytes = 100, UsedBytes = 80 },
                new ClientDiskDto { VmId = 2, Mount = "/", TotalBytes = 100, UsedBytes = 99 }
            };

            Assert.Multiple(() =>
            {
                Assert.That(ClientOperatorRules.MainDisk(disks, 1)?.Mount, Is.EqualTo("D:\\"));
                Assert.That(ClientOperatorRules.MainDisk(disks, 3), Is.Null);
            });
        }

        void Reached_ShouldWaitForTheStateTheStepAimsAt()
        {
            static GuestSummary Guest(string status) => new() { DatacenterId = "dc", DatacenterName = "Metz", Node = "metz-pve-01", VmId = 5000, Name = "acme-app-01", Status = status };

            Assert.Multiple(() =>
            {
                Assert.That(ClientOperatorRules.Reached(PowerAction.Shutdown, Guest("running")), Is.False, "sous HA : demande transmise, VM encore en marche");
                Assert.That(ClientOperatorRules.Reached(PowerAction.Stop, Guest("paused")), Is.False);
                Assert.That(ClientOperatorRules.Reached(PowerAction.Shutdown, Guest("stopped")), Is.True);
                Assert.That(ClientOperatorRules.Reached(PowerAction.Start, Guest("stopped")), Is.False);
                Assert.That(ClientOperatorRules.Reached(PowerAction.Start, Guest("running")), Is.True);
                Assert.That(ClientOperatorRules.Reached(PowerAction.Reboot, Guest("running")), Is.True, "redémarrage : sa tâche suffit");
            });
        }

        void InLanguage_WhenReadInEnglish_ShouldTranslateTheLabelsAndKeepTheDates()
        {
            var earlier = _Now.AddMinutes(-12);
            var checks = new ClientChecksDto
            {
                Code = "acme",
                Vpn = new ClientVpnDto { State = ClientVpnState.TunnelDown },
                Problems = [new ClientProblemDto("vpn", "VPN coupé", earlier)]
            };

            using var english = new LanguageScope(Languages.English);
            var problems = ClientOperatorRules.InLanguage(checks);

            Assert.That(problems, Is.EqualTo(new[] { new ClientProblemDto("vpn", "VPN down", earlier) }));
        }

        void RelaunchAdvised_WhenAServiceIsDown_ShouldBeAdvised()
        {
            ClientServicesDto Services(params UptimeStatus[] statuses) =>
                new() { State = ClientConnectorState.Ok, Services = [.. statuses.Select(s => new ClientServiceDto { Status = s })] };

            Assert.Multiple(() =>
            {
                Assert.That(ClientOperatorRules.RelaunchAdvised(Services(UptimeStatus.Up, UptimeStatus.Down)), Is.True);
                Assert.That(ClientOperatorRules.RelaunchAdvised(Services(UptimeStatus.Up, UptimeStatus.Pending)), Is.False);
                Assert.That(ClientOperatorRules.RelaunchAdvised(new ClientServicesDto { State = ClientConnectorState.Unavailable }), Is.False);
                Assert.That(ClientOperatorRules.RelaunchAdvised(null), Is.False);
            });
        }

        void Date_WhenAProblemIsKnown_ShouldKeepItsFirstSighting()
        {
            var earlier = _Now.AddMinutes(-12);
            var seen = new Dictionary<string, DateTimeOffset> { ["vpn"] = earlier, ["certificate"] = earlier };
            var problems = new[] { new ClientProblemDto("vpn", "VPN coupé", null), new ClientProblemDto("service:API", "API en panne", null) };

            var (dated, next) = ClientOperatorRules.Date(problems, seen, _Now);

            Assert.Multiple(() =>
            {
                Assert.That(dated.Select(p => p.Since), Is.EqualTo(new DateTimeOffset?[] { earlier, _Now }));
                Assert.That(next.Keys, Is.EquivalentTo(new[] { "vpn", "service:API" }), "le certificat réparé est oublié");
            });
        }

        void IsLevel2_WhenRelaunch_ShouldBeLevel1()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ClientOperatorRules.IsLevel2(ClientActionKind.RelaunchApp), Is.False);
                Assert.That(ClientOperatorRules.IsLevel2(ClientActionKind.RelaunchVpn), Is.False);
                Assert.That(Enum.GetValues<ClientActionKind>().Where(ClientOperatorRules.IsLevel2),
                    Is.EquivalentTo(new[] { ClientActionKind.RestartAll, ClientActionKind.ShutdownAll, ClientActionKind.StopAll, ClientActionKind.StartAll }));
                Assert.That(Enum.GetValues<ClientActionKind>().Where(ClientOperatorRules.IsSequence), Is.EquivalentTo(Enum.GetValues<ClientActionKind>().Where(ClientOperatorRules.IsLevel2)));
            });
        }

        void Targets_WhenTheDatabaseIsPostgreSql_ShouldTreatItLikeMariaDb()
        {
            var vms = new[] { Vm(5000, "PostgreSQL"), Vm(5001, "Application") };

            Assert.Multiple(() =>
            {
                Assert.That(ClientOperatorRules.Targets(vms, ClientActionKind.RestartAll).Select(v => v.VmId), Is.EqualTo(new[] { 5000, 5001 }));
                Assert.That(ClientOperatorRules.Targets(vms, ClientActionKind.ShutdownAll).Select(v => v.VmId), Is.EqualTo(new[] { 5001, 5000 }));
                Assert.That(ClientOperatorRules.IsDatabase("PostgreSQL"), Is.True);
                Assert.That(ClientOperatorRules.IsDatabase("Web"), Is.False);
            });
        }

        void BannerLines_WhenThePoolIsMissing_ShouldSayItWithoutASentenceForTheClient()
        {
            var alert = new ClientAlertDto { Kind = ClientAlertKind.PoolMissing, Subject = "vide", Message = "pool « vide » absent de Metz : supprimé ou renommé dans Proxmox" };

            var line = ClientOperatorRules.BannerLines([], [alert], "vide").Single();

            Assert.Multiple(() =>
            {
                Assert.That(line.Key, Is.EqualTo("pool"));
                Assert.That(line.Label, Does.StartWith("Pool « vide » absent de Metz"));
                Assert.That(line.Saying, Is.Null, "c'est chez nous : rien à dire au client");
            });
        }

        void VpnDown_WhenStateAndPingGiven_ShouldMatchTheHomePage(ClientVpnState state, int received, bool down, bool partly)
        {
            var vpn = new ClientVpnDto { State = state, PingSent = 4, PingReceived = received };

            Assert.Multiple(() =>
            {
                Assert.That(ClientOperatorRules.VpnDown(vpn), Is.EqualTo(down));
                Assert.That(ClientOperatorRules.VpnPingPartlyLost(vpn), Is.EqualTo(partly));
                Assert.That(VpnCheckParser.Level(state, received) == ClientCheckLevel.Critical, Is.EqualTo(down), "même règle que l'accueil");
            });
        }

        void HasVpn_WhenNoPeerAndNeverChecked_ShouldBeFalse()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ClientOperatorRules.HasVpn(new ClientChecksDto { Code = "acme" }), Is.False);
                Assert.That(ClientOperatorRules.HasVpn(new ClientChecksDto { Code = "acme", Network = new ClientNetworkDto { VpnPeers = [new ClientNetworkEntryDto("192.0.2.1")] } }), Is.True);
                Assert.That(ClientOperatorRules.HasVpn(new ClientChecksDto { Code = "acme", Vpn = new ClientVpnDto { State = ClientVpnState.TunnelDown } }), Is.True);
            });
        }

        void Targets_WhenStarting_ShouldOnlyTakeStoppedVms()
        {
            var vms = new[] { Vm(5000, "Application", "stopped"), Vm(5001, "MariaDB", "stopped"), Vm(5002, "Web") };

            Assert.Multiple(() =>
            {
                Assert.That(ClientOperatorRules.Targets(vms, ClientActionKind.StartAll).Select(v => v.VmId), Is.EqualTo(new[] { 5001, 5000 }));
                Assert.That(ClientOperatorRules.Targets(vms, ClientActionKind.RestartAll).Select(v => v.VmId), Is.EqualTo(new[] { 5002 }), "redémarrer : celles qui tournent");
            });
        }

        void AppUrl_ShouldGiveAClickableAddressAndItsShortText(string value, string url, string text)
        {
            var address = ClientOperatorRules.AppUrl(value);

            Assert.Multiple(() =>
            {
                Assert.That(address, Is.EqualTo(url));
                Assert.That(ClientOperatorRules.ShortUrl(address!), Is.EqualTo(text));
            });
        }

        void Problems_WhenThePingIsPartlyLost_ShouldNameTheVpnUnstable()
        {
            var checks = new ClientChecksDto
            {
                Code = "delta", Vpn = new ClientVpnDto { State = ClientVpnState.PingFailed, PingSent = 4, PingReceived = 1 },
                Certificate = new ClientCertificateDto { DaysLeft = 40 }
            };

            Assert.That(ClientOperatorRules.Problems(checks).Select(p => p.Key), Is.EqualTo(new[] { "vpn-ping" }), "aussi dans le bandeau");
        }

        void BannerLines_WhenWeKnowWhoStoppedTheVm_ShouldNameThem()
        {
            ClientAlertDto[] alerts =
            [
                new() { Kind = ClientAlertKind.VmStopped, Subject = "delta-web-01", VmId = 5031, StoppedBy = "julie.martin@pve", StoppedAt = DateTimeOffset.UtcNow.AddDays(-23) }
            ];

            var line = ClientOperatorRules.BannerLines([], alerts, "delta").Single();

            Assert.That(line.Label, Is.EqualTo("delta-web-01 arrêtée par Julie Martin"), "un arrêt peut-être voulu : dit avant « Démarrer »");
        }

        void OffersStart_WhenOneVmIsStopped_ShouldOfferStartAll()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ClientOperatorRules.OffersStart([Vm(1, "Application"), Vm(2, "MariaDB", "stopped")]), Is.True);
                Assert.That(ClientOperatorRules.OffersStart([Vm(1, "Application"), Vm(2, "MariaDB")]), Is.False);
            });
        }

        void CardPower_ShouldOfferRestartOrStartToWhoCanOperateTheVm(string status, bool canOperate, PowerAction? expected)
        {
            // What the page offers depending on the state of the VM (start if stopped; restart or shut down if running).
            var allowed = status == "running" ? new[] { PowerAction.Reboot, PowerAction.Shutdown } : [PowerAction.Start];
            var vm = Vm(5001, "MariaDB", status) with { CanOperate = canOperate, AllowedActions = allowed };

            Assert.That(ClientOperatorRules.CardPower(vm), Is.EqualTo(expected));
        }

        void Targets_WhenRestartOrStart_ShouldPutTheDatabaseFirst()
        {
            var vms = new[] { Vm(5000, "Application"), Vm(5001, "MariaDB"), Vm(5002, "Web") };

            Assert.That(ClientOperatorRules.Targets(vms, ClientActionKind.RestartAll).Select(v => v.VmId), Is.EqualTo(new[] { 5001, 5000, 5002 }));
        }

        void Targets_WhenStopping_ShouldPutTheDatabaseLast(ClientActionKind action)
        {
            var vms = new[] { Vm(5001, "MariaDB"), Vm(5000, "Application"), Vm(5002, "Web") };

            Assert.That(ClientOperatorRules.Targets(vms, action).Select(v => v.VmId), Is.EqualTo(new[] { 5000, 5002, 5001 }));
        }

        void Totals_ShouldSumWhatIsAllocated()
        {
            var totals = ClientOperatorRules.Totals([Vm(1, "Application", cores: 8, mem: 16L << 30, storage: 200L << 30), Vm(2, "MariaDB", "stopped", 4, 24L << 30, 440L << 30)]);

            Assert.That(totals, Is.EqualTo(new ClientTotalsDto(2, 12, 40L << 30, 640L << 30)));
        }

        void Problems_WhenAllIsWell_ShouldBeEmpty()
        {
            var checks = new ClientChecksDto { Code = "acme", Vpn = new ClientVpnDto { State = ClientVpnState.Up }, Certificate = new ClientCertificateDto { DaysLeft = 40 } };

            Assert.That(ClientOperatorRules.Problems(checks), Is.Empty);
        }

        void CardPower_WhenTheVmIsBusyWithATask_ShouldOfferNothing() =>
            Assert.That(ClientOperatorRules.CardPower(Vm(5001, "MariaDB") with { CanOperate = true, AllowedActions = [] }), Is.Null);

        void ConsoleState_ShouldHideWithoutVmAccessAndGreyAStoppedVm(string status, bool canConsole, ClientConsoleState expected) =>
            Assert.That(ClientOperatorRules.ConsoleState(Vm(5001, "MariaDB", status) with { CanConsole = canConsole }), Is.EqualTo(expected));

        ClientOperationConfirmation Confirmation_WhenTheButtonCutsTheWholeClient_ShouldAskTheCodeLikeTheCatalogue(ClientActionKind action) =>
            ClientOperatorRules.Confirmation(action);

        void AppUrl_WhenEmpty_ShouldBeNull(string? value) => Assert.That(ClientOperatorRules.AppUrl(value), Is.Null);
    }
}
