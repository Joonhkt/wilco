using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class LaboMcpRulesTests
{
    private static readonly LaboModelDto[] _Models = [new() { Id = 4, Name = "Combo client / serveur", Vms = [new(), new()] }];

    private static readonly LaboTemplateDto[] _Templates =
    [
        new() { VmId = 9002, Name = "tpl-debian", OsType = "l26" },
        new() { VmId = 9003, Name = "tpl-win", OsType = "win11" },
        new() { VmId = 9004, Name = "tpl-gone", Present = false }
    ];

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("NameDaysAndPower_WhenLikeTheScreen_ShouldLowercaseTellTheRealBoundAndSayAlreadyRunning", NameDaysAndPower_WhenLikeTheScreen_ShouldLowercaseTellTheRealBoundAndSayAlreadyRunning),
            ("Catalog_WhenModelsAndTemplates_ShouldListBothWithSizesAndQuota", Catalog_WhenModelsAndTemplates_ShouldListBothWithSizesAndQuota),
            ("View_WhenEnvironmentReady_ShouldListVmsWithOsAndCommand", View_WhenEnvironmentReady_ShouldListVmsWithOsAndCommand),
            ("FindAndIsMine_WhenIdOrName_ShouldFindMineOnly", FindAndIsMine_WhenIdOrName_ShouldFindMineOnly),
            ("Days_WhenNotRequested_ShouldTakeTheLabLifetimeCappedByTheQuota", Days_WhenNotRequested_ShouldTakeTheLabLifetimeCappedByTheQuota),
            ("Connect_WhenLinuxWindowsOrNoAddress_ShouldGiveSshRdpOrNothing", Connect_WhenLinuxWindowsOrNoAddress_ShouldGiveSshRdpOrNothing),
            ("Catalog_WhenTheLabLifetimeIsShorterThanTheProfile_ShouldGiveItAsTheMaximum", Catalog_WhenTheLabLifetimeIsShorterThanTheProfile_ShouldGiveItAsTheMaximum),
            ("Choose_WhenModelName_ShouldPickTheModelIgnoringCase", Choose_WhenModelName_ShouldPickTheModelIgnoringCase),
            ("""Choose_WhenTemplateNameOrVmId_ShouldPickOneVmFromTheTemplate ("tpl-debian")""", () => Choose_WhenTemplateNameOrVmId_ShouldPickOneVmFromTheTemplate("tpl-debian")),
            ("""Choose_WhenTemplateNameOrVmId_ShouldPickOneVmFromTheTemplate ("9002")""", () => Choose_WhenTemplateNameOrVmId_ShouldPickOneVmFromTheTemplate("9002")),
            ("Choose_WhenTwoModelsShareAName_ShouldPickByIdThenTheLowestId", Choose_WhenTwoModelsShareAName_ShouldPickByIdThenTheLowestId),
            ("""Choose_WhenUnknownOrAbsent_ShouldGiveNothing ("tpl-gone")""", () => Choose_WhenUnknownOrAbsent_ShouldGiveNothing("tpl-gone")),
            ("""Choose_WhenUnknownOrAbsent_ShouldGiveNothing ("inconnu")""", () => Choose_WhenUnknownOrAbsent_ShouldGiveNothing("inconnu")),
            ("""Choose_WhenUnknownOrAbsent_ShouldGiveNothing ("")""", () => Choose_WhenUnknownOrAbsent_ShouldGiveNothing("")),
            ("Choose_WhenUnknownOrAbsent_ShouldGiveNothing (null)", () => Choose_WhenUnknownOrAbsent_ShouldGiveNothing(null)),
            ("Size_WhenLetterGiven_ShouldMapToTheLabSize (null, LaboSize.Template)", () => Size_WhenLetterGiven_ShouldMapToTheLabSize(null, LaboSize.Template)),
            ("""Size_WhenLetterGiven_ShouldMapToTheLabSize ("", LaboSize.Template)""", () => Size_WhenLetterGiven_ShouldMapToTheLabSize("", LaboSize.Template)),
            ("""Size_WhenLetterGiven_ShouldMapToTheLabSize ("s", LaboSize.Small)""", () => Size_WhenLetterGiven_ShouldMapToTheLabSize("s", LaboSize.Small)),
            ("""Size_WhenLetterGiven_ShouldMapToTheLabSize ("M", LaboSize.Medium)""", () => Size_WhenLetterGiven_ShouldMapToTheLabSize("M", LaboSize.Medium)),
            ("""Size_WhenLetterGiven_ShouldMapToTheLabSize (" L ", LaboSize.Large)""", () => Size_WhenLetterGiven_ShouldMapToTheLabSize(" L ", LaboSize.Large)),
            ("""Size_WhenLetterGiven_ShouldMapToTheLabSize ("XL", null)""", () => Size_WhenLetterGiven_ShouldMapToTheLabSize("XL", null)));

        // Uppercase name accepted and lowercased, real "days" bound, start on running VMs.
        void NameDaysAndPower_WhenLikeTheScreen_ShouldLowercaseTellTheRealBoundAndSayAlreadyRunning()
        {
            var settings = new LaboSettingsDto { LifetimeDays = 30 };
            var quota = new LaboQuotaDto { MaxDays = 60 };
            LaboEnvironmentDto Env(params string[] states) =>
                new() { Id = "e1", Name = "demo", Vms = [.. states.Select((st, n) => new LaboVmDto { VmId = 100 + n, Name = $"vm{n}", Status = st })] };
            Assert.Multiple(() =>
            {
                Assert.That(LaboMcpRules.Name("  Recette-SQL "), Is.EqualTo("recette-sql"));
                Assert.That(LaboMcpRules.Name(" "), Is.Null);
                Assert.That(System.Text.RegularExpressions.Regex.IsMatch("Recette-SQL", LaboMcpRules.NamePattern), Is.True);
                Assert.That(LaboMcpRules.DaysHelp, Does.Contain("maxDays").And.Not.Contain("365"));
                Assert.That(LaboMcpRules.DaysError(30, settings, quota), Is.Null);
                Assert.That(LaboMcpRules.DaysError(31, settings, quota), Is.Not.Null, "au-delà de 30 en vrai");
                Assert.That(LaboMcpRules.DaysError(null, settings, quota), Is.Null);
                Assert.That(LaboMcpRules.AlreadyInState(Env("running", "running"), LaboPowerAction.Start), Is.True, "déjà en marche");
                Assert.That(LaboMcpRules.AlreadyInState(Env("running", "stopped"), LaboPowerAction.Start), Is.False);
                Assert.That(LaboMcpRules.AlreadyInState(Env("stopped"), LaboPowerAction.Shutdown), Is.True);
                Assert.That(LaboMcpRules.AlreadyInState(Env(), LaboPowerAction.Start), Is.False);
            });
        }

        void Catalog_WhenModelsAndTemplates_ShouldListBothWithSizesAndQuota()
        {
            var accueil = new AccueilLaboDto
            {
                Configured = true, Models = _Models, Templates = _Templates, Settings = new LaboSettingsDto { LifetimeDays = 30 },
                Quota = new LaboQuotaDto { MaxEnvironments = 2, MaxMemoryMb = 16384, MaxDays = 14 }, UsedEnvironments = 1,
                Sizes = [new LaboSizeDto(LaboSize.Small, "S", 2, 4096)]
            };

            var catalog = LaboMcpRules.Catalog(accueil);

            Assert.Multiple(() =>
            {
                Assert.That(catalog.Templates.Select(t => (t.Name, t.Kind, t.Os)), Is.EqualTo(new[]
                {
                    ("Combo client / serveur", LaboMcpRules.KindEnvironment, "mixed"), ("tpl-debian", LaboMcpRules.KindVm, "linux"),
                    ("tpl-win", LaboMcpRules.KindVm, "windows")
                }));
                Assert.That(catalog.Sizes.Single(), Is.EqualTo(new McpLaboSize("S", 2, 4096)));
                Assert.That((catalog.DefaultDays, catalog.MaxDays), Is.EqualTo((14, 14)));
                Assert.That(catalog.Quota, Is.EqualTo(new McpLaboQuota(1, 2, 0, 16384)));
            });
        }

        void View_WhenEnvironmentReady_ShouldListVmsWithOsAndCommand()
        {
            var env = new LaboEnvironmentDto
            {
                Id = "abc", Name = "test", State = LaboState.Ready, ModelName = "tpl-debian",
                Vms = [new LaboVmDto { Name = "te-test-1", Role = "tpl-debian", Status = "running", Ip = "10.0.0.5", SshUser = "debian" }]
            };

            var view = LaboMcpRules.View(env);

            Assert.Multiple(() =>
            {
                Assert.That(view.State, Is.EqualTo("ready"));
                Assert.That(view.Vms.Single(), Is.EqualTo(new McpLaboVm("te-test-1", "tpl-debian", "running", "linux", "10.0.0.5", "ssh debian@10.0.0.5")));
            });
        }

        void FindAndIsMine_WhenIdOrName_ShouldFindMineOnly()
        {
            LaboEnvironmentDto[] mine = [new() { Id = "abc", Name = "test-sso", OwnerId = "dev-me" }];
            var other = new LaboEnvironmentDto { Id = "xyz", Name = "autre", OwnerId = "dev-other" };

            Assert.Multiple(() =>
            {
                Assert.That(LaboMcpRules.Find(mine, "abc")?.Name, Is.EqualTo("test-sso"));
                Assert.That(LaboMcpRules.Find(mine, "TEST-SSO")?.Id, Is.EqualTo("abc"));
                Assert.That(LaboMcpRules.Find(mine, "xyz"), Is.Null);
                Assert.That(LaboMcpRules.IsMine(mine[0], "dev-me"), Is.True);
                Assert.That(LaboMcpRules.IsMine(other, "dev-me"), Is.False);
            });
        }

        void Days_WhenNotRequested_ShouldTakeTheLabLifetimeCappedByTheQuota()
        {
            Assert.Multiple(() =>
            {
                Assert.That(LaboMcpRules.Days(null, new LaboSettingsDto { LifetimeDays = 30 }, new LaboQuotaDto { MaxDays = 14 }), Is.EqualTo(14));
                Assert.That(LaboMcpRules.Days(null, new LaboSettingsDto { LifetimeDays = 7 }, new LaboQuotaDto { MaxDays = 14 }), Is.EqualTo(7));
                Assert.That(LaboMcpRules.Days(3, new LaboSettingsDto { LifetimeDays = 30 }, new LaboQuotaDto { MaxDays = 14 }), Is.EqualTo(3), "la demande passe telle quelle : le labo la revérifie");
            });
        }

        void Connect_WhenLinuxWindowsOrNoAddress_ShouldGiveSshRdpOrNothing()
        {
            Assert.Multiple(() =>
            {
                Assert.That(LaboMcpRules.Connect(new LaboVmDto { Ip = "172.21.140.12", SshUser = "debian" }), Is.EqualTo("ssh debian@172.21.140.12"));
                Assert.That(LaboMcpRules.Connect(new LaboVmDto { Ip = "172.21.140.13" }), Is.EqualTo("mstsc /v:172.21.140.13"));
                Assert.That(LaboMcpRules.Connect(new LaboVmDto { SshUser = "debian" }), Is.Null);
            });
        }

        void Catalog_WhenTheLabLifetimeIsShorterThanTheProfile_ShouldGiveItAsTheMaximum()
        {
            var accueil = new AccueilLaboDto
            {
                Configured = true, Settings = new LaboSettingsDto { LifetimeDays = 30 }, Quota = new LaboQuotaDto { MaxEnvironments = 3, MaxDays = 60 }
            };

            var catalog = LaboMcpRules.Catalog(accueil);

            Assert.That((catalog.DefaultDays, catalog.MaxDays), Is.EqualTo((30, 30)), "create_environment refuse au-delà de 30 jours");
        }

        void Choose_WhenModelName_ShouldPickTheModelIgnoringCase()
        {
            Assert.That(LaboMcpRules.Choose(_Models, _Templates, " combo CLIENT / serveur "), Is.EqualTo(new LaboMcpChoice(4, null, "Combo client / serveur")));
        }

        void Choose_WhenTwoModelsShareAName_ShouldPickByIdThenTheLowestId()
        {
            LaboModelDto[] models = [new() { Id = 9, Name = "Web" }, new() { Id = 5, Name = "web" }, new() { Id = 7, Name = "Autre" }];

            Assert.Multiple(() =>
            {
                Assert.That(LaboMcpRules.Choose(models, _Templates, "9"), Is.EqualTo(new LaboMcpChoice(9, null, "Web")), "le numéro du modèle passe d'abord");
                Assert.That(LaboMcpRules.Choose(models, _Templates, "Web"), Is.EqualTo(new LaboMcpChoice(5, null, "web")), "même nom : le plus ancien, toujours");
            });
        }

        void Choose_WhenTemplateNameOrVmId_ShouldPickOneVmFromTheTemplate(string wanted)
        {
            Assert.That(LaboMcpRules.Choose(_Models, _Templates, wanted), Is.EqualTo(new LaboMcpChoice(0, 9002, "tpl-debian")));
        }

        void Choose_WhenUnknownOrAbsent_ShouldGiveNothing(string? wanted)
        {
            Assert.That(LaboMcpRules.Choose(_Models, _Templates, wanted), Is.Null);
        }

        void Size_WhenLetterGiven_ShouldMapToTheLabSize(string? size, LaboSize? expected)
        {
            Assert.That(LaboMcpRules.Size(size), Is.EqualTo(expected));
        }
    }
}
