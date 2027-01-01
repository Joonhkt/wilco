extern alias WilcoWeb;

using System.Text.RegularExpressions;
using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.JSInterop;
using WilcoWeb::Wilco.Pages.Vms;
using WilcoWeb::Wilco.Services;
using WilcoWeb::Wilco.Shared.Components.Dialog;

namespace Wilco.Api.Tests.Web;

/// <summary>Resources of a VM rendered for real (HtmlRenderer): the tiles only show, each pencil and each button opens the window of its tile, which sends only what was typed in it.</summary>
[TestFixture]
public sealed class GuestConfigCardRenderTests
{
    private static readonly DatacenterRef _Labo = new("dc1", "Labo", DatacenterProtection.Test);

    private sealed class Navigation : NavigationManager
    {
        public Navigation() => Initialize("http://localhost/", "http://localhost/");
    }

    private static GuestDetailDto Guest(int vlan) => new()
    {
        Datacenter = _Labo, Functions = [Capabilities.VmConfig], Sockets = 1, Cores = 2, MemoryMb = 2048,
        Summary = new GuestSummary { DatacenterId = "dc1", DatacenterName = "Labo", VmId = 101, Type = GuestType.Qemu, Name = "vm101", Node = "pve1", Status = "running" },
        Disks =
        [
            new GuestDisk { Key = "scsi0", Storage = "ceph-vm", Volume = "vm-101-disk-0", SizeBytes = 32L << 30 },
            new GuestDisk { Key = "ide2", Storage = "local", Volume = "iso/debian-13.iso", IsCdrom = true }
        ],
        Networks = [new GuestNetwork { Key = "net0", Model = "virtio", Bridge = "vmbr0", VlanTag = vlan }]
    };

    private static async Task<(ComponentHarness<T> Component, List<GuestConfigUpdateRequest> Sent)> RenderAsync<T>(Dictionary<string, object> more) where T : class, IComponent
    {
        var api = MigrationDialogsRenderTests.Api();
        List<GuestConfigUpdateRequest> sent = [];
        api.UpdateConfigAsync("dc1", 101, Arg.Do<GuestConfigUpdateRequest>(sent.Add), Arg.Any<CancellationToken>()).Returns(ApiResponse<OperationResult>.Ok(new OperationResult()));
        var dialogs = new DialogService();
        var (access, toasts, gate, settings) = (new AccessState(api, new ViewAsState()), new ToastService(), new ArmingGate(), new PublicSettingsState(api));
        var hub = new HubService(new ConfigurationBuilder().Build(), null!, api, settings, NullLogger<HubService>.Instance);
        var component = await ComponentHarness<T>.CreateAsync(new ServiceCollection()
            .AddSingleton(api).AddSingleton(access).AddSingleton(Substitute.For<IJSRuntime>()).AddSingleton<IToastService>(toasts).AddSingleton(gate).AddSingleton(hub)
            .AddSingleton(settings).AddSingleton<IDialogService>(dialogs).AddSingleton(new GuestActionRunner(dialogs, toasts, hub, access, gate))
            .AddSingleton<NavigationManager>(new Navigation()).BuildServiceProvider(), more);
        return (component, sent);
    }

    [Test]
    public async Task Card_WhenShown_ShouldOnlyReadWithOnePencilPerTile()
    {
        var opened = new List<WindowPanel?>();
        var (card, _) = await RenderAsync<GuestConfigCard>(new()
        {
            ["Guest"] = Guest(10), ["Datacenter"] = _Labo, ["OnEditDisks"] = EventCallback.Factory.Create<WindowPanel?>(this, opened.Add),
            ["OnEditNetworks"] = EventCallback.Factory.Create<WindowPanel?>(this, opened.Add)
        });
        await using var shown = card;
        // The windows of the card come after its four tiles.
        var tiles = card.Html[..card.Html.IndexOf("</section>", StringComparison.Ordinal)];
        Assert.Multiple(() =>
        {
            Assert.That(tiles, Does.Not.Contain("<input"));
            Assert.That(Regex.Count(tiles, "bi-pencil"), Is.EqualTo(3), "CPU and RAM, disks, network");
            Assert.That(tiles, Does.Contain("aria-label=\"Modifier les disques\"").And.Contain("aria-label=\"Modifier le réseau\"").And.Contain("Modifier le CPU et la RAM"));
            Assert.That(tiles, Does.Contain("title=\"local:iso/debian-13.iso\""), "the inserted CD is shown");
            foreach (var label in new[] { "Modifier le disque scsi0", "Détacher le disque scsi0", "Changer le CD du lecteur ide2", "Retirer cette ISO du lecteur ide2", "Ordre de démarrage", "Modifier la carte net0",
                         "Débrancher la carte net0", "Ajouter une carte réseau", "Ajouter un périphérique PCI ou USB" })
                Assert.That(tiles, Does.Contain($"aria-label=\"{label}\""), "buttons on the tile");
        });

        await card.ClickAsync("Insérer un CD");
        await card.ClickAsync("PCI/USB");
        Assert.That(opened, Is.EqualTo(new[] { new WindowPanel(GuestDisksDialog.Cd), new WindowPanel(GuestNetworksDialog.Device) }), "each button opens the window on its own action");
    }

    [Test]
    public async Task DisksWindow_WhenADiskGrows_ShouldSendThatGrowthAlone()
    {
        var (window, sent) = await RenderAsync<GuestDisksDialog>(new() { ["Guest"] = Guest(10), ["Datacenter"] = _Labo });
        await using var shown = window;
        await window.InvokeAsync("OpenAsync", (object?)null);
        foreach (var button in new[] { "Options", "Changer", "Éjecter", "Insérer un CD", "Démarrage" })
            Assert.That(window.DisabledButtons(button), Is.EqualTo(new[] { false }), button);
        await window.InvokeAsync("SetGrow", "scsi0", "5");
        // The VLAN changes elsewhere while the disk is being typed: it is not sent back to its old value.
        await window.SetParametersAsync(new Dictionary<string, object> { ["Guest"] = Guest(20), ["Datacenter"] = _Labo });
        await window.InvokeAsync("ApplyAsync");

        Assert.That(sent, Has.Count.EqualTo(1));
        Assert.Multiple(() =>
        {
            Assert.That(sent[0].DiskResizes.Select(d => (d.Disk, d.AddGb, d.FromBytes)), Is.EqualTo(new[] { ("scsi0", 5, (long?)(32L << 30)) }));
            Assert.That(sent[0].Networks, Is.Empty, "the disks alone");
        });
    }

    [Test]
    public async Task DisksWindow_WhenAnActionIsAsked_ShouldUnfoldItUnderItsDiskInTheSameWindow()
    {
        var (window, _) = await RenderAsync<GuestDisksDialog>(new() { ["Guest"] = Guest(10), ["Datacenter"] = _Labo });
        await using var shown = window;
        await window.InvokeAsync("OpenAsync", new WindowPanel(GuestDisksDialog.Edit, "scsi0"));
        var unfolded = window.Html;
        await window.ClickAsync("Options");

        Assert.Multiple(() =>
        {
            Assert.That(Regex.Count(unfolded, "<dialog"), Is.EqualTo(1), "never a window from a window");
            Assert.That(unfolded.IndexOf("dialog-inline", StringComparison.Ordinal),
                Is.GreaterThan(unfolded.IndexOf("<code>scsi0</code>", StringComparison.Ordinal)).And.LessThan(unfolded.IndexOf("<code>ide2</code>", StringComparison.Ordinal)), "under its own disk");
            Assert.That(unfolded, Does.Not.Contain("Agrandir scsi0 de (Go)"), "one action at a time");
            Assert.That(window.Html, Does.Not.Contain("dialog-inline").And.Contain("Agrandir scsi0 de (Go)"), "the same button folds it back");
        });
    }

    [Test]
    public async Task NetworkWindow_WhenTheVmIsBusy_ShouldGreyOutEveryAction()
    {
        var (window, _) = await RenderAsync<GuestNetworksDialog>(new() { ["Guest"] = Guest(10), ["Datacenter"] = _Labo });
        await using var shown = window;
        string[] actions = ["Modifier", "Débrancher", "Retirer", "Ajouter une carte réseau", "PCI/USB"];
        foreach (var action in actions)
            Assert.That(window.DisabledButtons(action), Is.EqualTo(new[] { false }), action);
        await window.SetParametersAsync(new Dictionary<string, object> { ["Guest"] = Guest(10), ["Datacenter"] = _Labo, ["Why"] = "Arrêt en cours" });
        foreach (var action in actions)
            Assert.That(window.DisabledButtons(action), Is.EqualTo(new[] { true }), action);
        Assert.That(window.Html, Does.Contain("Arrêt en cours"));
    }
}
