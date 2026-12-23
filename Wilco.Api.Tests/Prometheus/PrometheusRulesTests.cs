using Entities.Models;
using Wilco.Api.Modules.Prometheus;

namespace Wilco.Api.Tests.Prometheus;

[TestFixture]
public sealed class PrometheusRulesTests
{
    private static readonly DateTimeOffset _Now = new(2026, 11, 3, 10, 7, 33, TimeSpan.Zero);

    [TestCase("hour", 3600, 15)]
    [TestCase("day", 86400, 120)]
    [TestCase("week", 604800, 600)]
    [TestCase("month", 2592000, 1800)]
    [TestCase("year", 31536000, 21600)]
    public void Window_WhenKnownTimeframe_ShouldGiveFinerStepThanProxmoxAndAlignedEnd(string timeframe, long seconds, int step)
    {
        var window = PrometheusRules.Window(timeframe, _Now)!.Value;

        Assert.Multiple(() =>
        {
            Assert.That(window.Step, Is.EqualTo(step));
            Assert.That(window.End - window.Start, Is.EqualTo(seconds));
            Assert.That(window.End % step, Is.Zero);
            Assert.That(window.End, Is.LessThanOrEqualTo(_Now.ToUnixTimeSeconds()));
            Assert.That(seconds / step, Is.GreaterThan(70), "plus de points que les 70 de Proxmox");
        });
    }

    [Test]
    public void Window_WhenUnknownTimeframe_ShouldBeNull() => Assert.That(PrometheusRules.Window("decade", _Now), Is.Null);

    [Test]
    public void Queries_WhenQemuGuest_ShouldUseIdLabelAndRateOnCounters()
    {
        var queries = PrometheusRules.Queries("qemu/100", "", 120, false);

        Assert.Multiple(() =>
        {
            Assert.That(queries["cpu"], Is.EqualTo("max(pve_cpu_usage_ratio{id=\"qemu/100\"})"));
            Assert.That(queries["memUsed"], Does.Contain("pve_memory_usage_bytes"));
            Assert.That(queries["memTotal"], Does.Contain("pve_memory_size_bytes"));
            Assert.That(queries["netIn"], Is.EqualTo("max(rate(pve_network_receive_bytes{id=\"qemu/100\"}[120s]))"));
            Assert.That(queries["netOut"], Does.Contain("pve_network_transmit_bytes"));
            Assert.That(queries["diskRead"], Does.Contain("rate(pve_disk_read_bytes"));
            Assert.That(queries["diskWrite"], Does.Contain("rate(pve_disk_write_bytes"));
        });
    }

    [Test]
    public void Queries_WhenShortStep_ShouldKeepRateWindowAtTwoScrapesAtLeast() =>
        Assert.That(PrometheusRules.Queries("lxc/7", "", 15, false)["netIn"], Does.Contain("[120s]"));

    [Test]
    public void Queries_WhenNode_ShouldReadRootDiskAndNoNetwork()
    {
        var queries = PrometheusRules.Queries("node/pve1", ",cluster=\"prod\"", 600, true);

        Assert.Multiple(() =>
        {
            Assert.That(queries["cpu"], Is.EqualTo("max(pve_cpu_usage_ratio{id=\"node/pve1\",cluster=\"prod\"})"));
            Assert.That(queries["rootUsed"], Does.Contain("pve_disk_usage_bytes"));
            Assert.That(queries.ContainsKey("netIn"), Is.False);
        });
    }

    [Test]
    public void Queries_WhenIdHasQuote_ShouldEscapeIt() =>
        Assert.That(PrometheusRules.Queries("node/a\"b", "", 60, true)["cpu"], Does.Contain("id=\"node/a\\\"b\""));

    [Test]
    public void Filter_WhenEmpty_ShouldAddNothing() => Assert.That(PrometheusRules.Filter("  ", "prod"), Is.Empty);

    [Test]
    public void Filter_WhenPlaceholder_ShouldInsertDatacenterId() =>
        Assert.That(PrometheusRules.Filter("cluster=\"{datacenter}\", job=~\"pve.*\"", "prod"), Is.EqualTo(",cluster=\"prod\", job=~\"pve.*\""));

    [TestCase("up")]
    [TestCase("cluster=prod")]
    [TestCase("cluster=\"a\"} or vector(1) #")]
    [TestCase("cluster=\"a\\\"\"")]
    [TestCase("1x=\"a\"")]
    public void Filter_WhenNotLabelMatchers_ShouldBeNull(string setting) => Assert.That(PrometheusRules.Filter(setting, "prod"), Is.Null);

    [Test]
    public void Filter_WhenDatacenterIdHasQuote_ShouldEscapeInsteadOfBreakingOut() =>
        Assert.That(PrometheusRules.Filter("cluster=\"{datacenter}\"", "a\"b"), Is.EqualTo(",cluster=\"a\\\"b\""));

    [TestCase("http://prometheus:9090", true)]
    [TestCase("https://prom.example.org/prefix/", true)]
    [TestCase("", false)]
    [TestCase("ftp://prom", false)]
    [TestCase("http://user:pass@prom", false)]
    [TestCase("http://prom/?x=1", false)]
    [TestCase("prom:9090", false)]
    public void BaseUrl_WhenSetting_ShouldAcceptOnlyPlainHttpAddress(string setting, bool valid) =>
        Assert.That(PrometheusRules.BaseUrl(setting) is not null, Is.EqualTo(valid));

    [Test]
    public void QueryRangeUrl_WhenPrefix_ShouldKeepPrefixAndEncodeQuery()
    {
        var url = PrometheusRules.QueryRangeUrl(new Uri("https://prom.example.org/prefix/"), "max(a{id=\"qemu/1\"})", new PromWindow(100, 200, 15));

        Assert.Multiple(() =>
        {
            Assert.That(url.AbsolutePath, Is.EqualTo("/prefix/api/v1/query_range"));
            Assert.That(url.Query, Does.Contain("start=100&end=200&step=15"));
            Assert.That(url.Query, Does.Contain("query=max%28a%7Bid%3D%22qemu%2F1%22%7D%29"));
        });
    }

    [Test]
    public void ParseMatrix_WhenSuccess_ShouldReadPointsAndSkipNonFiniteValues()
    {
        const string json = """{"status":"success","data":{"resultType":"matrix","result":[{"metric":{},"values":[[1700000000,"0.25"],[1700000015.5,"NaN"],[1700000030,"0.5"],[1700000045,"+Inf"]]}]}}""";

        var series = PrometheusRules.ParseMatrix(json);

        Assert.That(series, Has.Count.EqualTo(1));
        Assert.That(series[0].Points, Is.EqualTo(new[] { (1700000000L, 0.25), (1700000030L, 0.5) }));
    }

    [Test]
    public void ParseMatrix_WhenNoResult_ShouldGiveNoSeries() =>
        Assert.That(PrometheusRules.ParseMatrix("""{"status":"success","data":{"resultType":"matrix","result":[]}}"""), Is.Empty);

    [Test]
    public void ParseMatrix_WhenErrorStatus_ShouldThrowWithoutEchoingTheQuery()
    {
        var ex = Assert.Throws<PrometheusException>(() => PrometheusRules.ParseMatrix("""{"status":"error","errorType":"bad_data","error":"parse error in secret query"}"""))!;

        Assert.That(ex.Message, Does.Contain("bad_data").And.Not.Contain("secret"));
    }

    [TestCase("not json")]
    [TestCase("[]")]
    [TestCase("""{"status":"success","data":{"resultType":"vector","result":[]}}""")]
    [TestCase("""{"status":"success","data":{"resultType":"matrix","result":[{"values":[[1]]}]}}""")]
    public void ParseMatrix_WhenUnreadable_ShouldThrowPrometheusException(string json) =>
        Assert.Throws<PrometheusException>(() => PrometheusRules.ParseMatrix(json));

    [Test]
    public void GuestPoints_WhenSeries_ShouldAssemblePointsByInstantAndDropEmptyOnes()
    {
        var m = new PromMeasures(
            Cpu: Series((10, 0.1), (20, 0.2)), MemUsed: Series((10, 100), (20, 200), (30, 300)), MemTotal: Series((10, 1000), (20, 1000), (30, 1000)),
            NetIn: Series((20, 5)), NetOut: null, DiskRead: Series((10, 7)), DiskWrite: null);

        var points = PrometheusRules.GuestPoints(m);

        Assert.Multiple(() =>
        {
            Assert.That(points.Select(p => p.Time.ToUnixTimeSeconds()), Is.EqualTo(new long[] { 10, 20, 30 }));
            Assert.That(points[0].Cpu, Is.EqualTo(0.1));
            Assert.That(points[0].DiskRead, Is.EqualTo(7));
            Assert.That(points[1].NetIn, Is.EqualTo(5));
            Assert.That(points[2].Cpu, Is.Null);
            Assert.That(points[2].MemUsed, Is.EqualTo(300));
            Assert.That(points[0].NetOut, Is.Null);
        });
    }

    [Test]
    public void GuestPoints_WhenInstantHasOnlyNetwork_ShouldDropIt()
    {
        var points = PrometheusRules.GuestPoints(new PromMeasures(Series((10, 0.1)), null, null, Series((10, 1), (99, 2)), null, null, null));

        Assert.That(points.Select(p => p.Time.ToUnixTimeSeconds()), Is.EqualTo(new long[] { 10 }));
    }

    [Test]
    public void NodePoints_WhenSeries_ShouldGiveCpuMemoryAndRootDisk()
    {
        var points = PrometheusRules.NodePoints(new PromMeasures(Series((10, 0.3)), Series((10, 5)), Series((10, 50)), null, null, null, null, Series((10, 7)), Series((10, 70))));

        Assert.Multiple(() =>
        {
            Assert.That(points, Has.Count.EqualTo(1));
            Assert.That(points[0].Cpu, Is.EqualTo(0.3));
            Assert.That(points[0].MemTotal, Is.EqualTo(50));
            Assert.That(points[0].RootUsed, Is.EqualTo(7));
            Assert.That(points[0].IoWait, Is.Null);
        });
    }

    [Test]
    public void MergeNode_WhenProxmoxHasMoreFields_ShouldTakeNearestEarlierPointForMissingOnes()
    {
        var prom = new[] { Node(100, cpu: 0.5), Node(160, cpu: 0.6), Node(40, cpu: 0.1) };
        var pve = new[] { Node(60, cpu: 0.9, ioWait: 0.02, load: 1.5, netIn: 10), Node(120, cpu: 0.9, ioWait: 0.04, load: 2.5, netIn: 20) };

        var merged = PrometheusRules.MergeNode(prom, pve);

        Assert.Multiple(() =>
        {
            Assert.That(merged.Select(p => p.Time.ToUnixTimeSeconds()), Is.EqualTo(new long[] { 40, 100, 160 }));
            Assert.That(merged[0].IoWait, Is.Null, "avant le premier point de Proxmox");
            Assert.That(merged[1].IoWait, Is.EqualTo(0.02));
            Assert.That(merged[1].Cpu, Is.EqualTo(0.5), "le CPU reste celui de Prometheus");
            Assert.That(merged[2].IoWait, Is.EqualTo(0.04));
            Assert.That(merged[2].NetIn, Is.EqualTo(20));
        });
    }

    [Test]
    public void MergeNode_WhenProxmoxEmpty_ShouldKeepPrometheusPoints()
    {
        var prom = new[] { Node(1, cpu: 0.5) };

        Assert.That(PrometheusRules.MergeNode(prom, []), Is.SameAs(prom));
    }

    [TestCase(0, false)]
    [TestCase(1, false)]
    [TestCase(2, true)]
    public void Usable_WhenFewPoints_ShouldNeedTwoAtLeast(int points, bool usable) => Assert.That(PrometheusRules.Usable(points), Is.EqualTo(usable));

    private static PromSeries Series(params (long, double)[] points) => new(points);

    private static NodeRrdPointDto Node(long time, double? cpu = null, double? ioWait = null, double? load = null, double? netIn = null) =>
        new() { Time = DateTimeOffset.FromUnixTimeSeconds(time), Cpu = cpu, IoWait = ioWait, LoadAverage = load, NetIn = netIn };
}
