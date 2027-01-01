extern alias WilcoWeb;

using Entities.Constants;
using Entities.Interfaces;
using Entities.Models;
using Entities.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.JSInterop;
using WilcoWeb::Wilco.Pages.Vms;
using WilcoWeb::Wilco.Services;

namespace Wilco.Api.Tests.Web;

/// <summary>
///     "Migrate" (one or several VMs) and "Convert" windows rendered for real (HtmlRenderer): reason for the greyed-out button, count of the VMs
///     that leave, storage choices forgotten on recalculation, a failed reading of the backups said as is.
/// </summary>
[TestFixture]
public sealed class MigrationDialogsRenderTests
{
    internal static readonly DatacenterRef _Datacenter = new("dc1", "Labo", DatacenterProtection.Test);

    private static GuestSummary Summary(int vmId, GuestType type = GuestType.Qemu, string node = "pve1") => new()
    {
        DatacenterId = "dc1", DatacenterName = "Labo", VmId = vmId, Type = type, Name = $"vm{vmId}", Node = node, Status = "running"
    };

    private sealed class TestNavigation : NavigationManager
    {
        public TestNavigation() => Initialize("http://localhost/", "http://localhost/");

        protected override void NavigateToCore(string uri, NavigationOptions options)
        {
        }
    }

    internal static async Task<ComponentHarness<T>> RenderAsync<T>(IProxmoxApiClient api, Dictionary<string, object> parameters) where T : class, IComponent
    {
        var access = new AccessState(api, new ViewAsState());
        var dialogs = new DialogService();
        var toasts = new ToastService();
        var gate = new ArmingGate();
        var settings = new PublicSettingsState(api);
        var hub = new HubService(new ConfigurationBuilder().Build(), null!, api, settings, NullLogger<HubService>.Instance);
        var services = new ServiceCollection()
            .AddSingleton(api).AddSingleton(access).AddSingleton(Substitute.For<IJSRuntime>()).AddSingleton<IToastService>(toasts).AddSingleton(gate).AddSingleton(hub).AddSingleton(settings)
            .AddSingleton(new GuestActionRunner(dialogs, toasts, hub, access, gate))
            .AddSingleton<NavigationManager>(new TestNavigation()).BuildServiceProvider();
        return await ComponentHarness<T>.CreateAsync(services, parameters);
    }

    internal static IProxmoxApiClient Api()
    {
        var api = Substitute.For<IProxmoxApiClient>();
        var datacenter = new DatacenterDto { Id = "dc1", Name = "Labo", ApiUrl = "https://pve.test:8006", TokenId = "wilco@pve!t", Protection = DatacenterProtection.Test,
            Arming = new ArmingStatusDto { IsArmed = true } };
        api.GetDatacentersAsync(Arg.Any<CancellationToken>()).Returns(ApiResponse<IReadOnlyList<DatacenterDto>>.Ok([datacenter]));
        api.GetDatacenterAsync("dc1", Arg.Any<CancellationToken>()).Returns(ApiResponse<DatacenterDto>.Ok(datacenter));
        api.GetMyAccessAsync(Arg.Any<CancellationToken>()).Returns(ApiResponse<EffectiveAccessDto>.Fail("UNAVAILABLE", "droits illisibles"));
        return api;
    }

    [Test]
    public async Task BulkMigration_WhenAutoTargetWithLocalDisks_ShouldNotAskForAStorageAndCountOnlyTheVmThatLeave()
    {
        var api = Api();
        api.GetBulkMigrationPlanAsync(Arg.Any<BulkMigrationPlanRequest>(), Arg.Any<CancellationToken>()).Returns(ApiResponse<BulkMigrationPlanDto>.Ok(new BulkMigrationPlanDto
        {
            SourceNodes = ["pve1"], GuestCount = 3, RunningCount = 3, AutoTarget = true, Blocked = ["vm3"], LocalDisks = ["vm1 (scsi0)"], ReservePercent = 20
        }));
        await using var dialog = await RenderAsync<BulkMigrationDialog>(api, new Dictionary<string, object>
        {
            ["Datacenter"] = _Datacenter, ["Guests"] = (IReadOnlyList<GuestSummary>)[Summary(1), Summary(2), Summary(3)]
        });

        await dialog.InvokeAsync("ShowAsync");

        Assert.Multiple(() =>
        {
            Assert.That(dialog.Html, Does.Not.Contain("Choisissez le stockage d'arrivée"), "cible automatique : aucun stockage à choisir");
            Assert.That(dialog.Html, Does.Contain("Migrer 2 VM"), "le bouton compte les VM qui partent : la bloquée ne part pas");
        });
    }

    [Test]
    public async Task GuestMigration_WhenTheVmHasOnlySharedDisks_ShouldNotTalkAboutLocalDisksInTheDisabledReason()
    {
        var api = Api();
        var guest = new GuestDetailDto
        {
            Datacenter = _Datacenter, Summary = Summary(101), Functions = [Capabilities.VmMigrate, Capabilities.VmDisks],
            Disks = [new GuestDisk { Key = "scsi0", Storage = "ceph-vm", Volume = "vm-101-disk-0", Movable = true }]
        };
        api.GetMigrationPlanAsync("dc1", 101, Arg.Any<CancellationToken>()).Returns(ApiResponse<MigrationPlanDto>.Ok(new MigrationPlanDto
        {
            SourceNode = "pve1", Running = true, ReservePercent = 20,
            Candidates = [new MigrationCandidate { Node = "pve2", Online = true, Allowed = true, Fits = true, Recommended = true }]
        }));
        await using var dialog = await RenderAsync<GuestMigrationDialog>(api, new Dictionary<string, object> { ["Guest"] = guest, ["Datacenter"] = _Datacenter });

        await dialog.InvokeAsync("ShowAsync");
        dialog.SetField("_MoveDisks", true);
        await dialog.InvokeAsync("StateHasChanged");

        Assert.Multiple(() =>
        {
            Assert.That(dialog.Html, Does.Not.Contain("Choisissez le stockage d'arrivée des disques locaux"), "aucun disque local : la raison ne parle pas de local");
            Assert.That(dialog.Html, Does.Contain("Choisissez le stockage d'arrivée des disques à déplacer"));
        });
    }

    [Test]
    public async Task GuestMigration_WhenRecalculatedForAnotherTarget_ShouldForgetStorageChoicesTheNodeDoesNotHave()
    {
        var api = Api();
        var guest = new GuestDetailDto { Datacenter = _Datacenter, Summary = Summary(101), Functions = [Capabilities.VmMigrate, Capabilities.VmDisks] };
        MigrationPlanDto Plan(string node, string storage) => new()
        {
            SourceNode = "pve1", Running = true, ReservePercent = 20, LocalStorages = ["local-lvm"],
            Candidates = [new MigrationCandidate { Node = node, Online = true, Allowed = true, Fits = true, Recommended = true, TargetStorages = [storage] }]
        };
        api.GetMigrationPlanAsync("dc1", 101, Arg.Any<CancellationToken>()).Returns(ApiResponse<MigrationPlanDto>.Ok(Plan("pve2", "stoA")),
            ApiResponse<MigrationPlanDto>.Ok(Plan("pve3", "stoB")));
        await using var dialog = await RenderAsync<GuestMigrationDialog>(api, new Dictionary<string, object> { ["Guest"] = guest, ["Datacenter"] = _Datacenter });

        await dialog.InvokeAsync("ShowAsync");
        dialog.SetField("_MoveDisks", true);
        dialog.SetField("_AllTarget", "stoA");
        await dialog.InvokeAsync("LoadAsync");

        Assert.That(dialog.Field<string>("_AllTarget"), Is.Null, "stoA n'existe pas sur pve3 : le choix est oublié, pas envoyé");
    }

    /// <summary>The click follows the rule of the button: a click that comes from an earlier display sends nothing. "Recalculate" keeps the node chosen, or says it is lost.</summary>
    [Test]
    public async Task GuestMigration_WhenClickedTooEarlyOrRecalculated_ShouldFollowWhatIsShown()
    {
        var api = Api();
        var guest = new GuestDetailDto { Datacenter = _Datacenter, Summary = Summary(101), Functions = [Capabilities.VmMigrate] };
        MigrationPlanDto Plan(params string[] nodes) => new()
        {
            SourceNode = "pve1", Running = true, ReservePercent = 20,
            Candidates = [.. nodes.Select((n, i) => new MigrationCandidate { Node = n, Online = true, Allowed = true, Fits = true, Recommended = i == 0 })]
        };
        api.GetMigrationPlanAsync("dc1", 101, Arg.Any<CancellationToken>()).Returns(ApiResponse<MigrationPlanDto>.Ok(Plan("pve2", "pve3")),
            ApiResponse<MigrationPlanDto>.Ok(Plan("pve2", "pve3")), ApiResponse<MigrationPlanDto>.Ok(Plan("pve2")));
        api.MigrateAsync("dc1", 101, Arg.Any<MigrateRequest>(), Arg.Any<CancellationToken>()).Returns(ApiResponse<OperationResult>.Fail("REFUSED", "non"));
        int Sent() => api.ReceivedCalls().Count(c => c.GetMethodInfo().Name.StartsWith("Migrate", StringComparison.Ordinal));
        await using var dialog = await RenderAsync<GuestMigrationDialog>(api, new Dictionary<string, object> { ["Guest"] = guest, ["Datacenter"] = _Datacenter });
        await dialog.InvokeAsync("ShowAsync");

        dialog.SetField("_Ready", false);
        await dialog.InvokeAsync("MigrateAsync");
        var early = Sent();
        dialog.SetField("_Target", "pve3");
        await dialog.InvokeAsync("LoadAsync");
        var (kept, quiet) = (dialog.Field<string>("_Target"), dialog.Html);
        await dialog.InvokeAsync("LoadAsync");
        var (replaced, said) = (dialog.Field<string>("_Target"), dialog.Html);
        dialog.SetField("_Ready", true);
        await dialog.InvokeAsync("MigrateAsync");

        Assert.That((early, kept, replaced, Sent()), Is.EqualTo((0, "pve3", "pve2", 1)));
        Assert.That(said, Does.Contain("pve3 n'est plus possible : pve2 est choisi à sa place."));
        Assert.That(quiet, Does.Not.Contain("n'est plus possible"));
    }

    /// <summary>VM on a local ZFS disk with a snapshot, replicated to pve2: what will happen is said before leaving, and nothing is to be deleted there.</summary>
    [TestCase(true)]
    [TestCase(false)]
    public async Task GuestMigration_WhenTheTargetHasTheCopy_ShouldSayItAndNotAskToDeleteTheSnapshots(bool replicated)
    {
        var api = Api();
        var guest = new GuestDetailDto
        {
            Datacenter = _Datacenter, Summary = Summary(101), Functions = [Capabilities.VmMigrate, Capabilities.VmDisks, Capabilities.VmSnapshotsDelete],
            Disks = [new GuestDisk { Key = "scsi0", Storage = "tank", Volume = "vm-101-disk-0", Movable = true }]
        };
        var copy = new MoveReason(MoveCodes.CopyThere, false, new Dictionary<string, string> { ["host"] = "pve2", ["source"] = "pve1", ["last"] = "1798300000" });
        api.GetMigrationPlanAsync("dc1", 101, Arg.Any<CancellationToken>()).Returns(ApiResponse<MigrationPlanDto>.Ok(new MigrationPlanDto
        {
            SourceNode = "pve1", Running = true, ReservePercent = 20, LocalStorages = ["tank"], Snapshots = ["avant"],
            Candidates =
            [
                new MigrationCandidate
                {
                    Node = "pve2", Online = true, Allowed = true, Fits = true, Recommended = true, TargetStorages = ["tank"], DefaultTargetStorage = "tank",
                    KeepsSnapshots = replicated, Move = replicated ? new MoveCheck { Reasons = [copy] } : new MoveCheck()
                }
            ]
        }));
        api.GetSnapshotsAsync("dc1", 101, Arg.Any<CancellationToken>()).Returns(ApiResponse<IReadOnlyList<SnapshotDto>>.Ok([new SnapshotDto { Name = "avant" }]));
        await using var dialog = await RenderAsync<GuestMigrationDialog>(api, new Dictionary<string, object> { ["Guest"] = guest, ["Datacenter"] = _Datacenter });

        await dialog.InvokeAsync("ShowAsync");

        var html = System.Net.WebUtility.HtmlDecode(dialog.Html);
        Assert.Multiple(() =>
        {
            Assert.That(html.Contains(MoveTexts.Sentence(copy), StringComparison.Ordinal), Is.EqualTo(replicated), "la copie déjà là est dite");
            Assert.That(html.Contains("à copier", StringComparison.Ordinal), Is.EqualTo(!replicated));
            Assert.That(html.Contains("puis copie de", StringComparison.Ordinal), Is.EqualTo(!replicated), "pas de copie entière annoncée en bas quand elle est déjà là");
            Assert.That(html.Contains("Un snapshot bloque la migration", StringComparison.Ordinal), Is.EqualTo(!replicated), "rien à supprimer quand les snapshots sont déjà répliqués");
        });
    }

    [Test]
    public async Task GuestConvert_WhenReadingTheBackupsFails_ShouldShowTheErrorNotNoBackupStorage()
    {
        var api = Api();
        api.GetBackupsAsync("dc1", 201, Arg.Any<CancellationToken>()).Returns(ApiResponse<GuestBackupsDto>.Fail("PROXMOX_UNREACHABLE", "Lecture des sauvegardes impossible."));
        var guest = new GuestDetailDto
        {
            Datacenter = _Datacenter, Summary = Summary(201, GuestType.Lxc), Functions = [Capabilities.VmConfig], Container = new GuestContainerOptions()
        };
        await using var dialog = await RenderAsync<GuestConvertDialog>(api, new Dictionary<string, object> { ["Guest"] = guest, ["Datacenter"] = _Datacenter });

        await dialog.InvokeAsync("ShowAsync");

        Assert.Multiple(() =>
        {
            Assert.That(dialog.Html, Does.Contain("Lecture des sauvegardes impossible."));
            Assert.That(dialog.Html, Does.Not.Contain("Aucun stockage de sauvegarde"), "la lecture a échoué : ce n'est pas qu'il n'y en a pas");
        });
    }

    [Test]
    public void BulkMigration_WhenAutoTarget_ShouldNotNameTheInternalAliasInTheTitle()
    {
        var source = ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", "Vms", "BulkMigrationDialog.razor"));
        var from = source.IndexOf("var title =", StringComparison.Ordinal);
        var title = source[from..source.IndexOf("if (StorageReason is not null)", from, StringComparison.Ordinal)];

        Assert.That(title, Does.Contain("_Plan.AutoTarget"), "cible automatique : un titre sans nom de nœud");
    }
}
