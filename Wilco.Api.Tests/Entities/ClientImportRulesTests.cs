using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class ClientImportRulesTests
{
    private static readonly DatacenterRef _Metz = new("metz", "Metz", DatacenterProtection.Production);
    private static readonly DatacenterRef _Lyon = new("lyon", "Metz Lyon", DatacenterProtection.Production);

    private static SemaphoreEnvironmentDto Environment(int id, string name, string json = "{}") => new() { Id = id, ProjectId = 1, Name = name, ExtraVarsJson = json };

    private static ClientImportDatacenter Site(DatacenterRef datacenter, params (string Pool, int Vms)[] pools) =>
        new(datacenter, pools.ToDictionary(p => p.Pool, p => p.Vms, StringComparer.Ordinal), []);

    private static ClientDto Client(string code, string pool, string dc = "metz", int? environment = null) =>
        new() { Code = code, Name = code, DatacenterId = dc, Pool = pool, SemaphoreEnvironmentId = environment };

    private static GuestSummary Guest(int vmId, string? pool, bool template = false) =>
        new() { DatacenterId = "metz", DatacenterName = "Metz", VmId = vmId, Name = $"vm-{vmId}", Status = "running", Pool = pool, IsTemplate = template };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("SemaphorePreview_WhenRowsCannotBeImported_ShouldSayWhyInTheRow", SemaphorePreview_WhenRowsCannotBeImported_ShouldSayWhyInTheRow),
            ("SemaphorePreview_WhenSeveralClientDatacenters_ShouldTakeTheNamedOneElseTheOnlyOneWithThePool", SemaphorePreview_WhenSeveralClientDatacenters_ShouldTakeTheNamedOneElseTheOnlyOneWithThePool),
            ("SemaphorePreview_WhenEnvironmentCarriesClientVariables_ShouldTakeCodeNamePoolAndVersionFromThem", SemaphorePreview_WhenEnvironmentCarriesClientVariables_ShouldTakeCodeNamePoolAndVersionFromThem),
            ("SemaphorePreview_WhenProxmoxWritesThePoolWithCapitals_ShouldKeepItsSpelling", SemaphorePreview_WhenProxmoxWritesThePoolWithCapitals_ShouldKeepItsSpelling),
            ("PoolsHint_WhenNothingIsRead_ShouldAskAboutPoolAudit", PoolsHint_WhenNothingIsRead_ShouldAskAboutPoolAudit),
            ("SkippedText_WhenMoreLinesThanShown_ShouldSayHowManyMore", SkippedText_WhenMoreLinesThanShown_ShouldSayHowManyMore),
            ("SemaphorePreview_WhenEnvironmentHasNoClientVariables_ShouldUseItsNameInLowerCaseForCodeAndPool", SemaphorePreview_WhenEnvironmentHasNoClientVariables_ShouldUseItsNameInLowerCaseForCodeAndPool),
            ("PoolCounts_WhenThePoolListIsEmpty_ShouldStillKnowThePoolsCarriedByTheVms", PoolCounts_WhenThePoolListIsEmpty_ShouldStillKnowThePoolsCarriedByTheVms),
            ("SemaphoreHint_WhenPreviewIsRead_ShouldSayWhyNothingIsProposed (0, true, true, 1, ClientImportHint.NoClientDatacenter)", () => SemaphoreHint_WhenPreviewIsRead_ShouldSayWhyNothingIsProposed(0, true, true, 1, ClientImportHint.NoClientDatacenter)),
            ("SemaphoreHint_WhenPreviewIsRead_ShouldSayWhyNothingIsProposed (1, true, true, 0, ClientImportHint.NoEnvironments)", () => SemaphoreHint_WhenPreviewIsRead_ShouldSayWhyNothingIsProposed(1, true, true, 0, ClientImportHint.NoEnvironments)),
            ("SemaphoreHint_WhenPreviewIsRead_ShouldSayWhyNothingIsProposed (1, false, false, 0, ClientImportHint.None)", () => SemaphoreHint_WhenPreviewIsRead_ShouldSayWhyNothingIsProposed(1, false, false, 0, ClientImportHint.None)),
            ("SemaphoreHint_WhenPreviewIsRead_ShouldSayWhyNothingIsProposed (1, true, false, 3, ClientImportHint.NoPools)", () => SemaphoreHint_WhenPreviewIsRead_ShouldSayWhyNothingIsProposed(1, true, false, 3, ClientImportHint.NoPools)),
            ("SemaphoreHint_WhenPreviewIsRead_ShouldSayWhyNothingIsProposed (1, true, true, 3, ClientImportHint.None)", () => SemaphoreHint_WhenPreviewIsRead_ShouldSayWhyNothingIsProposed(1, true, true, 3, ClientImportHint.None)),
            ("SemaphorePreview_WhenOnlyOneClientDatacenter_ShouldTakeItWithoutVariable", SemaphorePreview_WhenOnlyOneClientDatacenter_ShouldTakeItWithoutVariable),
            ("SemaphorePreview_WhenNoClientDatacenter_ShouldListNothing", SemaphorePreview_WhenNoClientDatacenter_ShouldListNothing));

        void SemaphorePreview_WhenRowsCannotBeImported_ShouldSayWhyInTheRow()
        {
            SemaphoreEnvironmentDto[] environments =
            [
                Environment(1, ".regles", "{\"pool\":\"{code}\"}"),
                Environment(2, "lie", "{\"client_code\":\"lie\"}"),
                Environment(3, "Jade Conseil", "{\"client_code\":\"jade.conseil\"}"),
                Environment(4, "Registre"),
                Environment(5, "Pool à point", "{\"client_code\":\"point\",\"pool\":\"a b\"}"),
                Environment(6, "Labo", "{\"client_code\":\"tests\",\"pool\":\"labo\"}"),
                Environment(7, "Delta", "{\"client_code\":\"delta\"}"),
                Environment(8, "Delta bis", "{\"client_code\":\"delta\"}"),
                Environment(9, "Hélios Énergie", "{\"client_code\":\"helios\"}"),
                Environment(10, "Connu", "{\"client_code\":\"connu\",\"pool\":\"pris\"}")
            ];
            ClientDto[] known = [Client("autre", "autre", environment: 2), Client("ancien", "pris")];

            var items = ClientImportRules.SemaphorePreview(environments, [Site(_Metz, ("delta", 2), ("pris", 1), ("labo", 3))], known)
                .ToDictionary(i => i.SemaphoreEnvironmentName!);

            Assert.Multiple(() =>
            {
                Assert.That(items.Keys, Does.Not.Contain(".regles"), "environnements en « . » écartés");
                Assert.That(items["lie"].Reason, Is.EqualTo(Messages.ClientImport_Reason_Known), "environnement déjà rattaché");
                Assert.That(items["Jade Conseil"] is { Status: ClientImportStatus.Invalid, Code: "jade.conseil" }, Is.True);
                Assert.That(items["Jade Conseil"].Reason, Is.EqualTo(Messages.ClientImport_Reason_InvalidCode));
                Assert.That(items["Registre"].Reason, Is.EqualTo(Messages.ClientImport_Reason_ReservedCode));
                Assert.That(items["Pool à point"].Reason, Is.EqualTo(Messages.ClientImport_Reason_InvalidPool));
                Assert.That(items["Labo"].Status, Is.EqualTo(ClientImportStatus.Excluded));
                Assert.That(items["Delta"].Status, Is.EqualTo(ClientImportStatus.New));
                Assert.That(items["Delta bis"].Reason, Is.EqualTo(Messages.ClientImport_Reason_Duplicate), "même code qu'une ligne précédente");
                Assert.That(items["Hélios Énergie"] is { Status: ClientImportStatus.PoolMissing, Importable: true, VmCount: 0 }, Is.True, "fiche créée, à compléter");
                Assert.That(items["Hélios Énergie"].Reason, Is.EqualTo(Messages.ClientImport_Reason_PoolMissing));
                Assert.That(items["Connu"].Reason, Is.EqualTo(Messages.ClientImport_Reason_Known), "pool déjà rattaché sur ce datacenter");
                Assert.That(items.Values.Where(i => i.Importable).Select(i => i.Code), Is.EquivalentTo(new[] { "delta", "helios" }));
            });
        }

        void SemaphorePreview_WhenSeveralClientDatacenters_ShouldTakeTheNamedOneElseTheOnlyOneWithThePool()
        {
            var items = ClientImportRules.SemaphorePreview(
                [
                    Environment(1, "a", "{\"datacenter\":\"metz lyon\"}"), Environment(2, "b", "{\"datacenter\":\"Paris\"}"), Environment(3, "c"),
                    Environment(4, "d"), Environment(5, "e"), Environment(6, "f")
                ],
                [Site(_Metz, ("a", 1), ("b", 1), ("c", 1), ("e", 1)), Site(_Lyon, ("a", 1), ("d", 1), ("e", 1))], []).ToDictionary(i => i.Code);

            Assert.Multiple(() =>
            {
                Assert.That(items["a"].DatacenterId, Is.EqualTo("lyon"), "nommé, sans tenir compte de la casse");
                Assert.That(items["b"] is { Status: ClientImportStatus.Invalid, DatacenterId: "", DatacenterName: "Paris", Importable: false }, Is.True,
                    "nommé hors des datacenters des clients : jamais le premier en silence");
                Assert.That(items["b"].Reason, Is.EqualTo(Messages.ClientImport_Reason_UnknownDatacenter));
                Assert.That(items["c"] is { DatacenterId: "metz", Status: ClientImportStatus.New }, Is.True, "sans variable : celui qui a le pool");
                Assert.That(items["d"] is { DatacenterId: "lyon", Status: ClientImportStatus.New }, Is.True, "pool sur le second seulement");
                Assert.That(items["e"].Reason, Is.EqualTo(Messages.ClientImport_Reason_UnknownDatacenter), "pool sur les deux : à préciser");
                Assert.That(items["f"].Reason, Is.EqualTo(Messages.ClientImport_Reason_UnknownDatacenter), "pool nulle part : à préciser");
            });
        }

        // ------------------------------------------------------------------------------------------- From Semaphore
        void SemaphorePreview_WhenEnvironmentCarriesClientVariables_ShouldTakeCodeNamePoolAndVersionFromThem()
        {
            var items = ClientImportRules.SemaphorePreview(
                [Environment(7, "ACME - prod", "{\"client_code\":\"acme\",\"client_name\":\"ACME Industrie\",\"pool\":\"acme-pool\",\"app_version\":\"1.3.0\"}")],
                [Site(_Metz, ("acme-pool", 2))], []);

            Assert.That(items.Single() is
            {
                Code: "acme", Name: "ACME Industrie", Pool: "acme-pool", AppVersion: "1.3.0", VmCount: 2, DatacenterId: "metz", DatacenterName: "Metz",
                SemaphoreEnvironmentId: 7, SemaphoreEnvironmentName: "ACME - prod", Status: ClientImportStatus.New
            }, Is.True);
            Assert.That(items.Single().Reason, Is.EqualTo(Messages.ClientImport_Reason_New));
        }

        void SemaphorePreview_WhenProxmoxWritesThePoolWithCapitals_ShouldKeepItsSpelling()
        {
            var items = ClientImportRules.SemaphorePreview([Environment(1, "ACME"), Environment(2, "Delta", "{\"pool\":\"DELTA\"}")],
                [Site(_Metz, ("ACME", 2), ("Delta", 1))], [Client("autre", "Delta", environment: 99)]).ToDictionary(i => i.SemaphoreEnvironmentName!);

            Assert.Multiple(() =>
            {
                Assert.That(items["ACME"] is { Code: "acme", Pool: "ACME", VmCount: 2, Status: ClientImportStatus.New }, Is.True, "pool tel que sur Proxmox");
                Assert.That(items["Delta"] is { Pool: "Delta", Status: ClientImportStatus.Known }, Is.True, "pool déjà au registre, même écrit autrement");
                Assert.That(ClientImportRules.ResolvePool(new Dictionary<string, int> { ["Acme"] = 1, ["ACME"] = 1 }, "acme"), Is.Null, "plusieurs : aucun");
            });
        }

        void PoolsHint_WhenNothingIsRead_ShouldAskAboutPoolAudit()
        {
            ClientImportItemDto Item(ClientImportStatus status, int vms) => new() { Pool = "p", Status = status, VmCount = vms };

            Assert.Multiple(() =>
            {
                Assert.That(ClientImportRules.PoolsHint([]), Is.EqualTo(ClientImportHint.NoPools));
                Assert.That(ClientImportRules.PoolsHint([Item(ClientImportStatus.Empty, 0), Item(ClientImportStatus.Excluded, 4)]), Is.EqualTo(ClientImportHint.NoVms),
                    "le labo ne compte pas");
                Assert.That(ClientImportRules.PoolsHint([Item(ClientImportStatus.Known, 2), Item(ClientImportStatus.Empty, 0)]), Is.EqualTo(ClientImportHint.None));
            });
        }

        void SkippedText_WhenMoreLinesThanShown_ShouldSayHowManyMore()
        {
            ClientImportSkippedDto[] skipped = [new("acme", "déjà au registre"), new("labo", "labo : exclu"), new("Jade Conseil", "code invalide")];

            Assert.Multiple(() =>
            {
                Assert.That(ClientImportRules.SkippedText(skipped, 5), Is.EqualTo("acme (déjà au registre), labo (labo : exclu), Jade Conseil (code invalide)"));
                Assert.That(ClientImportRules.SkippedText(skipped, 2), Is.EqualTo("acme (déjà au registre), labo (labo : exclu), et 1 de plus"));
            });
        }

        void SemaphorePreview_WhenEnvironmentHasNoClientVariables_ShouldUseItsNameInLowerCaseForCodeAndPool()
        {
            var item = ClientImportRules.SemaphorePreview([Environment(3, "Boreal", "pas du json")], [Site(_Metz, ("boreal", 1))], []).Single();

            Assert.That(item is { Code: "boreal", Pool: "boreal", Name: "Boreal", AppVersion: null, Status: ClientImportStatus.New }, Is.True);
        }

        // ------------------------------------------------------------------------------------------- Pools, helpers, summary
        void PoolCounts_WhenThePoolListIsEmpty_ShouldStillKnowThePoolsCarriedByTheVms()
        {
            var counts = ClientImportRules.PoolCounts(["vide"], [Guest(1, "acme"), Guest(2, "acme"), Guest(3, "tpl", template: true), Guest(4, null)]);

            Assert.That(counts, Is.EquivalentTo(new Dictionary<string, int> { ["vide"] = 0, ["acme"] = 2, ["tpl"] = 0 }));
        }

        void SemaphoreHint_WhenPreviewIsRead_ShouldSayWhyNothingIsProposed(int datacenters, bool environmentsRead, bool poolsRead, int rows,
        ClientImportHint expected)
        {
            var items = Enumerable.Range(0, rows).Select(i => new ClientImportItemDto { Pool = $"p{i}" }).ToList();

            Assert.That(ClientImportRules.SemaphoreHint(datacenters, environmentsRead, poolsRead, items), Is.EqualTo(expected));
        }

        void SemaphorePreview_WhenOnlyOneClientDatacenter_ShouldTakeItWithoutVariable() =>
            Assert.That(ClientImportRules.SemaphorePreview([Environment(1, "gamma")], [Site(_Metz, ("acme", 1))], []).Single() is
                { DatacenterId: "metz", Status: ClientImportStatus.PoolMissing }, Is.True);

        void SemaphorePreview_WhenNoClientDatacenter_ShouldListNothing() =>
            Assert.That(ClientImportRules.SemaphorePreview([Environment(1, "acme")], [], []), Is.Empty);
    }
}
