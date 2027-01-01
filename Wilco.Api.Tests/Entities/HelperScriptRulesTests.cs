using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Helper-Scripts: reading of the catalog, suggested values, search, argument of "helper-lxc" and its version.</summary>
[TestFixture]
[SetCulture("fr-FR")]
public sealed class HelperScriptRulesTests
{
    /// <summary>Page in the community-scripts PocketBase format: an LXC, a VM, a removed LXC, an old format and a booby-trapped file name.</summary>
    private const string Page = """
        {
          "page": 1, "perPage": 200, "totalItems": 5, "totalPages": 3,
          "items": [
            { "slug": "uptimekuma", "name": "Uptime Kuma", "description": "Uptime Kuma is a self-hosted monitoring tool for websites and services. It sends notifications.",
              "is_deleted": false, "is_disabled": false, "is_dev": false, "script_updated": "2026-10-18 00:00:00.000Z", "type": "nm9bra8mzye2scg",
              "expand": { "type": { "type": "lxc" }, "categories": [ { "id": "scriptcat00009", "name": "Monitoring & Analytics" } ] },
              "install_methods": [ { "type": "default", "script": null, "resources": { "cpu": 1, "ram": 1024, "hdd": 4, "os": "Debian", "version": "13" } } ] },
            { "slug": "haos-vm", "name": "Home Assistant OS", "expand": { "type": { "type": "vm" } },
              "install_methods": [ { "type": "default", "resources": { "cpu": 2, "ram": 4096, "hdd": 32 } } ] },
            { "slug": "oldtool", "name": "Old", "is_deleted": true, "expand": { "type": { "type": "lxc" } }, "install_methods": [] },
            { "slug": "grafana", "name": "Grafana", "type": "ct", "description": "Dashboards.",
              "install_methods": [ { "type": "default", "script": "ct/grafana.sh", "resources": { "cpu": 1, "ram": 512, "hdd": 2 } } ] },
            { "slug": "evil; reboot", "name": "Evil", "expand": { "type": { "type": "lxc" } }, "install_methods": [ { "type": "default" } ] }
          ]
        }
        """;

    private static HelperScriptLaunch Launch(string script = "uptimekuma", string hostname = "uptime-kuma", string storage = "ceph-vm", string address = "172.21.9.221/24") =>
        new(script, 1009221, hostname, 1, 1024, 4, storage, "local", "vmbr0", address, "172.21.9.1", 30);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("NodeScript_ShouldRunTheHelperScriptFromItsFixedAddressWithoutQuestion", NodeScript_ShouldRunTheHelperScriptFromItsFixedAddressWithoutQuestion),
            ("ParsePage_ShouldKeepOnlyUsableContainerScriptsWithTheirDefaults", ParsePage_ShouldKeepOnlyUsableContainerScriptsWithTheirDefaults),
            ("Argument_WhenAValueWouldBeRefusedByTheNodeScript_ShouldSendNothing", Argument_WhenAValueWouldBeRefusedByTheNodeScript_ShouldSendNothing),
            ("Defaults_ShouldFollowTheNewLxcRules", Defaults_ShouldFollowTheNewLxcRules),
            ("""Search_ShouldMatchEveryWordInNameFileUsageOrCategory ("monitoring", 2)""", () => Search_ShouldMatchEveryWordInNameFileUsageOrCategory("monitoring", 2)),
            ("""Search_ShouldMatchEveryWordInNameFileUsageOrCategory ("MONITORING tool", 1)""", () => Search_ShouldMatchEveryWordInNameFileUsageOrCategory("MONITORING tool", 1)),
            ("""Search_ShouldMatchEveryWordInNameFileUsageOrCategory ("", 3)""", () => Search_ShouldMatchEveryWordInNameFileUsageOrCategory("", 3)),
            ("""Search_ShouldMatchEveryWordInNameFileUsageOrCategory ("introuvable", 0)""", () => Search_ShouldMatchEveryWordInNameFileUsageOrCategory("introuvable", 0)),
            ("""Search_ShouldMatchEveryWordInNameFileUsageOrCategory ("supervision", 2)""", () => Search_ShouldMatchEveryWordInNameFileUsageOrCategory("supervision", 2)),
            ("PageUrl_ShouldAskThePageAndTheExpandedTypeAndCategories", PageUrl_ShouldAskThePageAndTheExpandedTypeAndCategories),
            ("""Category_ShouldGiveAShortFrenchLabelWithoutEllipsis (new[] { "Monitoring & Analytics" }, "supervision")""", () => Category_ShouldGiveAShortFrenchLabelWithoutEllipsis(new[] { "Monitoring & Analytics" }, "supervision")),
            ("""Category_ShouldGiveAShortFrenchLabelWithoutEllipsis (new[] { "Network & Firewall" }, "réseau")""", () => Category_ShouldGiveAShortFrenchLabelWithoutEllipsis(new[] { "Network & Firewall" }, "réseau")),
            ("""Category_ShouldGiveAShortFrenchLabelWithoutEllipsis (new[] { "databases" }, "base de données")""", () => Category_ShouldGiveAShortFrenchLabelWithoutEllipsis(new[] { "databases" }, "base de données")),
            ("""Category_ShouldGiveAShortFrenchLabelWithoutEllipsis (new[] { "Inconnue", "Adblock  &  DNS" }, "DNS")""", () => Category_ShouldGiveAShortFrenchLabelWithoutEllipsis(new[] { "Inconnue", "Adblock  &  DNS" }, "DNS")),
            ("""Category_ShouldGiveAShortFrenchLabelWithoutEllipsis (new string[0], "divers")""", () => Category_ShouldGiveAShortFrenchLabelWithoutEllipsis(Array.Empty<string>(), "divers")),
            ("""MemoryText_ShouldBeWrittenTheSameOnTheCardAndInTheWindow (512, "512 Mo")""", () => MemoryText_ShouldBeWrittenTheSameOnTheCardAndInTheWindow(512, "512 Mo")),
            ("""MemoryText_ShouldBeWrittenTheSameOnTheCardAndInTheWindow (1024, "1 Go")""", () => MemoryText_ShouldBeWrittenTheSameOnTheCardAndInTheWindow(1024, "1 Go")),
            ("""MemoryText_ShouldBeWrittenTheSameOnTheCardAndInTheWindow (1536, "1,5 Go")""", () => MemoryText_ShouldBeWrittenTheSameOnTheCardAndInTheWindow(1536, "1,5 Go")),
            ("NextRun_ShouldBeTonightAtTheSetHourOrTomorrowOnceItPassed", NextRun_ShouldBeTonightAtTheSetHourOrTomorrowOnceItPassed),
            ("ResourcesText_ShouldShowMegabytesUnderOneGigabyte", ResourcesText_ShouldShowMegabytesUnderOneGigabyte),
            ("Merge_ShouldKeepOneScriptPerFileSortedByName", Merge_ShouldKeepOneScriptPerFileSortedByName),
            ("""ParsePage_WhenTheAnswerIsNotACatalog_ShouldGiveNothing ("")""", () => ParsePage_WhenTheAnswerIsNotACatalog_ShouldGiveNothing("")),
            ("""ParsePage_WhenTheAnswerIsNotACatalog_ShouldGiveNothing ("pas du json")""", () => ParsePage_WhenTheAnswerIsNotACatalog_ShouldGiveNothing("pas du json")),
            ("""ParsePage_WhenTheAnswerIsNotACatalog_ShouldGiveNothing ("{\"message\":\"rate limited\"}")""", () => ParsePage_WhenTheAnswerIsNotACatalog_ShouldGiveNothing("{\"message\":\"rate limited\"}")),
            ("ParsePage_WhenTheFakeProxmoxWrapsItInData_ShouldReadIt", ParsePage_WhenTheFakeProxmoxWrapsItInData_ShouldReadIt),
            ("""Hostname_ShouldBeAValidContainerName ("Uptime Kuma", "uptime-kuma")""", () => Hostname_ShouldBeAValidContainerName("Uptime Kuma", "uptime-kuma")),
            ("""Hostname_ShouldBeAValidContainerName ("2FAuth", "2fauth")""", () => Hostname_ShouldBeAValidContainerName("2FAuth", "2fauth")),
            ("""Hostname_ShouldBeAValidContainerName ("Home Assistant (Core)", "home-assistant-core")""", () => Hostname_ShouldBeAValidContainerName("Home Assistant (Core)", "home-assistant-core")),
            ("""Hostname_ShouldBeAValidContainerName ("***", "kuma")""", () => Hostname_ShouldBeAValidContainerName("***", "kuma")),
            ("Argument_WithCheckedValues_ShouldJoinThemForTheNodeScript", Argument_WithCheckedValues_ShouldJoinThemForTheNodeScript),
            ("Argument_WhenTheDurationIsBeyondTheScriptBound_ShouldSendNothing", Argument_WhenTheDurationIsBeyondTheScriptBound_ShouldSendNothing),
            ("""Version_ShouldReadTheShortShaOfTheScriptRun ("script-sha=3f2a9c1e7b44\n  Created LXC Container 270", "3f2a9c1e7b44")""", () => Version_ShouldReadTheShortShaOfTheScriptRun("script-sha=3f2a9c1e7b44\n  Created LXC Container 270", "3f2a9c1e7b44")),
            ("""Version_ShouldReadTheShortShaOfTheScriptRun ("bruit\nscript-sha=ABCDEF012345", null)""", () => Version_ShouldReadTheShortShaOfTheScriptRun("bruit\nscript-sha=ABCDEF012345", null)),
            ("""Version_ShouldReadTheShortShaOfTheScriptRun ("aucune version", null)""", () => Version_ShouldReadTheShortShaOfTheScriptRun("aucune version", null)));

        void NodeScript_ShouldRunTheHelperScriptFromItsFixedAddressWithoutQuestion()
        {
            var script = NodeSshRules.NodeScript();

            Assert.Multiple(() =>
            {
                Assert.That(NodeSshRules.MinVersion(NodeSshCommand.HelperScript), Is.EqualTo(NodeScriptVersion.Parse("1.0.0-beta.5")),
                    "un script plus ancien dit un conteneur créé sans l'avoir vérifié");
                Assert.That(NodeSshRules.Modifies(NodeSshCommand.HelperScript), Is.True, "armement et audit");
                Assert.That(NodeSshRules.Wire(NodeSshCommand.HelperScript, "a"), Is.EqualTo("helper-lxc a"));
                Assert.That(script, Does.Contain("  helper-lxc) helper_arg"));
                Assert.That(script, Does.Contain($"\"{HelperScriptRules.ScriptBase}$app.sh\""), "adresse fixée dans le script, jamais envoyée");
                Assert.That(script, Does.Contain("--setenv=mode=generated").And.Contain("--setenv=PHS_SILENT=1").And.Contain("--setenv=var_ctid=\"$ctid\"").And.Contain("--setenv=CONTAINER_STORAGE=\"$store\""),
                    "sans question : mode et valeurs en variables");
                Assert.That(script, Does.Contain("echo \"script-sha="), "version notée");
                Assert.That(script, Does.Contain("RuntimeMaxSec=\"${minutes}min\""));
                Assert.That(script, Does.Not.Contain("@HELPERBASE@").And.Not.Contain("@MAXMINUTES@"));
            });
        }

        void ParsePage_ShouldKeepOnlyUsableContainerScriptsWithTheirDefaults()
        {
            var page = HelperScriptRules.ParsePage(Page);

            Assert.Multiple(() =>
            {
                Assert.That(page.TotalPages, Is.EqualTo(3));
                Assert.That(page.Scripts.Select(s => s.Script), Is.EqualTo(new[] { "uptimekuma", "grafana" }), "ni VM, ni retiré, ni nom de fichier piégé");
                var kuma = page.Scripts[0];
                Assert.That((kuma.Name, kuma.Cores, kuma.MemoryMb, kuma.DiskGb), Is.EqualTo(("Uptime Kuma", 1, 1024, 4)));
                Assert.That(kuma.Usage, Is.EqualTo("Uptime Kuma is a self-hosted monitoring tool for websites"), "première phrase, coupée sur un mot");
                Assert.That((kuma.Os, kuma.Updated), Is.EqualTo(("Debian 13", "2026-10-18")));
                Assert.That(page.Scripts[1].MemoryMb, Is.EqualTo(512), "ancien format : type « ct », fichier ct/grafana.sh");
                Assert.That(kuma.Category, Is.EqualTo("supervision"), "catégorie développée, en français");
                Assert.That(page.Scripts[1].Category, Is.EqualTo("divers"), "sans catégorie");
            });
        }

        void Argument_WhenAValueWouldBeRefusedByTheNodeScript_ShouldSendNothing()
        {
            var fautes = new List<string>();
            foreach (var (script, hostname, storage, address) in Argument_WhenAValueWouldBeRefusedByTheNodeScript_ShouldSendNothingCases)
            {
                try { Check(script, hostname, storage, address); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({script}, {hostname}, {storage}, {address}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(string script, string hostname, string storage, string address)
            {
                Assert.That(HelperScriptRules.Argument(Launch(script, hostname, storage, address)), Is.Null);
            }
        }

        void Defaults_ShouldFollowTheNewLxcRules()
        {
            Assert.Multiple(() =>
            {
                Assert.That(HelperScriptRules.Defaults(new HelperScriptDto { Cores = 1, MemoryMb = 1024, DiskGb = 4 }), Is.EqualTo((1, 1024, 4)));
                Assert.That(HelperScriptRules.Defaults(new HelperScriptDto { Cores = 0, MemoryMb = 768, DiskGb = 1 }), Is.EqualTo((1, 1024, 2)),
                    "RAM par 512 Mo au-dessus, disque d'au moins 2 Go");
                Assert.That(HelperScriptRules.Defaults(new HelperScriptDto { Cores = 2, MemoryMb = 256, DiskGb = 6 }), Is.EqualTo((2, 512, 6)));
            });
        }

        void Search_ShouldMatchEveryWordInNameFileUsageOrCategory(string query, int expected)
        {
            IReadOnlyList<HelperScriptDto> scripts =
            [
                new() { Script = "uptimekuma", Name = "Uptime Kuma", Usage = "monitoring tool", Category = "supervision" },
                new() { Script = "zabbix", Name = "Zabbix", Usage = "enterprise monitoring", Category = "supervision" },
                new() { Script = "grafana", Name = "Grafana", Usage = "dashboards" }
            ];

            Assert.That(HelperScriptRules.Search(scripts, query), Has.Count.EqualTo(expected));
        }

        void PageUrl_ShouldAskThePageAndTheExpandedTypeAndCategories()
        {
            Assert.Multiple(() =>
            {
                Assert.That(HelperScriptRules.PageUrl("https://db.example/records", 2), Is.EqualTo("https://db.example/records?page=2&perPage=200&expand=type,categories"));
                Assert.That(HelperScriptRules.PageUrl("https://db.example/records?filter=x", 1),
                    Is.EqualTo("https://db.example/records?filter=x&page=1&perPage=200&expand=type,categories"));
            });
        }

        void Category_ShouldGiveAShortFrenchLabelWithoutEllipsis(string[] names, string expected)
        {
            var label = HelperScriptRules.Category(names);

            Assert.Multiple(() =>
            {
                Assert.That(label, Is.EqualTo(expected));
                Assert.That(label, Does.Not.Contain("…").And.Not.Contain("..."));
            });
        }

        void MemoryText_ShouldBeWrittenTheSameOnTheCardAndInTheWindow(int memoryMb, string expected)
        {
            var (_, defaultMemory, _) = HelperScriptRules.Defaults(new HelperScriptDto { MemoryMb = memoryMb });

            Assert.Multiple(() =>
            {
                Assert.That(NewLxcRules.MemoryText(defaultMemory), Is.EqualTo(expected), "fenêtre");
                Assert.That(HelperScriptRules.ResourcesText(1, memoryMb, 2), Does.Contain(expected), "carte");
            });
        }

        void NextRun_ShouldBeTonightAtTheSetHourOrTomorrowOnceItPassed()
        {
            var zone = TimeZoneInfo.Utc;

            Assert.Multiple(() =>
            {
                Assert.That(HelperScriptRules.NextRun(new DateTimeOffset(2026, 10, 20, 1, 0, 0, TimeSpan.Zero), 3, zone), Is.EqualTo(new DateTimeOffset(2026, 10, 20, 3, 0, 0, TimeSpan.Zero)));
                Assert.That(HelperScriptRules.NextRun(new DateTimeOffset(2026, 10, 20, 3, 0, 0, TimeSpan.Zero), 3, zone), Is.EqualTo(new DateTimeOffset(2026, 10, 21, 3, 0, 0, TimeSpan.Zero)));
            });
        }

        void ResourcesText_ShouldShowMegabytesUnderOneGigabyte()
        {
            Assert.Multiple(() =>
            {
                Assert.That(HelperScriptRules.ResourcesText(1, 512, 2), Is.EqualTo("1 vCPU · 512 Mo · 2 Go"));
                Assert.That(HelperScriptRules.ResourcesText(2, 1536, 6), Is.EqualTo("2 vCPU · 1,5 Go · 6 Go"));
            });
        }

        void Merge_ShouldKeepOneScriptPerFileSortedByName()
        {
            var a = new HelperScriptDto { Script = "zabbix", Name = "Zabbix" };
            var b = new HelperScriptDto { Script = "beszel", Name = "Beszel" };

            Assert.That(HelperScriptRules.Merge([a, b, a]).Select(s => s.Script), Is.EqualTo(new[] { "beszel", "zabbix" }));
        }

        void ParsePage_WhenTheAnswerIsNotACatalog_ShouldGiveNothing(string json) =>
            Assert.That(HelperScriptRules.ParsePage(json).Scripts, Is.Empty);

        void ParsePage_WhenTheFakeProxmoxWrapsItInData_ShouldReadIt() =>
            Assert.That(HelperScriptRules.ParsePage("{\"data\":" + Page + "}").Scripts, Has.Count.EqualTo(2));

        void Hostname_ShouldBeAValidContainerName(string name, string expected) =>
            Assert.That(HelperScriptRules.Hostname(new HelperScriptDto { Name = name, Script = "kuma" }), Is.EqualTo(expected));

        void Argument_WithCheckedValues_ShouldJoinThemForTheNodeScript() =>
            Assert.That(HelperScriptRules.Argument(Launch()), Is.EqualTo("uptimekuma:1009221:uptime-kuma:1:1024:4:ceph-vm:local:vmbr0:172.21.9.221/24:172.21.9.1:30"));

        void Argument_WhenTheDurationIsBeyondTheScriptBound_ShouldSendNothing() =>
            Assert.That(HelperScriptRules.Argument(Launch() with { MaxMinutes = HelperScriptRules.MaxMinutesLimit + 1 }), Is.Null);

        void Version_ShouldReadTheShortShaOfTheScriptRun(string output, string? expected) =>
            Assert.That(HelperScriptRules.Version(output), Is.EqualTo(expected));
    }

    private static readonly (string script, string hostname, string storage, string address)[] Argument_WhenAValueWouldBeRefusedByTheNodeScript_ShouldSendNothingCases =
    [
        ("uptimekuma; reboot", "uptime-kuma", "ceph-vm", "172.21.9.221/24"),
        ("uptimekuma", "uptime kuma", "ceph-vm", "172.21.9.221/24"),
        ("uptimekuma", "$(reboot)", "ceph-vm", "172.21.9.221/24"),
        ("uptimekuma", "uptime-kuma", "ceph:vm", "172.21.9.221/24"),
        ("uptimekuma", "uptime-kuma", "ceph-vm", "172.21.9.300/24"),
        ("uptimekuma", "uptime-kuma", "ceph-vm", "172.21.9.221/40"),
        ("uptimekuma", "uptime-kuma", "ceph-vm", "dhcp"),
        ("../etc/passwd", "uptime-kuma", "ceph-vm", "172.21.9.221/24"),
    ];
}
