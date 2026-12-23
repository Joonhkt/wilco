using System.IO.Compression;
using Entities.Models;
using Entities.Services;
using Entities.Settings;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class ReportMailRulesTests
{
    private static readonly DateTimeOffset _Now = new(2026, 10, 19, 6, 0, 0, TimeSpan.Zero);
    private const double Gib = 1024d * 1024 * 1024;

    /// <summary>Points every 3 h over 8 days, value given by the hour elapsed since the start.</summary>
    private static IReadOnlyList<ReportSample> Series(Func<int, (double Avg, double Max)> value) =>
    [
        .. Enumerable.Range(0, 64).Select(i =>
        {
            var (avg, max) = value(i);
            return new ReportSample(_Now.AddHours(-3 * (63 - i)).ToUnixTimeSeconds(), avg, max);
        })
    ];

    private static ReportNodeData Node(string name, string dc, double cpuPeak, double ramPeak, long uptime = 30 * 86400, int peakIndex = 40) => new()
    {
        DatacenterId = dc, DatacenterName = dc == "dc1" ? "Paris" : "Cobalt", Name = name, Online = true, UptimeSeconds = uptime,
        Usage = new Dictionary<ReportPeriod, ReportUsage>
        {
            [ReportPeriod.Week] = new()
            {
                Cpu = Series(i => (i == peakIndex ? cpuPeak : 0.2, i == peakIndex ? cpuPeak : 0.3)),
                Mem = Series(i => (i == peakIndex ? ramPeak * 16 * Gib : 8 * Gib, i == peakIndex ? ramPeak * 16 * Gib : 9 * Gib)),
                MemTotal = 16 * Gib
            }
        }
    };

    private static ReportGuestData Guest(string name, string dc, int vmId, double memAvg) => new()
    {
        DatacenterId = dc, DatacenterName = dc == "dc1" ? "Paris" : "Cobalt", VmId = vmId, Name = name,
        Usage = new Dictionary<ReportPeriod, ReportUsage>
        {
            [ReportPeriod.Week] = new() { Cpu = Series(_ => (0.1, 0.5)), Mem = Series(_ => (memAvg * Gib, (memAvg + 1) * Gib)), MemTotal = 16 * Gib }
        }
    };

    private static ReportDataDto Data() => new()
    {
        ReadAt = _Now,
        Datacenters = [new ReportPlaceDto("dc1", "Paris", false), new ReportPlaceDto("dc2", "Cobalt", false)],
        PbsServers = [new ReportPlaceDto("pbs1", "pbs-paris", true)],
        Nodes = [Node("pve1", "dc1", 0.5, 0.6), Node("pve2", "dc1", 0.92, 0.7), Node("cob-pve1", "dc2", 0.48, 0.84, uptime: 3600)],
        Guests = [Guest("sql-paris", "dc1", 101, 13), Guest("gitlab", "dc1", 102, 10), Guest("web", "dc1", 103, 2), Guest("erp", "dc2", 201, 5)],
        GuestCounts = new Dictionary<string, int> { ["dc1"] = 100, ["dc2"] = 42 },
        Storages =
        [
            new ReportStorageData
            {
                PlaceId = "dc1", PlaceName = "Paris", Name = "Ceph", Kind = ReportStorageKind.Ceph, Used = 86, Total = 100, Link = "/datacenters/dc1?tab=ceph",
                History = new Dictionary<ReportPeriod, IReadOnlyList<ReportSample>>
                {
                    [ReportPeriod.Month] = Series(i => (80 + i * 0.1, 80 + i * 0.1)), [ReportPeriod.Week] = Series(i => (80 + i * 0.1, 80 + i * 0.1))
                }
            },
            new ReportStorageData { PlaceId = "pbs1", PlaceName = "pbs-paris", Name = "backups", Kind = ReportStorageKind.Pbs, Used = 40, Total = 100 }
        ],
        Runs =
        [
            .. Enumerable.Range(0, 7).Select(d => new ReportRunData("dc1", "Paris", "Nocturne", _Now.AddDays(-d - 0.5), ReportRunResult.Ok, null)),
            new ReportRunData("dc2", "Cobalt", "Nocturne", _Now.AddDays(-3), ReportRunResult.Missed, "/planificateur"),
            new ReportRunData("dc1", "Paris", "Midi", _Now.AddDays(-2), ReportRunResult.Warning, null),
            new ReportRunData("dc1", "Paris", "Ancienne", _Now.AddDays(-9), ReportRunResult.Failed, null)
        ],
        NoBackup = [new ReportNoBackupData("dc1", "Paris", 103, "web", null), new ReportNoBackupData("dc1", "Paris", 101, "sql-paris", _Now.AddHours(-2))],
        Findings = [new ReportFindingData(HealthSeverity.Critical, "Quorum perdu", "Paris", "/health", "dc-quorum", "quorum-lost")],
        Labo = [new ReportLaboData("vm-build", "Julie", _Now.AddDays(2), "/lab/environments/e1")],
        Operations = 142, Operators = 4, Packages = 14, RebootNodes = ["pve2"]
    };

    private static ReportView View(ReportDataDto? data = null, string? ai = null) =>
        new() { Data = data ?? Data(), Now = _Now, Zone = TimeZoneInfo.Utc, AiRecommendation = ai };

    private static ReportCapacityData CapacityOf(string dc) => new(dc,
    [
        new ReportCapacityAxis(LoadAxis.Storage, 61, false, 6),
        new ReportCapacityAxis(LoadAxis.Cpu, 42, false, null),
        new ReportCapacityAxis(LoadAxis.Ram, 88, true, 4.2),
        new ReportCapacityAxis(LoadAxis.Iowait, 9, true, null)
    ]);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Refusal_WhenNestedColumnsOrBadThreshold_ShouldRefuse", Refusal_WhenNestedColumnsOrBadThreshold_ShouldRefuse),
            ("CapacityRead_WhenEmptyOrADatacenterFailed_ShouldReadAgainNextTime", () =>
            {
                var read = new ReportDataDto { Capacity = [new ReportCapacityData("dc", [])] };
                Assert.That(ReportMailRender.CapacityRead(true, read), Is.True);
                Assert.That(ReportMailRender.CapacityRead(true, read with { CapacityIncomplete = true }), Is.False, "un datacenter illisible");
                Assert.That(ReportMailRender.CapacityRead(true, new ReportDataDto()), Is.False, "rien lu");
                Assert.That(ReportMailRender.CapacityRead(false, read), Is.False, "pas demandée");
            }),
            ("Render_WhenTextAndHtmlBlocks_ShouldReplaceKeywordsAndEscapeValues", Render_WhenTextAndHtmlBlocks_ShouldReplaceKeywordsAndEscapeValues),
            ("Render_WhenDefaultLayout_ShouldShowEachObjectWithLinksAndRings", Render_WhenDefaultLayout_ShouldShowEachObjectWithLinksAndRings),
            ("Filter_WhenOneDatacenterChosen_ShouldKeepItsPackagesRebootsAndLabo", Filter_WhenOneDatacenterChosen_ShouldKeepItsPackagesRebootsAndLabo),
            ("Evaluate_WhenProvided_ShouldComputeOnlineBackupsAndOperations", Evaluate_WhenProvided_ShouldComputeOnlineBackupsAndOperations),
            ("Todo_WhenPbsGivesFullDate_ShouldUseItLikeHealth", Todo_WhenPbsGivesFullDate_ShouldUseItLikeHealth),
            ("Todo_WhenPbsFullDateIsAlreadyPast_ShouldNotCiteTheStorage", Todo_WhenPbsFullDateIsAlreadyPast_ShouldNotCiteTheStorage),
            ("Prompt_WhenVmsInNoBackup_ShouldOfferAJobByToken", Prompt_WhenVmsInNoBackup_ShouldOfferAJobByToken),
            ("Evaluate_WhenTheUpdatesOfTheChosenDatacentersWereNotRead_ShouldSayUnknownRatherThanZero", Evaluate_WhenTheUpdatesOfTheChosenDatacentersWereNotRead_ShouldSayUnknownRatherThanZero),
            ("Prompt_WhenFacts_ShouldCarryNoNameAndRestoreTokens", Prompt_WhenFacts_ShouldCarryNoNameAndRestoreTokens),
            ("Render_WhenCapacityBlock_ShouldListAxesWithMonthsToFull", Render_WhenCapacityBlock_ShouldListAxesWithMonthsToFull),
            ("Fill_WhenSeveralStorages_ShouldWeighByCapacityLikeDatacenterPage", Fill_WhenSeveralStorages_ShouldWeighByCapacityLikeDatacenterPage),
            ("Png_WhenQuarterArc_ShouldColorTopRightAndLeaveCornersTransparent", Png_WhenQuarterArc_ShouldColorTopRightAndLeaveCornersTransparent),
            ("Created_WhenRamPeakOfOneDatacenter_ShouldTakeAggregatedPeak", Created_WhenRamPeakOfOneDatacenter_ShouldTakeAggregatedPeak),
            ("Filter_WhenOneDatacenterChosen_ShouldKeepItAndAllPbs", Filter_WhenOneDatacenterChosen_ShouldKeepItAndAllPbs),
            ("AboveThreshold_WhenPeaksPassThreshold_ShouldListHostsHighestFirst", AboveThreshold_WhenPeaksPassThreshold_ShouldListHostsHighestFirst),
            ("DaysAbove_WhenTheWindowTouchesEightDates_ShouldNeverSayMoreThanSeven", DaysAbove_WhenTheWindowTouchesEightDates_ShouldNeverSayMoreThanSeven),
            ("Todo_WhenStorageFillsAndPackagesWait_ShouldListUrgentFirst", Todo_WhenStorageFillsAndPackagesWait_ShouldListUrgentFirst),
            ("Render_WhenShortVersion_ShouldKeepTitleRingsRecommendationButton", Render_WhenShortVersion_ShouldKeepTitleRingsRecommendationButton),
            ("Png_WhenRingDrawn_ShouldBeValidPngAtDoubleSize", Png_WhenRingDrawn_ShouldBeValidPngAtDoubleSize),
            ("Render_WhenPreviousFigures_ShouldShowChanges", Render_WhenPreviousFigures_ShouldShowChanges),
            ("Hungry_WhenByDatacenter_ShouldKeepTopByRamPerDatacenter", Hungry_WhenByDatacenter_ShouldKeepTopByRamPerDatacenter),
            ("Recommendation_WhenAiAnswered_ShouldPreferIt_ElseRule", Recommendation_WhenAiAnswered_ShouldPreferIt_ElseRule),
            ("OnItsPage_ShouldNameTheSendSettingsOfTheCatalog", OnItsPage_ShouldNameTheSendSettingsOfTheCatalog),
            ("DaysToFull_WhenFillRises_ShouldProjectSlope", DaysToFull_WhenFillRises_ShouldProjectSlope),
            ("Replace_WhenKnownAndUnknownKeywords_ShouldReplaceKnownOnly", Replace_WhenKnownAndUnknownKeywords_ShouldReplaceKnownOnly),
            ("Filter_WhenOneDatacenterChosen_ShouldFilterCapacity", Filter_WhenOneDatacenterChosen_ShouldFilterCapacity),
            ("Backups_WhenWeekRuns_ShouldCountByOutcomeWithinPeriod", Backups_WhenWeekRuns_ShouldCountByOutcomeWithinPeriod),
            ("NoBackup_WhenVmIsThePbsItself_ShouldLeaveItOut", NoBackup_WhenVmIsThePbsItself_ShouldLeaveItOut),
            ("Todo_WhenPbsHasPackages_ShouldListThem", Todo_WhenPbsHasPackages_ShouldListThem),
            ("When_WhenAboveSeveralDays_ShouldCountDays", When_WhenAboveSeveralDays_ShouldCountDays),
            ("""Refusal_WhenKeywordName_ShouldCheckFormatAndUniqueness ("ram_paris_pic", null)""", () => Refusal_WhenKeywordName_ShouldCheckFormatAndUniqueness("ram_paris_pic", null)),
            ("""Refusal_WhenKeywordName_ShouldCheckFormatAndUniqueness ("Ram", "minuscules")""", () => Refusal_WhenKeywordName_ShouldCheckFormatAndUniqueness("Ram", "minuscules")),
            ("""Refusal_WhenKeywordName_ShouldCheckFormatAndUniqueness ("1ram", "minuscules")""", () => Refusal_WhenKeywordName_ShouldCheckFormatAndUniqueness("1ram", "minuscules")),
            ("""Refusal_WhenKeywordName_ShouldCheckFormatAndUniqueness ("cpu", "fourni")""", () => Refusal_WhenKeywordName_ShouldCheckFormatAndUniqueness("cpu", "fourni")),
            ("""Refusal_WhenKeywordName_ShouldCheckFormatAndUniqueness ("doublon", "existe déjà")""", () => Refusal_WhenKeywordName_ShouldCheckFormatAndUniqueness("doublon", "existe déjà")),
            ("Created_WhenCephDaysToFull_ShouldGiveDays", Created_WhenCephDaysToFull_ShouldGiveDays),
            ("Render_WhenBackupChips_ShouldNotLeaveTrailingCommaInText", Render_WhenBackupChips_ShouldNotLeaveTrailingCommaInText),
            ("Render_WhenHungryVms_ShouldWriteAverageThenPeakOnTotal", Render_WhenHungryVms_ShouldWriteAverageThenPeakOnTotal),
            ("Render_WhenNoPublicAddress_ShouldWriteNoLink", Render_WhenNoPublicAddress_ShouldWriteNoLink),
            ("""DueSlot_WhenMondayEightWithTwelveHourCatchUp_ShouldReturnSlotOnlyInWindow ("2026-10-19T08:00", "2026-10-19T08")""", () => DueSlot_WhenMondayEightWithTwelveHourCatchUp_ShouldReturnSlotOnlyInWindow("2026-10-19T08:00", "2026-10-19T08")),
            ("""DueSlot_WhenMondayEightWithTwelveHourCatchUp_ShouldReturnSlotOnlyInWindow ("2026-10-19T19:59", "2026-10-19T08")""", () => DueSlot_WhenMondayEightWithTwelveHourCatchUp_ShouldReturnSlotOnlyInWindow("2026-10-19T19:59", "2026-10-19T08")),
            ("""DueSlot_WhenMondayEightWithTwelveHourCatchUp_ShouldReturnSlotOnlyInWindow ("2026-10-19T20:01", null)""", () => DueSlot_WhenMondayEightWithTwelveHourCatchUp_ShouldReturnSlotOnlyInWindow("2026-10-19T20:01", null)),
            ("""DueSlot_WhenMondayEightWithTwelveHourCatchUp_ShouldReturnSlotOnlyInWindow ("2026-10-19T07:59", null)""", () => DueSlot_WhenMondayEightWithTwelveHourCatchUp_ShouldReturnSlotOnlyInWindow("2026-10-19T07:59", null)),
            ("""DueSlot_WhenMondayEightWithTwelveHourCatchUp_ShouldReturnSlotOnlyInWindow ("2026-10-25T08:00", null)""", () => DueSlot_WhenMondayEightWithTwelveHourCatchUp_ShouldReturnSlotOnlyInWindow("2026-10-25T08:00", null)),
            ("CapacityAxes_WhenMixedAxes_ShouldKeepShortOrUnknownTrendInOrderWithoutIowait", CapacityAxes_WhenMixedAxes_ShouldKeepShortOrUnknownTrendInOrderWithoutIowait),
            ("PeriodText_WhenSentOnMonday_ShouldNameTheSevenDaysBefore", PeriodText_WhenSentOnMonday_ShouldNameTheSevenDaysBefore),
            ("DaysToFull_WhenFillFalls_ShouldBeNull", DaysToFull_WhenFillFalls_ShouldBeNull),
            ("NoBackup_WhenRecentBackup_ShouldLeaveItOut", NoBackup_WhenRecentBackup_ShouldLeaveItOut),
            ("Crc32_WhenIendChunk_ShouldMatchPngReference", Crc32_WhenIendChunk_ShouldMatchPngReference));

        void Refusal_WhenNestedColumnsOrBadThreshold_ShouldRefuse()
        {
            var nested = new ReportLayoutDto
            {
                Blocks =
                [
                    new ReportBlockDto
                    {
                        Id = "c", Kind = ReportBlockKind.TwoColumns, Left = new ReportBlockDto { Id = "c2", Kind = ReportBlockKind.TwoColumns }
                    }
                ]
            };
            var threshold = new ReportLayoutDto { Blocks = [new ReportBlockDto { Id = "s", Kind = ReportBlockKind.AboveThreshold, Threshold = 120 }] };

            Assert.Multiple(() =>
            {
                Assert.That(ReportMailRender.Refusal(nested), Does.Contain("Deux colonnes"));
                Assert.That(ReportMailRender.Refusal(threshold), Does.Contain("Seuil"));
                Assert.That(ReportMailRender.Refusal(ReportMailRender.DefaultLayout), Is.Null);
            });
        }

        void Render_WhenTextAndHtmlBlocks_ShouldReplaceKeywordsAndEscapeValues()
        {
            var layout = new ReportLayoutDto
            {
                Blocks =
                [
                    new ReportBlockDto { Id = "t", Kind = ReportBlockKind.Text, Text = "Paquets : {{paquets}} <b>" },
                    new ReportBlockDto { Id = "h", Kind = ReportBlockKind.Html, Text = "<p class=\"x\">{{recommandation}}</p>" }
                ]
            };

            var mail = ReportMailRender.Render(View(ai: "A < B"), layout, false, null, null);

            Assert.Multiple(() =>
            {
                Assert.That(mail.Html, Does.Contain("Paquets : 14 &lt;b&gt;"));
                Assert.That(mail.Html, Does.Contain("<p class=\"x\">A &lt; B</p>"));
            });
        }

        // ============================================================================ rendu
        void Render_WhenDefaultLayout_ShouldShowEachObjectWithLinksAndRings()
        {
            var mail = ReportMailRender.Render(View(), ReportMailRender.DefaultLayout, false, "https://wilco.example.com/", null);

            Assert.Multiple(() =>
            {
                Assert.That(mail.Subject, Is.EqualTo("Semaine du 12 au 19/10 : 1 sauvegarde en échec ou non lancée, 2 nœuds au-dessus de 80\u00A0%, 1 point critique, sauvegardes 78\u00A0%"));
                Assert.That(mail.Html, Does.Contain("Rapport de la semaine"));
                Assert.That(mail.Html, Does.Contain("Les plus gourmandes"));
                Assert.That(mail.Html, Does.Contain("href=\"https://wilco.example.com/datacenters/dc1/nodes/pve2\"").Or.Contain("https://wilco.example.com/datacenters/dc1"));
                Assert.That(mail.Html, Does.Not.Contain("text-decoration:underline"));
                // 4 rings + 2 per host above the threshold.
                Assert.That(mail.Images, Has.Count.EqualTo(8));
                Assert.That(mail.Html, Does.Contain("cid:anneau-1"));
                Assert.That(mail.Text, Does.Contain("Nœuds en ligne : 100 %"));
            });
        }

        void Filter_WhenOneDatacenterChosen_ShouldKeepItsPackagesRebootsAndLabo()
        {
            var data = Data() with
            {
                PackagesByDatacenter = new Dictionary<string, int> { ["dc1"] = 10, ["dc2"] = 4 },
                RebootByDatacenter = new Dictionary<string, IReadOnlyList<string>> { ["dc1"] = ["pve2"], ["dc2"] = [] },
                Labo = [new ReportLaboData("vm-build", "Julie", _Now.AddDays(2), "/lab/environments/e1", "dc1")]
            };

            var filtered = ReportMailRules.Filter(data, ["dc2"]);

            Assert.Multiple(() =>
            {
                Assert.That(filtered.Packages, Is.EqualTo(4));
                Assert.That(filtered.RebootNodes, Is.Empty);
                Assert.That(filtered.Labo, Is.Empty);
            });
        }

        void Evaluate_WhenProvided_ShouldComputeOnlineBackupsAndOperations()
        {
            var values = ReportKeywordRules.Evaluate(View(), [], 80).ToDictionary(v => v.Name);

            Assert.Multiple(() =>
            {
                Assert.That(values["en_ligne"].Text, Is.EqualTo("100 %"));
                Assert.That(values["en_ligne"].Detail, Does.Contain("3 sur 3").And.Contain("1 redémarré"));
                Assert.That(values["taux_sauvegardes"].Text, Is.EqualTo("78 %"));
                Assert.That(values["taux_sauvegardes"].Detail, Does.Contain("7 passages sur 9"));
                Assert.That(values["operations"].Detail, Does.Contain("4 personnes"));
                Assert.That(values["depassements"].Text, Is.EqualTo("2"));
                Assert.That(values["periode"].Text, Is.EqualTo("12 au 19/10"));
                Assert.That(values["nb_vm"].Number, Is.EqualTo(142));
            });
        }

        void Todo_WhenPbsGivesFullDate_ShouldUseItLikeHealth()
        {
            var data = Data() with
            {
                Storages =
                [
                    new ReportStorageData
                    {
                        PlaceId = "pbs1", PlaceName = "pbs-paris", Name = "backups", Kind = ReportStorageKind.Pbs, Used = 48, Total = 100, FullAt = _Now.AddDays(9)
                    }
                ],
                Packages = 0, RebootNodes = [], Labo = []
            };

            Assert.That(ReportMailRules.Todo(View(data)).Single().Text, Does.Contain("48 %").And.Contain("plein dans 9 jours"));
        }

        void Todo_WhenPbsFullDateIsAlreadyPast_ShouldNotCiteTheStorage()
        {
            var data = Data() with
            {
                Storages =
                [
                    new ReportStorageData
                    {
                        PlaceId = "pbs1", PlaceName = "pbs-paris", Name = "backups", Kind = ReportStorageKind.Pbs, Used = 48, Total = 100, FullAt = _Now.AddDays(-2)
                    }
                ],
                Packages = 0, RebootNodes = [], Labo = []
            };

            Assert.That(ReportMailRules.Todo(View(data)), Is.Empty, "date passée (usage stable ou en baisse) : stable, rien à faire");
        }

        void Prompt_WhenVmsInNoBackup_ShouldOfferAJobByToken()
        {
            var data = Data() with
            {
                NoBackup = [new ReportNoBackupData("dc1", "Paris", 103, "web", null, Covered: false)],
                BackupJobs = new Dictionary<string, string> { ["dc1"] = "Nocturne" }
            };

            var (prompt, tokens) = ReportAiRules.Prompt(View(data), 80);

            Assert.Multiple(() =>
            {
                Assert.That(prompt, Does.Contain("dont 1 qu'aucune sauvegarde programmée ne prend").And.Contain("[J1]").And.Not.Contain("Nocturne"));
                Assert.That(ReportAiRules.Restore("Ajoutez-la à [J1].", tokens), Is.EqualTo("Ajoutez-la à Nocturne."));
            });
        }

        void Evaluate_WhenTheUpdatesOfTheChosenDatacentersWereNotRead_ShouldSayUnknownRatherThanZero()
        {
            var data = Data() with { Packages = 10, PackagesByDatacenter = new Dictionary<string, int> { ["dc1"] = 10 } };

            var cobalt = ReportKeywordRules.Evaluate(View(ReportMailRules.Filter(data, ["dc2"])), [], 80).ToDictionary(v => v.Name);
            var paris = ReportKeywordRules.Evaluate(View(ReportMailRules.Filter(data, ["dc1"])), [], 80).ToDictionary(v => v.Name);
            var none = ReportKeywordRules.Evaluate(View(Data() with { Packages = 0 }), [], 80).ToDictionary(v => v.Name);

            Assert.Multiple(() =>
            {
                Assert.That((cobalt["paquets"].Text, cobalt["paquets"].Number), Is.EqualTo(("—", (double?)null)), "Cobalt non lu : pas « 0 paquet »");
                Assert.That(paris["paquets"].Text, Is.EqualTo("10"));
                Assert.That(none["paquets"].Text, Is.EqualTo("—"), "aucun datacenter lu");
            });
        }

        void Prompt_WhenFacts_ShouldCarryNoNameAndRestoreTokens()
        {
            var (prompt, tokens) = ReportAiRules.Prompt(View(), 80);

            Assert.Multiple(() =>
            {
                Assert.That(prompt, Does.Not.Contain("Paris").And.Not.Contain("pve2").And.Not.Contain("Ceph Paris"));
                Assert.That(prompt, Does.Contain("[S1]").And.Contain("[H1]"));
                Assert.That(ReportAiRules.Restore("Libérer [S1] puis redémarrer [N1].", tokens), Is.EqualTo("Libérer Ceph › Paris puis redémarrer pve2."));
                Assert.That(ReportAiRules.Restore("Voir [S9].", tokens), Is.Null);
                Assert.That(ReportAiRules.Restore(new string('a', 500), tokens), Is.Null);
            });
        }

        void Render_WhenCapacityBlock_ShouldListAxesWithMonthsToFull()
        {
            var layout = new ReportLayoutDto { Blocks = [new ReportBlockDto { Id = "c", Kind = ReportBlockKind.Capacity }] };
            var data = Data() with { Capacity = [CapacityOf("dc1")] };

            var mail = ReportMailRender.Render(View(data), layout, false, null, null);

            Assert.Multiple(() =>
            {
                Assert.That(mail.Text, Does.Contain("RAM").And.Contain("~4 mois"));
                Assert.That(mail.Text, Does.Contain("CPU").And.Contain("tendance inconnue"));
                Assert.That(mail.Text, Does.Not.Contain("Stockage"));
            });
        }

        void Fill_WhenSeveralStorages_ShouldWeighByCapacityLikeDatacenterPage()
        {
            var data = Data() with
            {
                Storages =
                [
                    new ReportStorageData { PlaceId = "dc1", PlaceName = "Paris", Name = "ceph", Kind = ReportStorageKind.Ceph, Used = 60, Total = 100 },
                    new ReportStorageData { PlaceId = "dc1", PlaceName = "Paris", Name = "local", Kind = ReportStorageKind.Proxmox, Used = 30, Total = 200 }
                ]
            };

            Assert.That(ReportMailRules.Fill(data, new HashSet<ReportStorageKind> { ReportStorageKind.Ceph, ReportStorageKind.Proxmox }), Is.EqualTo(0.3).Within(0.0001));
        }

        void Png_WhenQuarterArc_ShouldColorTopRightAndLeaveCornersTransparent()
        {
            var pixels = Decode(RingImage.Png(68, 0.25, "#BF551C", "", 7, 11), 136);

            Assert.Multiple(() =>
            {
                // Corner: transparent; top of the circle (start of the arc): blue; bottom: grey track.
                Assert.That(pixels(0, 0).A, Is.Zero);
                Assert.That(pixels(68, 9), Is.EqualTo((0xBF, 0x55, 0x1C, 255)));
                Assert.That(pixels(68, 126), Is.EqualTo((0xE3, 0xE7, 0xED, 255)));
            });
        }

        void Created_WhenRamPeakOfOneDatacenter_ShouldTakeAggregatedPeak()
        {
            var keyword = new ReportKeywordDto { Name = "ram_paris_pic", Measure = ReportMeasure.Ram, Where = "dc1", Calc = ReportCalc.Peak };

            var value = ReportKeywordRules.Created(View(), keyword);

            Assert.Multiple(() =>
            {
                // Peak common to both Paris nodes at the same point: (0.6 + 0.7) × 16 GB out of 32 GB.
                Assert.That(value.Text, Is.EqualTo("65 %"));
                Assert.That(value.Description, Does.Contain("Paris").And.Contain("pic").And.Contain("semaine"));
            });
        }

        void Filter_WhenOneDatacenterChosen_ShouldKeepItAndAllPbs()
        {
            var data = ReportMailRules.Filter(Data(), ["dc2"]);

            Assert.Multiple(() =>
            {
                Assert.That(data.Nodes.Select(n => n.Name), Is.EqualTo(new[] { "cob-pve1" }));
                Assert.That(data.Storages.Select(s => s.Name), Is.EqualTo(new[] { "backups" }));
                Assert.That(data.Findings, Is.Empty);
            });
        }

        void AboveThreshold_WhenPeaksPassThreshold_ShouldListHostsHighestFirst()
        {
            var hosts = ReportMailRules.AboveThreshold(View(), 80);

            Assert.Multiple(() =>
            {
                Assert.That(hosts.Select(h => h.Node.Name), Is.EqualTo(new[] { "pve2", "cob-pve1" }));
                Assert.That(hosts[0].CpuPeak, Is.EqualTo(0.92));
                Assert.That(ReportMailRules.When(hosts[0], TimeZoneInfo.Utc), Does.EndWith("h"));
            });
        }

        void DaysAbove_WhenTheWindowTouchesEightDates_ShouldNeverSayMoreThanSeven()
        {
            var now = new DateTimeOffset(2026, 10, 19, 6, 0, 0, TimeSpan.Zero);
            // One sample every 6 h over 7 days: 8 calendar dates (the 12th at 06:00 to the 19th at 06:00).
            var times = Enumerable.Range(0, 29).Select(i => now.AddDays(-7).AddHours(6 * i).ToUnixTimeSeconds()).ToList();

            Assert.Multiple(() =>
            {
                Assert.That(ReportMailRules.DaysAbove(times, now), Is.EqualTo(7));
                Assert.That(ReportMailRules.DaysAbove([now.AddHours(-1).ToUnixTimeSeconds(), now.AddHours(-20).ToUnixTimeSeconds()], now), Is.EqualTo(1),
                    "deux pics dans les dernières 24 h : un jour");
            });
        }

        void Todo_WhenStorageFillsAndPackagesWait_ShouldListUrgentFirst()
        {
            var todo = ReportMailRules.Todo(View());

            Assert.Multiple(() =>
            {
                Assert.That(todo[0].Text, Does.StartWith("Ceph › Paris à 86 % : plein dans"));
                Assert.That(todo.Select(t => t.Text), Has.Some.EqualTo("14 paquets en attente au total ; redémarrage nécessaire : pve2"));
                Assert.That(todo.Select(t => t.Text), Has.Some.EqualTo("Labo : vm-build expire cette semaine"));
            });
        }

        void Render_WhenShortVersion_ShouldKeepTitleRingsRecommendationButton()
        {
            var mail = ReportMailRender.Render(View(), ReportMailRender.DefaultLayout, true, "https://wilco", null);

            Assert.Multiple(() =>
            {
                Assert.That(mail.Html, Does.Contain("Recommandation de la semaine"));
                Assert.That(mail.Html, Does.Not.Contain("Les plus gourmandes"));
                Assert.That(mail.Images, Has.Count.EqualTo(4));
            });
        }

        // ============================================================================ anneau en PNG
        void Png_WhenRingDrawn_ShouldBeValidPngAtDoubleSize()
        {
            var png = RingImage.Png(68, 0.98, "#40CF91", "98 %", 7, 11);

            Assert.Multiple(() =>
            {
                Assert.That(png.Take(8), Is.EqualTo(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }));
                Assert.That(ReadInt(png, 16), Is.EqualTo(136));
                Assert.That(ReadInt(png, 20), Is.EqualTo(136));
            });
        }

        void Render_WhenPreviousFigures_ShouldShowChanges()
        {
            var layout = new ReportLayoutDto { Blocks = [new ReportBlockDto { Id = "c", Kind = ReportBlockKind.Changes }] };

            var mail = ReportMailRender.Render(View(), layout, false, null, new Dictionary<string, double> { ["nb_vm"] = 139, ["operations"] = 142 });

            Assert.Multiple(() =>
            {
                Assert.That(mail.Text, Does.Contain("VM : 142 (+3)"));
                Assert.That(mail.Text, Does.Contain("Opérations : 142 (stable)"));
            });
        }

        void Hungry_WhenByDatacenter_ShouldKeepTopByRamPerDatacenter()
        {
            var groups = ReportMailRules.Hungry(View(), new ReportBlockDto { Kind = ReportBlockKind.Hungry, Count = 2 });

            Assert.Multiple(() =>
            {
                Assert.That(groups.Select(g => g.Datacenter?.Name), Is.EqualTo(new[] { "Paris", "Cobalt" }));
                Assert.That(groups[0].Guests.Select(g => g.Guest.Name), Is.EqualTo(new[] { "sql-paris", "gitlab" }));
            });
        }

        void Recommendation_WhenAiAnswered_ShouldPreferIt_ElseRule()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ReportMailRules.Recommendation(View(ai: "Faire de la place.")).Text, Is.EqualTo("Faire de la place."));
                Assert.That(ReportMailRules.Recommendation(View()).Text, Does.StartWith("À prévoir cette semaine : Ceph › Paris"));
            });
        }

        void OnItsPage_ShouldNameTheSendSettingsOfTheCatalog() =>
            Assert.That(RapportMailSettings.OnItsPage, Is.EquivalentTo(new[]
            {
                RapportMailSettings.Enabled.Key, RapportMailSettings.Day.Key, RapportMailSettings.Hour.Key, RapportMailSettings.Recipients.Key,
                RapportMailSettings.Datacenters.Key, RapportMailSettings.Short.Key
            }));

        void DaysToFull_WhenFillRises_ShouldProjectSlope()
        {
            // 0.5 then +0.1 per day: full 5 days after the last point.
            IReadOnlyList<ReportSample> samples = [.. Enumerable.Range(0, 3).Select(d => new ReportSample(d * 86400L, 0.3 + d * 0.1, 0))];

            Assert.That(ReportMailRules.DaysToFull(samples), Is.EqualTo(5).Within(0.001));
        }

        void Replace_WhenKnownAndUnknownKeywords_ShouldReplaceKnownOnly()
        {
            var values = new Dictionary<string, string> { ["cpu"] = "<28 %>" };

            Assert.That(ReportKeywordRules.Replace("CPU {{ cpu }}, {{inconnu}}", values, v => v.Replace("<", "&lt;", StringComparison.Ordinal)),
                Is.EqualTo("CPU &lt;28 %>, {{inconnu}}"));
        }

        void Filter_WhenOneDatacenterChosen_ShouldFilterCapacity()
        {
            var data = Data() with { Capacity = [CapacityOf("dc1"), CapacityOf("dc2")] };

            Assert.That(ReportMailRules.Filter(data, ["dc2"]).Capacity.Select(c => c.DatacenterId), Is.EqualTo(new[] { "dc2" }));
        }

        void Backups_WhenWeekRuns_ShouldCountByOutcomeWithinPeriod()
        {
            var stats = ReportMailRules.Backups(Data(), ReportPeriod.Week, _Now);

            Assert.That(stats, Is.EqualTo(new ReportBackupStats(7, 1, 0, 1)));
        }

        void NoBackup_WhenVmIsThePbsItself_ShouldLeaveItOut()
        {
            var data = Data() with { NoBackup = [new ReportNoBackupData("dc1", "Paris", 900, "PBS-Paris", null), new ReportNoBackupData("dc1", "Paris", 103, "web", null)] };

            Assert.That(ReportMailRules.NoBackup(View(data)).Select(n => n.Name), Is.EqualTo(new[] { "web" }));
        }

        void Todo_WhenPbsHasPackages_ShouldListThem()
        {
            var data = Data() with { PbsUpdates = [new ReportPbsUpdatesData("pbs1", "pbs-paris", 57), new ReportPbsUpdatesData("pbs2", "pbs-lyon", 0)] };

            Assert.That(ReportMailRules.Todo(View(data)).Select(t => t.Text), Has.Some.EqualTo("pbs-paris : 57 paquets en attente").And.None.Contains("pbs-lyon"));
        }

        void When_WhenAboveSeveralDays_ShouldCountDays()
        {
            var host = new ReportHostPeak(Node("pve9", "dc1", 0.9, 0.5), 0.9, 0.5, _Now, 3);

            Assert.That(ReportMailRules.When(host, TimeZoneInfo.Utc), Does.Contain("3 jours sur 7"));
        }

        // ============================================================================ keywords
        void Refusal_WhenKeywordName_ShouldCheckFormatAndUniqueness(string name, string? refusal)
        {
            var result = ReportKeywordRules.Refusal(new ReportKeywordDto { Name = name }, ["doublon"]);

            Assert.That(result, refusal is null ? Is.Null : Does.Contain(refusal));
        }

        void Created_WhenCephDaysToFull_ShouldGiveDays()
        {
            var keyword = new ReportKeywordDto { Name = "ceph_plein", Measure = ReportMeasure.Ceph, Calc = ReportCalc.DaysToFull, Period = ReportPeriod.Month };

            Assert.That(ReportKeywordRules.Created(View(), keyword).Text, Does.EndWith(" j"));
        }

        void Render_WhenBackupChips_ShouldNotLeaveTrailingCommaInText()
        {
            var mail = ReportMailRender.Render(View(), ReportMailRender.DefaultLayout, false, null, null);

            Assert.That(mail.Text.Split('\n'), Has.None.EndsWith(","));
        }

        void Render_WhenHungryVms_ShouldWriteAverageThenPeakOnTotal()
        {
            var mail = ReportMailRender.Render(View(), ReportMailRender.DefaultLayout, false, null, null);

            Assert.That(mail.Text, Does.Contain("- sql-paris : CPU 10 % (pic 50 %), RAM 13 Go (pic 14 sur 16)"));
        }

        void Render_WhenNoPublicAddress_ShouldWriteNoLink()
        {
            var mail = ReportMailRender.Render(View(), ReportMailRender.DefaultLayout, false, null, null);

            Assert.That(mail.Html, Does.Not.Contain("<a "));
        }

        // ============================================================================ time slot, AI
        void DueSlot_WhenMondayEightWithTwelveHourCatchUp_ShouldReturnSlotOnlyInWindow(string now, string? expected)
        {
            var slot = ReportMailRules.DueSlot(DateTime.Parse(now, System.Globalization.CultureInfo.InvariantCulture), DayOfWeek.Monday, 8, TimeSpan.FromHours(12));

            Assert.That(slot is { } s ? ReportMailRules.SlotKey(s) : null, Is.EqualTo(expected));
        }

        void CapacityAxes_WhenMixedAxes_ShouldKeepShortOrUnknownTrendInOrderWithoutIowait() =>
            Assert.That(ReportMailRules.CapacityAxes(CapacityOf("dc1")).Select(a => a.Axis), Is.EqualTo(new[] { LoadAxis.Cpu, LoadAxis.Ram }));

        void PeriodText_WhenSentOnMonday_ShouldNameTheSevenDaysBefore() =>
            Assert.That(ReportMailRules.PeriodText(_Now, TimeZoneInfo.Utc), Is.EqualTo("12 au 19/10"));

        void DaysToFull_WhenFillFalls_ShouldBeNull() =>
            Assert.That(ReportMailRules.DaysToFull([new ReportSample(0, 0.5, 0), new ReportSample(86400, 0.4, 0)]), Is.Null);

        void NoBackup_WhenRecentBackup_ShouldLeaveItOut() =>
            Assert.That(ReportMailRules.NoBackup(View()).Select(n => n.Name), Is.EqualTo(new[] { "web" }));

        void Crc32_WhenIendChunk_ShouldMatchPngReference() =>
            Assert.That(RingImage.Crc32("IEND"u8.ToArray()), Is.EqualTo(0xAE426082u));
    }

    private static int ReadInt(byte[] data, int offset) => (data[offset] << 24) | (data[offset + 1] << 16) | (data[offset + 2] << 8) | data[offset + 3];

    /// <summary>RGBA pixels of a PNG produced by <see cref="RingImage" /> (a single IDAT, rows without filter).</summary>
    private static Func<int, int, (int R, int G, int B, int A)> Decode(byte[] png, int size)
    {
        var offset = 8;
        byte[]? idat = null;
        while (offset < png.Length)
        {
            var length = ReadInt(png, offset);
            var type = System.Text.Encoding.ASCII.GetString(png, offset + 4, 4);
            if (type == "IDAT")
                idat = png[(offset + 8)..(offset + 8 + length)];
            offset += 12 + length;
        }

        using var input = new ZLibStream(new MemoryStream(idat!), CompressionMode.Decompress);
        using var output = new MemoryStream();
        input.CopyTo(output);
        var raw = output.ToArray();
        return (x, y) =>
        {
            var i = y * (size * 4 + 1) + 1 + x * 4;
            return (raw[i], raw[i + 1], raw[i + 2], raw[i + 3]);
        };
    }
}
