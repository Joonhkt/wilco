extern alias WilcoWeb;

using System.Globalization;
using Entities.Interfaces;
using Entities.Models;
using Entities.Services;
using ClusterRrd = WilcoWeb::Wilco.Pages.Stats.ClusterRrd;
using GuestStats = WilcoWeb::Wilco.Pages.Stats.GuestStats;
using NodeStats = WilcoWeb::Wilco.Pages.Stats.NodeStats;
using StatsCard = WilcoWeb::Wilco.Pages.Stats.StatsCard;
using StatsSlideKind = WilcoWeb::Wilco.Pages.Stats.StatsSlideKind;
using StatsSlideRequest = WilcoWeb::Wilco.Pages.Stats.StatsSlideRequest;

using Wilco.Api.Tests.FakePve;

namespace Wilco.Api.Tests.Web;

/// <summary>Cards of the stats pages of a VM and a host: order, titles, big figure, curves and scale, frozen by these tests.</summary>
[TestFixture]
public sealed class StatsPagesBuildTests
{
    private static readonly DateTimeOffset _T0 = new(2026, 11, 10, 8, 0, 0, TimeSpan.Zero);

    // The ↗ arrow of every tile is a link to a stats page, the panel carries its link: no object without a page.
    [Test]
    public void PageHref_WhenAnyKind_ShouldGiveItsStatsPage()
    {
        foreach (var kind in Enum.GetValues<StatsSlideKind>())
        {
            var request = new StatsSlideRequest(kind, "dc1", "nom", "cpu") { Node = "pve1", VmId = 100 };
            Assert.That(request.PageHref("day"), Does.StartWith("/datacenters/").And.Contain("/stats").And.Not.Contain("/stats/stats").And.Contain("m=cpu"), kind.ToString());
            Assert.That(request.PageHref("week", solo: true), Does.Contain("t=week").And.Contain(StatsRules.SoloParameter), kind.ToString());
        }
    }

    // Datacenter stats page: an unreadable node is named separately, the others keep their curve; the title is never the identifier.
    [Test]
    public async Task ClusterRead_WhenOneNodeIsUnreadable_ShouldNameItAndKeepTheOthersLines()
    {
        var api = Substitute.For<IProxmoxApiClient>();
        api.GetNodeRrdAsync("dc", "pve1", "day", Arg.Any<CancellationToken>()).Returns(ApiResponse<IReadOnlyList<NodeRrdPointDto>>.Ok(
            [new NodeRrdPointDto { Time = _T0, Cpu = 0.2, MemUsed = 4, MemTotal = 8 }, new NodeRrdPointDto { Time = _T0.AddMinutes(1), Cpu = 0.3, MemUsed = 6, MemTotal = 8 }]));
        api.GetNodeRrdAsync("dc", "pve2", "day", Arg.Any<CancellationToken>()).Returns(ApiResponse<IReadOnlyList<NodeRrdPointDto>>.Fail("conflict", "hors ligne"));

        var read = await ClusterRrd.ReadAsync(api, "dc", ["pve1", "pve2"], "day", CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(read.Unread, Is.EqualTo(new[] { "pve2" }));
            Assert.That(read.Error, Is.Null);
            Assert.That(read.Cards.Select(c => c.Metric), Is.EqualTo(new[] { "cpu", "ram" }));
            Assert.That(read.Cards[1].Series.Select(s => s.Label), Is.EqualTo(new[] { "pve1" }));
            Assert.That(read.Cards[1].Series[0].Values, Is.EqualTo(new double?[] { 0.5, 0.75 }));
            Assert.That(ClusterRrd.DisplayName(null, null), Is.EqualTo("Datacenter"), "jamais l'identifiant");
            Assert.That(ClusterRrd.DisplayName("Paris", "Lyon"), Is.EqualTo("Paris"));
            Assert.That(ClusterRrd.DisplayName(null, "Lyon"), Is.EqualTo("Lyon"));
        });
    }

    [Test]
    public void GuestBuild_WhenAVmIsRead_ShouldGiveItsCardsInOrder()
    {
        IReadOnlyList<RrdPoint> points =
        [
            new() { Time = _T0, Cpu = 0.1, PressureCpu = 0.01, MemUsed = 1, MemTotal = 2, DiskRead = 100, DiskWrite = 1.3e6, NetIn = 10, NetOut = 20 },
            new() { Time = _T0.AddMinutes(1), Cpu = 0.25, PressureCpu = 0.02, MemUsed = 1.5, MemTotal = 2, DiskRead = 200, DiskWrite = null, NetIn = 30, NetOut = 5 }
        ];
        var guest = new GuestSummary { DatacenterId = "dc", DatacenterName = "Labo", VmId = 217, Name = "guac-demo", CpuCores = 2 };

        var cards = GuestStats.Build(points, guest);

        Assert.Multiple(() =>
        {
            Assert.That(cards.Select(c => c.Metric), Is.EqualTo(new[] { "cpu", "cpu-pressure", "ram", "disk", "net" }));
            Assert.That(Text(cards[0]), Is.EqualTo($"CPU|2 vCPU|bi-cpu|{StatsRules.Headline("cpu", 0.25)}|CPU:0:0.1;0.25|1|{DisplayFormat.CompactPercent(0.5)}"));
            Assert.That(Text(cards[1]), Is.EqualTo($"Pression CPU|attente d'un cœur|bi-speedometer2|{StatsRules.Headline("cpu-pressure", 0.02)}|pression:0:0.01;0.02|1|{DisplayFormat.CompactPercent(0.5)}"));
            Assert.That(Text(cards[2]), Is.EqualTo($"RAM|{DisplayFormat.Bytes(1)} sur {DisplayFormat.Bytes(2)}|bi-memory|{StatsRules.Headline("ram", 0.75)}|RAM:0:0.5;0.75|1|{DisplayFormat.CompactPercent(0.5)}"));
            Assert.That(Text(cards[3]), Is.EqualTo($"Disque|lecture et écriture|bi-device-hdd|↓ {LiveFormat.Rate(200)} ↑ {LiveFormat.Rate(1.3e6)}|lecture:0:100;200,écriture:1:1300000;|{2 * 1024 * 1024}|{LiveFormat.Rate(0.5)}"));
            Assert.That(Text(cards[4]), Is.EqualTo($"Réseau|toutes les cartes|bi-diagram-3|↓ {LiveFormat.Rate(30)} ↑ {LiveFormat.Rate(5)}|entrant:0:10;30,sortant:1:20;5|50|{LiveFormat.Rate(0.5)}"));
        });
    }

    [Test]
    public void GuestBuild_WhenNothingIsRead_ShouldShowDashesAndNoPressureCard()
    {
        var cards = GuestStats.Build([], null);

        Assert.Multiple(() =>
        {
            Assert.That(cards.Select(c => c.Metric), Is.EqualTo(new[] { "cpu", "ram", "disk", "net" }));
            Assert.That(cards.Select(c => c.Current), Is.EqualTo(new[] { "—", "—", "↓ — ↑ —", "↓ — ↑ —" }));
            Assert.That(cards.Select(c => c.Subtitle).Take(2), Is.All.Empty);
            Assert.That(cards.Select(c => c.Top), Is.All.EqualTo(1));
        });
    }

    [Test]
    public void NodeBuild_WhenAHostIsRead_ShouldGiveItsCardsInOrder()
    {
        IReadOnlyList<NodeRrdPointDto> points =
        [
            new() { Time = _T0, Cpu = 0.2, IoWait = 0.01, LoadAverage = 1.5, MemUsed = 4, MemTotal = 8, SwapUsed = 0, SwapTotal = 0, RootUsed = 1, RootTotal = 4, NetIn = 1.3e6, NetOut = 100 },
            new() { Time = _T0.AddMinutes(1), Cpu = 0.22, IoWait = 0.02, LoadAverage = 1.65, MemUsed = 6, MemTotal = 8, SwapUsed = 0, SwapTotal = 0, RootUsed = 2, RootTotal = 4, NetIn = 1.6e6, NetOut = 200 }
        ];

        var cards = NodeStats.Build(points, 8);

        Assert.Multiple(() =>
        {
            Assert.That(cards.Select(c => c.Metric), Is.EqualTo(new[] { "cpu", "load", "ram", "swap", "root", "net" }));
            Assert.That(Text(cards[0]), Is.EqualTo($"CPU et attente E/S|8 threads|bi-cpu|{StatsRules.Headline("cpu", 0.22)}|CPU:0:0.2;0.22,attente E/S:1:0.01;0.02|1|{DisplayFormat.CompactPercent(0.5)}"));
            Assert.That(Text(cards[1]), Is.EqualTo($"Charge système|moyenne sur 1 minute, 8 threads|bi-graph-up|{1.65.ToString("0.##", CultureInfo.CurrentCulture)}|charge:0:1.5;1.65|8|{0.5.ToString("0.##", CultureInfo.CurrentCulture)}"));
            Assert.That(Text(cards[2]), Is.EqualTo($"RAM|{DisplayFormat.Bytes(6)} sur {DisplayFormat.Bytes(8)}|bi-memory|{StatsRules.Headline("ram", 0.75)}|RAM:0:0.5;0.75|1|{DisplayFormat.CompactPercent(0.5)}"));
            Assert.That(Text(cards[3]), Is.EqualTo($"Swap|pas de swap|bi-arrow-left-right|—|Swap:0:;|1|{DisplayFormat.CompactPercent(0.5)}"));
            Assert.That(Text(cards[4]), Is.EqualTo($"Disque système|racine /, {DisplayFormat.Bytes(2)} sur {DisplayFormat.Bytes(4)}|bi-device-hdd|{StatsRules.Headline("root", 0.5)}|disque:0:0.25;0.5|1|{DisplayFormat.CompactPercent(0.5)}"));
            Assert.That(Text(cards[5]), Is.EqualTo($"Réseau|trafic de l'hôte|bi-diagram-3|↓ {LiveFormat.Rate(1.6e6)} ↑ {LiveFormat.Rate(200)}|entrant:0:1300000;1600000,sortant:1:100;200|{2 * 1024 * 1024}|{LiveFormat.Rate(0.5)}"));
        });
    }

    [Test]
    public void NodeBuild_WhenTheLoadExceedsTheThreads_ShouldRoundTheScaleUp()
    {
        IReadOnlyList<NodeRrdPointDto> points = [new() { Time = _T0, LoadAverage = 13, PressureCpu = 0.1, PressureMemory = 0.2, PressureIo = 0.3 }];

        var cards = NodeStats.Build(points, 8);

        Assert.Multiple(() =>
        {
            Assert.That(cards.Select(c => c.Metric), Is.EqualTo(new[] { "cpu", "load", "cpu-pressure", "ram", "swap", "memory-pressure", "root", "io-pressure", "net" }));
            Assert.That(cards[1].Top, Is.EqualTo(20));
            Assert.That(cards[5].Title + "|" + cards[5].Subtitle, Is.EqualTo("Pression mémoire|attente de RAM"));
            Assert.That(cards[7].Title + "|" + cards[7].Subtitle, Is.EqualTo("Pression E/S|attente du disque"));
        });
    }

    [Test]
    public void Build_WhenACardShowsOneFigure_ShouldKeepItBesideTheTitle()
    {
        IReadOnlyList<NodeRrdPointDto> node = [new() { Time = _T0, Cpu = 0.2, IoWait = 0.01, NetIn = 10, NetOut = 20 }];
        IReadOnlyList<RrdPoint> guest = [new() { Time = _T0, Cpu = 0.1, DiskRead = 1, DiskWrite = 2, NetIn = 3, NetOut = 4 }];

        var host = NodeStats.Build(node, 8);

        Assert.Multiple(() =>
        {
            // "CPU and I/O wait": two curves but a single big figure, at the top right like its neighbours; only throughputs (↓ ↑) go under the title.
            Assert.That(host.Where(c => c.Paired).Select(c => c.Metric), Is.EqualTo(new[] { "net" }));
            Assert.That(host[0].Leading(1).Paired, Is.False);
            Assert.That(GuestStats.Build(guest, null).Where(c => c.Paired).Select(c => c.Metric), Is.EqualTo(new[] { "disk", "net" }));
            Assert.That(ReadSource(Path.Combine(DemoCompose.Root, "Wilco.Web", "Pages", "Stats", "StatsCardBody.razor")),
                Does.Contain("""@(Card.Paired ? "stats-current-multi" : "")"""));
        });
    }

    /// <summary>A card in one line: title, subtitle, icon, big figure, curves (name, hue, values), top of scale, format of 0.5.</summary>
    private static string Text(StatsCard card) => string.Join('|', card.Title, card.Subtitle, card.Icon, card.Current,
        string.Join(',', card.Series.Select(s => $"{s.Label}:{s.Tone}:{string.Join(';', s.Values.Select(v => v?.ToString(CultureInfo.InvariantCulture)))}")),
        card.Top.ToString(CultureInfo.InvariantCulture), card.AxisFormat(0.5) == card.Format(0.5) ? card.Format(0.5) : "formats différents");
}
