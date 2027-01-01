using System.Net.Http.Json;
using Entities.Constants;
using Entities.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     MCP server on the infrastructure against the fake Proxmox, as Claude Code calls it: reads, then for each family of
///     actions (power, backup, snapshot, resources, life cycle) the action done on a test datacenter, the same one refused with the
///     arming link on a production datacenter (then done after approval), refused without the right, and the audit under the action number.
/// </summary>
[TestFixture]
public sealed partial class InfraMcpIntegrationTests
{
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;
    private DatacenterDto _Test = null!;
    private DatacenterDto _Production = null!;
    private string _Token = null!;
    private string _ReaderToken = null!;
    private string _LaboToken = null!;
    private readonly HashSet<int> _Used = [];

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        // Rate limits of /mcp and of changes: raised for all classes by the factory (ApiFactory._FactorySettings).
        _Factory = new ApiFactory();
        // One fake cluster for the whole class, from which each test takes its VMs (TakeAsync): the initial ones were no longer enough for the
        // 136 tests (no free VM left two thirds into the class); 16 more (no. 1000 and up, 3 stopped), taken after the initial ones.
        await _Factory.InitializeFakePveAsync(o => o with { ExtraVms = 16 });
        _Client = _Factory.CreateClient();
        await ArmingApproval.AddPasskeyAsync(_Factory);
        _Test = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        _Production = await ApiFactory.CreateDatacenterAsync(_Client);
        var response = await _Client.PostAsJsonAsync("/api/me/tokens", new ApiTokenCreateRequest { Name = "claude-infra", Scope = global::Entities.Services.ApiTokenScopes.WriteAll });
        _Token = (await response.Content.ReadFromJsonAsync<ApiResponse<ApiTokenCreatedDto>>(ApiFactory.Json))!.Data!.Token;
        var tokens = _Factory.Services.GetRequiredService<IApiTokenService>();
        _ReaderToken = (await tokens.CreateAsync(new AccessInputs("dev-lecteur@example.com", "lecteur@example.com", [UserRoles.Support], []), "Lecteur",
            new ApiTokenCreateRequest { Name = "lecteur", Scope = global::Entities.Services.ApiTokenScopes.WriteAll }, new HashSet<string>(), AppUser.System, CancellationToken.None)).Token;
        _LaboToken = (await tokens.CreateAsync(new AccessInputs("dev-labo@example.com", "labo@example.com", [UserRoles.WilcoLabo], []), "Labo",
            new ApiTokenCreateRequest { Name = "labo", Scope = global::Entities.Services.ApiTokenScopes.WriteAll }, new HashSet<string>(), AppUser.System, CancellationToken.None)).Token;
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
    }

    [Test]
    public async Task ListTools_WhenTheTokenHasTheRights_ShouldShowEachOneOnlyTheToolsOfItsRoles()
    {
        await using var full = await ConnectAsync(_Token);
        await using var reader = await ConnectAsync(_ReaderToken);
        await using var labo = await ConnectAsync(_LaboToken);

        var all = (await full.ListToolsAsync()).Select(t => t.Name).ToList();
        var read = (await reader.ListToolsAsync()).Select(t => t.Name).ToList();
        var lab = (await labo.ListToolsAsync()).Select(t => t.Name).ToList();

        Assert.Multiple(() =>
        {
            Assert.That(all, Is.SupersetOf(new[] { "list_templates", "create_environment", "list_guests", "get_guest", "start_guest", "delete_guest", "relocate_guest" }));
            Assert.That(read, Does.Contain("list_guests").And.Contain("get_history").And.Contain("get_peaks"), "outils de lecture de l'infrastructure");
            Assert.That(read, Does.Not.Contain("start_guest").And.Not.Contain("delete_guest").And.Not.Contain("create_snapshot"),
                "jeton en lecture seule : aucun outil d'écriture listé");
            Assert.That(read, Does.Not.Contain("create_environment"), "pas de labo sans le labo");
            Assert.That(lab, Does.Contain("create_environment").And.Not.Contain("list_guests"), "pas d'infrastructure sans la lire");
        });
    }

    [Test]
    public async Task Reads_WhenTheTokenReadsTheInfrastructure_ShouldAnswerShortTexts()
    {
        await using var mcp = await ConnectAsync(_Token);
        var vm = (await GuestsAsync("running")).First();

        var datacenters = await TextAsync(mcp, "list_datacenters", []);
        var guests = await TextAsync(mcp, "list_guests", new() { ["datacenter"] = _Test.Name, ["type"] = "vm" });
        var sheet = await TextAsync(mcp, "get_guest", new() { ["datacenter"] = _Test.Id, ["vmId"] = vm.VmId });
        var nodes = await TextAsync(mcp, "list_nodes", new() { ["datacenter"] = _Test.Number.ToString(System.Globalization.CultureInfo.InvariantCulture) });
        var health = await TextAsync(mcp, "get_health", []);
        var tasks = await TextAsync(mcp, "list_tasks", new() { ["datacenter"] = _Test.Id, ["limit"] = 5 });
        var backups = await TextAsync(mcp, "get_backups", new() { ["datacenter"] = _Test.Id });
        var failles = await TextAsync(mcp, "get_vulnerabilities", []);
        var vmFailles = await TextAsync(mcp, "get_guest_vulnerabilities", new() { ["datacenter"] = _Test.Id, ["vmId"] = vm.VmId });

        Assert.Multiple(() =>
        {
            Assert.That(datacenters, Does.Contain(_Production.Name + " : id " + _Production.Id).And.Contain("production"));
            Assert.That(guests, Does.Contain($"{vm.Name} ({vm.VmId})"));
            Assert.That(sheet, Does.Contain("Ressources :").And.Contain("Réseau :").And.Contain("auvegarde programmée").And.Contain("onfig en attente"));
            Assert.That(nodes, Does.Contain("CPU"));
            Assert.That(health, Does.StartWith("Santé :"));
            Assert.That(tasks, Is.Not.Empty);
            Assert.That(backups, Does.StartWith("Sauvegardes :").And.Contain("Dans aucune sauvegarde programmée active"));
            Assert.That(failles, Does.StartWith("Failles :"));
            Assert.That(vmFailles, Is.Not.Empty.And.Not.Contain("An error occurred"), "failles d'une VM (ou la raison si elle n'est pas lue)");
        });
    }

    /// <summary>
    ///     Rows added to the page against the fake Proxmox: Windows VM (UEFI, TPM, CPU host, balloon 0), Linux VM without options,
    ///     VM under HA referenced by a node rule and a resource rule, container; the previous rows do not move.
    /// </summary>
    [Test]
    public async Task GetGuest_WhenTheFakeClusterHasConfigAndHaRules_ShouldAppendTheSixLinesAfterTheExistingOnes()
    {
        await using var mcp = await ConnectAsync(_Token);
        var dashboard = (await _Client.GetFromJsonAsync<ApiResponse<DashboardDto>>($"/api/dashboard?datacenterId={_Test.Id}&refresh=true", ApiFactory.Json))!.Data!;
        var node = dashboard.Guests.First(g => g.VmId == 101).Node;
        _Factory.FakePveState.SetHaRule("ha-rule-1", new Dictionary<string, string> { ["type"] = "node-affinity", ["nodes"] = $"{node}:2", ["resources"] = "vm:101" }, true);
        _Factory.FakePveState.SetHaRule("ensemble", new Dictionary<string, string> { ["type"] = "resource-affinity", ["affinity"] = "positive", ["resources"] = "vm:101,vm:105" }, true);

        // A Linux VM without HA or CPU setting (the fake cluster is shared: another test class may have deleted some).
        var plain = dashboard.Guests.First(g => g.Type == GuestType.Qemu && !g.IsTemplate && g.VmId is > 103 and < 200 && !g.HaManaged()).VmId;
        var windows = await TextAsync(mcp, "get_guest", new() { ["datacenter"] = _Test.Id, ["vmId"] = 102 });
        var linux = await TextAsync(mcp, "get_guest", new() { ["datacenter"] = _Test.Id, ["vmId"] = plain });
        var ha = await TextAsync(mcp, "get_guest", new() { ["datacenter"] = _Test.Id, ["vmId"] = 101 });
        var lxc = await TextAsync(mcp, "get_guest", new() { ["datacenter"] = _Test.Id, ["vmId"] = 200 });

        Assert.Multiple(() =>
        {
            Assert.That(windows, Does.Contain("\nCPU : type host, numa 1, cpulimit —, cpuunits 100\n").And.Contain("\nMémoire : balloon désactivé\n"));
            Assert.That(windows, Does.Contain("scsi0 cache=none iothread=1 aio=io_uring discard=on ssd=1 ; ").And.Contain("efidisk0 efitype=4m pre-enrolled-keys=1")
                .And.Contain("tpmstate0 version=v2.0"));
            Assert.That(windows, Does.Contain("\nHA détail : non géré\n").And.EndWith("\nAffinité : —"));
            Assert.That(linux, Does.Contain("Ressources :").And.Contain("\nCPU : type défaut (kvm64/x86-64-v2-AES), numa 0, cpulimit —, cpuunits 100\n")
                .And.Contain("\nMémoire : balloon actif, min = memory\n"));
            Assert.That(ha, Does.Contain("\nHA : started\n").And.Contain("\nHA détail : started, groupe prod, max_restart 1, max_relocate 1\n"), "la ligne HA d'avant reste");
            Assert.That(ha, Does.Contain($"Affinité : resource-affinity \"ensemble\" (positive : vm:101, vm:105) ; node-affinity \"ha-rule-1\" ({node}:2, strict 0)"), "règles dans l'ordre de Proxmox (par nom)");
            Assert.That(lxc, Does.Contain("\nCPU : cpulimit —, cpuunits 100\n").And.Contain("\nMémoire : swap 512 Mio\n").And.Contain("rootfs ro=0 mountoptions=—"));
            Assert.That(lxc, Does.Not.Contain("numa").And.Not.Contain("balloon").And.Not.Contain("iothread"));
        });
    }

    /// <summary>
    ///     Developer profile: a missing or unknown parameter is named along with the tool's parameters (no more "An error occurred"),
    ///     the datacenter can also be designated by its address name, and the server announces the build version.
    /// </summary>
    [Test]
    public async Task Arguments_WhenMissingOrUnknown_ShouldNameTheParameterAndTheToolsParameters()
    {
        await using var mcp = await ConnectAsync(_Token);
        var vm = (await GuestsAsync("running")).First();

        var missing = await mcp.CallToolAsync("rollback_snapshot", Vm(_Test, vm.VmId, ("name", "avant")));
        var unknown = await mcp.CallToolAsync("list_guests", new Dictionary<string, object?> { ["text"] = vm.Name });
        var invalid = await mcp.CallToolAsync("get_guest", new Dictionary<string, object?> { ["datacenter"] = _Test.Id, ["vmId"] = "abc" });
        var notFound = await mcp.CallToolAsync("create_snapshot", Vm(_Test, 999_999, ("snapshot", "avant")));
        var bySlug = await TextAsync(mcp, "get_guest", new() { ["datacenter"] = global::Entities.Services.ReadableUrlRules.Slug(_Test.Name), ["vmId"] = vm.VmId });

        Assert.Multiple(() =>
        {
            Assert.That(missing.IsError, Is.True);
            Assert.That(Text(missing), Does.Contain("name").And.Contain("snapshot").And.Contain("confirmName"), "l'inconnu nommé, et les paramètres");
            Assert.That(unknown.IsError, Is.True, "un argument inconnu n'est plus ignoré (tout l'inventaire rendu)");
            Assert.That(Text(unknown), Does.Contain("text").And.Contain("search"));
            Assert.That(invalid.IsError, Is.True);
            Assert.That(Text(invalid), Does.Not.Contain("An error occurred").And.Contain("vmId"));
            Assert.That(Text(notFound), Does.Not.Contain("An error occurred").And.Contain("999999"), "erreur d'un outil : son message seul");
            Assert.That(bySlug, Does.Contain($"{vm.Name} ({vm.VmId})"), "nom d'adresse du datacenter accepté");
            Assert.That(mcp.ServerInfo?.Version, Is.EqualTo(global::Entities.Services.BuildVersion.Of(typeof(Program).Assembly)), "version du build");
        });
    }

    /// <summary>
    ///     A required value set to null and a value outside the schema list are refused and say so (no more "Erreur inattendue", no more
    ///     "securty" taken as "all"); answers follow the language of the token's person (My account), not Claude's header.
    /// </summary>
    [Test]
    public async Task Arguments_WhenNullOrOutOfTheListAndAnEnglishSpeaker_ShouldRefuseItInEnglish()
    {
        var tokens = _Factory.Services.GetRequiredService<IApiTokenService>();
        var english = (await tokens.CreateAsync(new AccessInputs("dev-english@example.com", "english@example.com", [UserRoles.Support], []), "English",
            new ApiTokenCreateRequest { Name = "english", Scope = global::Entities.Services.ApiTokenScopes.WriteAll }, new HashSet<string>(), AppUser.System, CancellationToken.None)).Token;
        await _Factory.Services.GetRequiredService<IUserLanguageStore>().SetAsync("dev-english@example.com", "english@example.com", "en", CancellationToken.None);
        await using var mcp = await ConnectAsync(english);
        await using var french = await ConnectAsync(_Token);

        var value = await mcp.CallToolAsync("list_guests", new Dictionary<string, object?> { ["type"] = "vms" });
        var empty = await mcp.CallToolAsync("get_guest", new Dictionary<string, object?> { ["datacenter"] = null, ["vmId"] = 100 });
        var mode = await french.CallToolAsync("update_guest_packages", Vm(_Test, 100, ("mode", "securty")));
        var bound = await mcp.CallToolAsync("list_guest_tasks", new Dictionary<string, object?> { ["datacenter"] = _Test.Id, ["vmId"] = 5 });

        Assert.Multiple(() =>
        {
            Assert.That(value.IsError, Is.True, "plus tout l'inventaire pour un type inconnu");
            Assert.That(Text(value), Is.EqualTo("list_guests: value refused for type: \"vms\". Possible values: vm, lxc, template."), "en anglais");
            Assert.That(empty.IsError, Is.True);
            Assert.That(Text(empty), Does.StartWith("get_guest: required parameter missing: datacenter."));
            Assert.That(Text(mode), Does.StartWith("update_guest_packages : valeur refusée pour mode : « securty »"), "jamais toutes les mises à jour");
            Assert.That(Text(bound), Is.EqualTo("list_guest_tasks: value out of range for vmId: 5. Range: 100 to 999999999."), "bornes du schéma vérifiées");
        });
    }

    /// <summary>A ticked template with VMs is excluded and named, like the inventory toolbar; alone, nothing is done.</summary>
    [Test]
    public async Task Snapshots_WhenATemplateIsAmongTheVms_ShouldSkipItAndSaySo()
    {
        await using var mcp = await ConnectAsync(_Token);
        var dashboard = (await _Client.GetFromJsonAsync<ApiResponse<DashboardDto>>($"/api/dashboard?datacenterId={_Test.Id}&refresh=true", ApiFactory.Json))!.Data!;
        var template = dashboard.Guests.First(g => g.IsTemplate);
        var vm = (await GuestsAsync(null)).FirstOrDefault(g => !_Used.Contains(g.VmId)) ?? await TakeAsync("running");
        _Used.Add(vm.VmId);

        var mixed = await TextAsync(mcp, "create_snapshots", new() { ["datacenter"] = _Test.Id, ["vmIds"] = new[] { vm.VmId, template.VmId }, ["snapshot"] = "snap-masse" });
        var alone = await mcp.CallToolAsync("create_snapshots", new Dictionary<string, object?>
        {
            ["datacenter"] = _Test.Id, ["vmIds"] = new[] { template.VmId }, ["snapshot"] = "snap-masse-2"
        });

        Assert.Multiple(() =>
        {
            Assert.That(mixed, Does.Contain("étapes : 1").And.Contain($"Modèles ignorés (un modèle ne prend pas de snapshot) : {template.Name} ({template.VmId})"));
            Assert.That(alone.IsError, Is.True);
            Assert.That(Text(alone), Does.Contain("un modèle ne prend pas de snapshot"));
        });
    }

    [Test]
    public async Task GetTaskLog_WhenATaskIsListed_ShouldGiveItsStateAndLastLines()
    {
        await using var mcp = await ConnectAsync(_Token);
        var listed = await TextAsync(mcp, "list_tasks", new() { ["datacenter"] = _Test.Id, ["limit"] = 1 });
        var upid = System.Text.RegularExpressions.Regex.Match(listed, @"UPID:[^ ]+").Value;

        var log = await TextAsync(mcp, "get_task_log", new() { ["datacenter"] = _Test.Id, ["upid"] = upid, ["limit"] = 5 });

        Assert.Multiple(() =>
        {
            Assert.That(upid, Does.StartWith("UPID:"));
            Assert.That(log, Does.StartWith($"Tâche {upid} :").And.Contain("Dernières lignes du journal"));
        });
    }

    [Test]
    public async Task Power_WhenTestDatacenterProductionOrNoRight_ShouldActAskTheLinkOrRefuseAndAudit()
    {
        await using var mcp = await ConnectAsync(_Token);
        await using var reader = await ConnectAsync(_ReaderToken);
        var onTest = await TakeAsync("stopped");
        var onProduction = await TakeAsync("stopped");

        var done = await TextAsync(mcp, "start_guest", Vm(_Test, onTest.VmId));
        var asked = await TextAsync(mcp, "start_guest", Vm(_Production, onProduction.VmId));
        var again = await TextAsync(mcp, "start_guest", Vm(_Production, onProduction.VmId));
        var request = await PendingAsync(_Production.Id);
        var refused = await reader.CallToolAsync("start_guest", Vm(_Test, onProduction.VmId));

        await DecideAsync(_Production.Id, request.Id);
        var granted = await TextAsync(mcp, "start_guest", Vm(_Production, onProduction.VmId));
        var otherGesture = await TextAsync(mcp, "stop_guest", Vm(_Production, onProduction.VmId));

        var audit = await AuditAsync();
        Assert.Multiple(() =>
        {
            Assert.That(done, Does.Contain("lancé").And.Contain("Tâche Proxmox : UPID:"));
            Assert.That(audit.Any(a => a.DatacenterId == _Test.Id && a.Action == AuditActions.Start && a.EntityId == onTest.VmId.ToString(System.Globalization.CultureInfo.InvariantCulture)
                                       && a.OperationNumber!.StartsWith("1111", StringComparison.Ordinal)), Is.True, "audit sous le n° du geste (démarrer : 1111)");
            Assert.That(asked, Does.StartWith("Rien n'est fait").And.Contain($"/arming/{_Production.Id}/{request.Id}"));
            Assert.That(again, Does.Contain($"demande n° {request.Id}"), "rappel avant le clic : la même demande, pas une seconde");
            Assert.That(request.Gestures, Is.EqualTo("start"));
            Assert.That(refused.IsError, Is.True);
            Assert.That(Text(refused), Does.Contain("Droit manquant"));
            Assert.That(audit.Any(a => a.Action is AuditActions.AccessDenied or AuditActions.ParameterRefused && a.EntityId == "MCP start_guest"), Is.True, "refus audité");
            Assert.That(granted, Does.Contain("lancé"), "après l'accord, l'outil agit");
            Assert.That(otherGesture, Does.StartWith("Rien n'est fait"), "l'accord vaut pour son geste seul");
        });
    }

    [Test]
    public async Task Snapshot_WhenTestDatacenterProductionOrNoRight_ShouldActAskTheLinkOrRefuseAndAudit()
    {
        await using var mcp = await ConnectAsync(_Token);
        await using var reader = await ConnectAsync(_ReaderToken);
        var vm = await TakeAsync("running");

        var done = await TextAsync(mcp, "create_snapshot", Vm(_Test, vm.VmId, ("snapshot", "avant-mcp")));
        var asked = await TextAsync(mcp, "create_snapshot", Vm(_Production, vm.VmId, ("snapshot", "prod-mcp")));
        var refused = await reader.CallToolAsync("create_snapshot", Vm(_Test, vm.VmId, ("snapshot", "lecteur")));
        var unconfirmed = await mcp.CallToolAsync("delete_snapshot", Vm(_Test, vm.VmId, ("snapshot", "avant-mcp"), ("confirmName", "pas-elle")));

        var audit = await AuditAsync();
        Assert.Multiple(() =>
        {
            Assert.That(done, Does.Contain("lancé"));
            Assert.That(audit.Any(a => a.DatacenterId == _Test.Id && a.Action == AuditActions.SnapshotCreate && a.OperationNumber!.StartsWith("1141", StringComparison.Ordinal)),
                Is.True);
            Assert.That(asked, Does.StartWith("Rien n'est fait"));
            Assert.That(refused.IsError, Is.True);
            Assert.That(unconfirmed.IsError, Is.True);
            Assert.That(Text(unconfirmed), Does.Contain("Non confirmé"), "nom recopié exigé, comme delete_environment");
        });
    }

    /// <summary>
    ///     Bulk snapshot (create_snapshots): a job, one step per VM, each audited like a single snapshot; in production, a
    ///     single arming request for all the VMs; a name refused by Proxmox requests nothing.
    /// </summary>
    [Test]
    public async Task Snapshots_WhenSeveralVms_ShouldRunOneJobAndAskOneLinkForAllOnProduction()
    {
        await using var mcp = await ConnectAsync(_Token);
        // Two VMs not yet taken, whatever their state (the fake cluster is shared by the class).
        while ((await GuestsAsync(null)).Count(g => !_Used.Contains(g.VmId)) < 2)
            _Factory.FakePveState.AddVmForTest("running");
        var free = (await GuestsAsync(null)).Where(g => !_Used.Contains(g.VmId)).Take(2).ToList();
        Assert.That(free, Has.Count.EqualTo(2), "deux VM libres dans le faux cluster");
        var (first, second) = (free[0], free[1]);
        _Used.UnionWith([first.VmId, second.VmId]);
        int[] ids = [first.VmId, second.VmId];

        var done = await TextAsync(mcp, "create_snapshots", new() { ["datacenter"] = _Test.Id, ["vmIds"] = ids, ["snapshot"] = "snap-mcp-lot" });
        var asked = await TextAsync(mcp, "create_snapshots", new() { ["datacenter"] = _Production.Id, ["vmIds"] = ids, ["snapshot"] = "snap-mcp-prod" });
        var request = await PendingAsync(_Production.Id);
        var invalid = await mcp.CallToolAsync("create_snapshots", new Dictionary<string, object?> { ["datacenter"] = _Production.Id, ["vmIds"] = ids, ["snapshot"] = "1-faux" });
        var audited = await UntilAsync(async () => (await AuditAsync()).Count(a => a.DatacenterId == _Test.Id && a.Action == AuditActions.SnapshotCreate
            && (a.EntityId == first.VmId.ToString(System.Globalization.CultureInfo.InvariantCulture) || a.EntityId == second.VmId.ToString(System.Globalization.CultureInfo.InvariantCulture))
            && a.Success) >= 2);

        Assert.Multiple(() =>
        {
            Assert.That(done, Does.Contain("lancé").And.Contain("étapes : 2"));
            Assert.That(audited, Is.True, "une étape par VM, chacune auditée comme un snapshot seul");
            Assert.That(asked, Does.StartWith("Rien n'est fait"));
            Assert.That(global::Entities.Services.TokenArmingRules.SplitIds(request.VmIds), Is.EquivalentTo(ids), "une seule demande pour toutes les VM");
            Assert.That(request.Gestures, Is.EqualTo("snapshot"));
            Assert.That(invalid.IsError, Is.True);
        });
    }

    [Test]
    public async Task Backup_WhenSnapshotModeOrStopModeOnProduction_ShouldActOrAskTheLinkAndAudit()
    {
        await using var mcp = await ConnectAsync(_Token);
        await using var reader = await ConnectAsync(_ReaderToken);
        var vm = await TakeAsync("running");
        var other = await TakeAsync("running");

        var onTest = await TextAsync(mcp, "backup_guest", Vm(_Test, vm.VmId, ("mode", "snapshot")));
        var stopMode = await TextAsync(mcp, "backup_guest", Vm(_Production, other.VmId, ("mode", "stop")));
        var refused = await reader.CallToolAsync("backup_guest", Vm(_Test, vm.VmId));

        var audit = await AuditAsync();
        Assert.Multiple(() =>
        {
            Assert.That(onTest, Does.Contain("lancé"));
            Assert.That(audit.Any(a => a.DatacenterId == _Test.Id && a.Action == AuditActions.Backup && a.OperationNumber!.StartsWith("1131", StringComparison.Ordinal)),
                Is.True);
            Assert.That(stopMode, Does.StartWith("Rien n'est fait"), "mode stop : armé en production, comme à l'écran");
            Assert.That(refused.IsError, Is.True);
        });
    }

    [Test]
    public async Task Resources_WhenTestDatacenterProductionOrNoRight_ShouldActAskTheLinkOrRefuseAndAudit()
    {
        await using var mcp = await ConnectAsync(_Token);
        await using var reader = await ConnectAsync(_ReaderToken);
        var vm = await TakeAsync("running");

        var done = await TextAsync(mcp, "set_guest_resources", Vm(_Test, vm.VmId, ("memoryMb", 3072)));
        var asked = await TextAsync(mcp, "set_guest_resources", Vm(_Production, vm.VmId, ("memoryMb", 2048)));
        var refused = await reader.CallToolAsync("set_guest_resources", Vm(_Test, vm.VmId, ("memoryMb", 1024)));
        var request = await PendingAsync(_Production.Id);

        var audit = await AuditAsync();
        Assert.Multiple(() =>
        {
            Assert.That(done, Does.Contain("Ressources de"));
            Assert.That(audit.Any(a => a.DatacenterId == _Test.Id && a.Action == AuditActions.UpdateConfig && a.OperationNumber!.StartsWith("1151", StringComparison.Ordinal)),
                Is.True);
            Assert.That(asked, Does.StartWith("Rien n'est fait").And.Contain("Modifier les ressources de"));
            Assert.That(request.Gestures, Is.EqualTo("config"));
            Assert.That(refused.IsError, Is.True);
        });
    }

    [Test]
    public async Task FindGuestAsync_WhenTheVmDoesNotExist_ShouldNotDropTheCachesOfTheDatacenter()
    {
        var inventory = _Factory.Services.GetRequiredService<IInventoryService>();
        await inventory.GetGuestsAsync(await inventory.GetDatacenterAsync(_Test.Id, CancellationToken.None), CancellationToken.None);
        var before = inventory.Generation(_Test.Id);

        Wilco.Api.Exceptions.ApiException? missing = null;
        try
        {
            await inventory.FindGuestAsync(_Test.Id, 987_654, CancellationToken.None);
        }
        catch (Wilco.Api.Exceptions.ApiException ex)
        {
            missing = ex;
        }

        Assert.That(missing, Is.Not.Null, "n° inconnu : introuvable");

        Assert.That(inventory.Generation(_Test.Id), Is.EqualTo(before), "un n° qui n'existe pas ne fait pas relire tout le datacenter à tout le monde");
    }

    [Test]
    public async Task Lifecycle_WhenTestDatacenterProductionOrNoRight_ShouldActAskTheLinkOrRefuseAndAudit()
    {
        await using var mcp = await ConnectAsync(_Token);
        await using var reader = await ConnectAsync(_ReaderToken);
        var vm = await TakeAsync("stopped");
        var other = (await _Factory.Services.GetRequiredService<IInventoryService>().FindGuestAsync(_Test.Id, vm.VmId, CancellationToken.None)).Guest.Node;
        var nodes = (await GuestsAsync(null)).Select(g => g.Node).Distinct().Where(n => n != other).ToList();

        var migrated = await TextAsync(mcp, "migrate_guest", Vm(_Test, vm.VmId, ("targetNode", nodes[0])));
        var asked = await TextAsync(mcp, "delete_guest", Vm(_Production, vm.VmId, ("confirmName", vm.Name)));
        var unconfirmed = await mcp.CallToolAsync("delete_guest", Vm(_Test, vm.VmId, ("confirmName", vm.Name + "-x")));
        var refused = await reader.CallToolAsync("delete_guest", Vm(_Test, vm.VmId, ("confirmName", vm.Name)));
        var request = await PendingAsync(_Production.Id);

        var audit = await AuditAsync();
        Assert.Multiple(() =>
        {
            Assert.That(migrated, Does.Contain("lancé"));
            Assert.That(audit.Any(a => a.DatacenterId == _Test.Id && a.Action == AuditActions.Migrate && a.OperationNumber!.StartsWith("1121", StringComparison.Ordinal)),
                Is.True);
            Assert.That(asked, Does.StartWith("Rien n'est fait"));
            Assert.That(request.Gestures, Is.EqualTo("delete"));
            Assert.That(unconfirmed.IsError, Is.True, "nom d'une autre VM");
            Assert.That(refused.IsError, Is.True);
        });
    }

    [Test]
    public async Task Delete_WhenGrantedOnProduction_ShouldRunTheJobUnderThatGrantOnly()
    {
        // Action as a job (deletion): the approval given through the link follows the job to its end (HoldForJob), for this action only.
        await using var mcp = await ConnectAsync(_Token);
        var victim = await TakeAsync("running");
        await TextAsync(mcp, "stop_guest", Vm(_Test, victim.VmId));
        await UntilAsync(async () => (await GuestsAsync("stopped")).Any(g => g.VmId == victim.VmId));
        // Same fake cluster, another datacenter: its inventory read again too.
        await _Client.GetAsync($"/api/dashboard?datacenterId={_Production.Id}&refresh=true");

        var asked = await TextAsync(mcp, "delete_guest", Vm(_Production, victim.VmId, ("confirmName", victim.Name)));
        await DecideAsync(_Production.Id, (await PendingAsync(_Production.Id)).Id);
        var started = await TextAsync(mcp, "delete_guest", Vm(_Production, victim.VmId, ("confirmName", victim.Name)));
        var gone = await UntilAsync(async () => (await GuestsAsync(null)).All(g => g.VmId != victim.VmId));

        var audit = await AuditAsync();
        Assert.Multiple(() =>
        {
            Assert.That(asked, Does.StartWith("Rien n'est fait"));
            Assert.That(started, Does.Contain("opération"));
            Assert.That(gone, Is.True, "supprimée par le job, sous l'accord");
            Assert.That(audit.Any(a => a.DatacenterId == _Production.Id && a.OperationNumber != null && a.OperationNumber.StartsWith("1173", StringComparison.Ordinal)),
                Is.True, "supprimer : 73");
        });
    }

    [Test]
    public async Task UpdatePackages_WhenSnapshotOrRebootWithoutTheirRight_ShouldRefuseAndAudit()
    {
        // Like the API action: "VM configuration" for the update, plus "Snapshots" for the snapshot before and "Life
        // cycle" for the reboot at the end.
        var role = await _Client.PostAsJsonAsync("/api/rights/roles", new RoleUpsertRequest
        {
            Name = "Paquets seuls", Description = "Configuration des VM, sans snapshot ni redémarrage", Functions = [Capabilities.VmConfig]
        });
        var roleId = (await role.Content.ReadFromJsonAsync<ApiResponse<RoleDto>>(ApiFactory.Json))!.Data!.Id;
        var created = await _Client.PostAsJsonAsync("/api/rights/users", new UserUpsertRequest { Login = "paquets.seuls", DisplayName = "Paquets Seuls" });
        var userId = (await created.Content.ReadFromJsonAsync<ApiResponse<TemporaryPasswordDto>>(ApiFactory.Json))!.Data!.User.Id;
        await using (var db = await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync())
            await db.Users.Where(u => u.Id == userId).ExecuteUpdateAsync(u => u.SetProperty(x => x.MustChangePassword, false));
        var principal = "user:" + userId;
        var granted = await _Client.PostAsJsonAsync("/api/rights/assignments", new AssignmentRequest
        {
            PrincipalType = PrincipalType.User, PrincipalId = userId, Profile = roleId, ScopeType = ScopeType.All
        });
        Assert.That(granted.IsSuccessStatusCode, Is.True, await granted.Content.ReadAsStringAsync());
        _Factory.Services.GetRequiredService<IAccessResolver>().Invalidate();
        var token = (await _Factory.Services.GetRequiredService<IApiTokenService>().CreateAsync(new AccessInputs(principal, "paquets@example.com", [], []),
            "Paquets", new ApiTokenCreateRequest { Name = "paquets", Scope = global::Entities.Services.ApiTokenScopes.WriteAll }, new HashSet<string>(), AppUser.System, CancellationToken.None)).Token;
        await using var mcp = await ConnectAsync(token);
        var vm = await TakeAsync("running");

        var snapshot = await mcp.CallToolAsync("update_guest_packages", Vm(_Test, vm.VmId, ("snapshot", true)));
        var reboot = await mcp.CallToolAsync("update_guest_packages", Vm(_Test, vm.VmId, ("snapshot", false), ("reboot", true)));

        var audit = await AuditAsync();
        Assert.Multiple(() =>
        {
            Assert.That(snapshot.IsError, Is.True);
            Assert.That(Text(snapshot), Does.Contain("Droit manquant"), "snapshot sans « Snapshots »");
            Assert.That(reboot.IsError, Is.True);
            Assert.That(Text(reboot), Does.Contain("Droit manquant"), "redémarrage sans « Cycle de vie »");
            Assert.That(audit.Count(a => a.Action is AuditActions.AccessDenied or AuditActions.ParameterRefused && a.EntityId == "MCP update_guest_packages"), Is.GreaterThanOrEqualTo(2),
                "refus audités");
        });
    }

    [Test]
    public async Task Backup_WhenStopModeGrantedOnProduction_ShouldRunUnderTheGrant()
    {
        // Backup without arming by default (armFirst: false): the stop mode, refused by the veto, asks for approval; once granted, the
        // same call must act under this approval.
        await using var mcp = await ConnectAsync(_Token);
        var vm = await TakeAsync("running");

        var asked = await TextAsync(mcp, "backup_guest", Vm(_Production, vm.VmId, ("mode", "stop")));
        await DecideAsync(_Production.Id, (await PendingAsync(_Production.Id)).Id);
        var done = await mcp.CallToolAsync("backup_guest", Vm(_Production, vm.VmId, ("mode", "stop")));

        Assert.Multiple(() =>
        {
            Assert.That(asked, Does.StartWith("Rien n'est fait"));
            Assert.That(done.IsError, Is.Not.True, Text(done));
            Assert.That(Text(done), Does.Contain("lancé"), "après l'accord, la sauvegarde part");
        });
    }

    [Test]
    public async Task WriteTool_WhenTheTokenOnlyReads_ShouldBeRefusedEvenIfCalledDirectly()
    {
        await using var reader = await ConnectAsync(_ReaderToken);
        var vm = (await GuestsAsync("stopped")).First();

        var refused = await reader.CallToolAsync("start_guest", new Dictionary<string, object?> { ["datacenter"] = _Test.Id, ["vmId"] = vm.VmId });

        Assert.That(refused.IsError, Is.True, Text(refused));
    }

    [Test]
    public async Task GetHistory_WhenAskedForAVmANodeAStorageOrAllVms_ShouldAnswerCompactLinesWithTheRealStep()
    {
        await using var mcp = await ConnectAsync(_Token);
        var vm = (await GuestsAsync("running")).First();

        var guest = await TextAsync(mcp, "get_history", new() { ["datacenter"] = _Test.Id, ["vmId"] = vm.VmId, ["timeframe"] = "week", ["cf"] = "MAX" });
        var node = await TextAsync(mcp, "get_history", new() { ["datacenter"] = _Test.Id, ["node"] = vm.Node });
        var storage = await TextAsync(mcp, "get_history", new() { ["datacenter"] = _Test.Id, ["node"] = vm.Node, ["storage"] = "local" });
        var all = await TextAsync(mcp, "get_history", new() { ["datacenter"] = _Test.Id, ["allGuests"] = true, ["timeframe"] = "hour", ["limit"] = 2 });
        var target = await mcp.CallToolAsync("get_history", new Dictionary<string, object?> { ["datacenter"] = _Test.Id });

        Assert.Multiple(() =>
        {
            Assert.That(guest, Does.StartWith($"vm {vm.VmId} {vm.Name} sur {vm.Node} · week MAX · pas 10800 s · 70 points · vcpus"));
            Assert.That(guest, Does.Contain("time vcpu mem_gib disk_read_bps disk_write_bps net_in_bps net_out_bps"));
            Assert.That(node, Does.Contain("day AVERAGE · pas 1800 s").And.Contain("cores_used iowait_pct load mem_used_gib mem_avail_gib zfs_arc_gib")
                .And.Contain("psi_cpusome"), "champs de PVE 9 montrés quand Proxmox les donne");
            Assert.That(storage, Does.Contain("time used_gib total_gib"));
            Assert.That(all.Split("\n\n"), Has.Length.EqualTo(3), "deux VM puis « autres VM non lues »");
            Assert.That(target.IsError, Is.True, Text(target));
        });
    }

    [Test]
    public async Task MeasureReads_WhenCephPressureAndPeaksAreAsked_ShouldAnswerFactsOnly()
    {
        await using var mcp = await ConnectAsync(_Token);
        var vm = (await GuestsAsync("running")).First();

        var cephText = await TextAsync(mcp, "get_ceph", new() { ["datacenter"] = _Test.Id });
        var pressure = await TextAsync(mcp, "get_pressure", new() { ["datacenter"] = _Test.Id, ["node"] = vm.Node });
        var peaks = await TextAsync(mcp, "get_peaks", new() { ["datacenter"] = _Test.Id, ["timeframe"] = "day" });

        Assert.Multiple(() =>
        {
            Assert.That(cephText, Is.Not.Empty);
            Assert.That(pressure, Does.StartWith($"nœud {vm.Node} : psi_cpusome 1min").And.Contain("zfs_arc_gib").And.Contain("ksm_shared_gib"));
            Assert.That(peaks, Does.Contain("vCPU des VM utilisés en même temps : pic").And.Contain("p95").And.Contain($"nœud {vm.Node} : cœurs")
                .And.Contain("heures les plus chargées").And.Contain("VM au maximum de leurs vCPU"), "une seule langue : celle du propriétaire du jeton (français)");
        });
    }

    private static async Task<bool> UntilAsync(Func<Task<bool>> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (DateTime.UtcNow < deadline)
        {
            if (await condition())
                return true;
            await Task.Delay(200);
        }

        return false;
    }

    private static Dictionary<string, object?> Vm(DatacenterDto datacenter, int vmId, params (string Key, object? Value)[] more)
    {
        var arguments = new Dictionary<string, object?> { ["datacenter"] = datacenter.Id, ["vmId"] = vmId };
        foreach (var (key, value) in more)
            arguments[key] = value;
        return arguments;
    }

    /// <summary>QEMU VM (not a template) of the fake cluster in this state; both datacenters share it.</summary>
    private async Task<List<GuestSummary>> GuestsAsync(string? status)
    {
        var dashboard = (await _Client.GetFromJsonAsync<ApiResponse<DashboardDto>>($"/api/dashboard?datacenterId={_Test.Id}&refresh=true", ApiFactory.Json))!.Data!;
        return [.. dashboard.Guests.Where(g => g.Type == GuestType.Qemu && !g.IsTemplate && g.Lock is null && !g.HaManaged() && (status is null || g.Status == status))
            .OrderBy(g => g.VmId)];
    }

    /// <summary>
    ///     A VM not yet taken by another test of the class (the fake cluster is shared). No free one left in this state (the whole class
    ///     consumes more VMs than the fake cluster has): the test creates its own, it no longer depends on the order.
    /// </summary>
    private async Task<GuestSummary> TakeAsync(string status)
    {
        // The one with a graphics card of its node cannot move: not taken.
        var vm = (await GuestsAsync(status)).FirstOrDefault(g => !_Used.Contains(g.VmId)
            && !_Factory.FakePveState.Guest(g.Node, g.Type == GuestType.Lxc ? "lxc" : "qemu", g.VmId).Config.ContainsKey("hostpci0"));
        if (vm is null)
        {
            var created = _Factory.FakePveState.AddVmForTest(status);
            vm = (await GuestsAsync(status)).First(g => g.VmId == created);
        }

        _Used.Add(vm.VmId);
        return vm;
    }

    private async Task<TokenArmingRequestRow> PendingAsync(string datacenterId)
    {
        await using var db = await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync();
        return await db.TokenArmingRequests.AsNoTracking().Where(r => r.DatacenterId == datacenterId && r.State == TokenArmingState.Pending)
            .OrderByDescending(r => r.Id).FirstAsync();
    }

    private async Task DecideAsync(string datacenterId, long id)
    {
        var granted = await ArmingApproval.GrantAsync(_Client, $"/api/datacenters/{datacenterId}/arming-requests/{id}/grant");
        Assert.That(granted.State, Is.EqualTo(TokenArmingState.Granted));
    }

    /// <summary>Tool that asks for an approval on the production: asked, allowed by the person, then called again.</summary>
    private async Task<string> AgreedAsync(McpClient mcp, string tool, Dictionary<string, object?> arguments)
    {
        Assert.That(await TextAsync(mcp, tool, arguments), Does.StartWith("Rien n'est fait"));
        await DecideAsync(_Production.Id, (await PendingAsync(_Production.Id)).Id);
        return await TextAsync(mcp, tool, arguments);
    }

    private async Task<List<AuditEntryRow>> AuditAsync()
    {
        await using var db = await _Factory.Services.GetRequiredService<IDbContextFactory<AuditDbContext>>().CreateDbContextAsync();
        return await db.AuditLog.AsNoTracking().OrderByDescending(a => a.Id).Take(2000).ToListAsync();
    }

    [Test]
    public async Task ListTools_WhenTokenReadsOnly_ShouldShowNoWritingTool()
    {
        var tokens = _Factory.Services.GetRequiredService<IApiTokenService>();
        var owner = new AccessInputs("dev-lecture-seule@example.com", "lecture-seule@example.com", [UserRoles.DevOps], []);
        var readOnly = (await tokens.CreateAsync(owner, "Lecture", new ApiTokenCreateRequest { Name = "lecture" }, new HashSet<string>(), AppUser.System,
            CancellationToken.None)).Token;
        var writeAll = (await tokens.CreateAsync(owner, "Ecriture", new ApiTokenCreateRequest { Name = "ecriture", Scope = global::Entities.Services.ApiTokenScopes.WriteAll },
            new HashSet<string>(), AppUser.System, CancellationToken.None)).Token;
        await using var reader = await ConnectAsync(readOnly);
        await using var writer = await ConnectAsync(writeAll);

        var read = (await reader.ListToolsAsync()).Select(t => t.Name).ToList();
        var write = (await writer.ListToolsAsync()).Select(t => t.Name).ToList();

        Assert.Multiple(() =>
        {
            Assert.That(read, Does.Not.Contain("start_guest"));
            Assert.That(write, Does.Contain("start_guest"));
            Assert.That(read, Is.SubsetOf(write));
        });
    }

    private async Task<McpClient> ConnectAsync(string token)
    {
        var http = _Factory.CreateClient();
        var transport = new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri(http.BaseAddress!, "/mcp"),
            TransportMode = HttpTransportMode.StreamableHttp,
            AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + token }
        }, http, NullLoggerFactory.Instance, ownsHttpClient: true);
        return await McpClient.CreateAsync(transport);
    }

    private static async Task<string> TextAsync(McpClient mcp, string tool, Dictionary<string, object?> arguments)
    {
        var result = await mcp.CallToolAsync(tool, arguments);
        Assert.That(result.IsError, Is.Not.True, $"{tool} : {Text(result)}");
        return Text(result);
    }

    private static string Text(CallToolResult result) => string.Concat(result.Content.OfType<TextContentBlock>().Select(c => c.Text));
}

internal static class InfraMcpGuestExtensions
{
    /// <summary>Under HA: the fake cluster restarts it on its own, the expected state of an action does not hold.</summary>
    public static bool HaManaged(this GuestSummary guest) => guest.HaState is { Length: > 0 };
}
