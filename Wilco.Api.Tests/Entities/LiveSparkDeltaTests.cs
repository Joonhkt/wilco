using System.Text;
using System.Text.Json;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     Live curves held by the browser: what is sent at each reading, the pause of a hidden tab, and the
///     measurement of a curve's traffic before and after.
/// </summary>
[TestFixture]
public sealed class LiveSparkDeltaTests
{
    private static readonly JsonSerializerOptions _Json = new(JsonSerializerDefaults.Web);

    private static readonly DateTimeOffset _T0 = new(2026, 11, 13, 9, 0, 0, TimeSpan.Zero);

    private static List<LivePoint> Series(int from, int count, Func<int, double?>? value = null) =>
        [.. Enumerable.Range(from, count).Select(i => new LivePoint(_T0.AddSeconds(i), value is null ? 0.2 + 0.6 * Math.Abs(Math.Sin(i / 7.0)) : value(i)))];

    [Test]
    public void Added_WhenANewSampleArrivesAndTheOldestLeaves_ShouldGiveTheNewPointOnly()
    {
        var sent = Series(0, 300);
        var current = Series(1, 300);

        Assert.That(LiveSparkDelta.Added(sent, current), Is.EqualTo(new[] { current[^1] }));
    }

    [Test]
    public void Added_WhenNothingChanged_ShouldGiveNothing() =>
        Assert.That(LiveSparkDelta.Added(Series(0, 10), Series(0, 10)), Is.Empty);

    [Test]
    public void Added_WhenTheSeriesIsNotTheSentOneFollowedByNewPoints_ShouldAskForEverything()
    {
        var sent = Series(10, 20);
        var replaced = Series(10, 21);
        replaced[5] = replaced[5] with { Value = 0.99 };

        Assert.Multiple(() =>
        {
            Assert.That(LiveSparkDelta.Added(sent, [.. Series(0, 10), .. Series(10, 21)]), Is.Null, "historique d'un abonnement fusionné devant");
            Assert.That(LiveSparkDelta.Added(sent, replaced), Is.Null, "relevé remplacé à la même heure");
            Assert.That(LiveSparkDelta.Added(sent, [.. Series(10, 5), .. Series(16, 20)]), Is.Null, "point retiré au milieu");
            Assert.That(LiveSparkDelta.Added(sent, [.. Series(31, 1), .. Series(30, 1)]), Is.Null, "ordre changé");
        });
    }

    [Test]
    public void Added_WhenNothingWasSentOrEverythingIsNewer_ShouldGiveTheWholeSeries()
    {
        var current = Series(100, 3);

        Assert.Multiple(() =>
        {
            Assert.That(LiveSparkDelta.Added([], current), Is.EqualTo(current));
            Assert.That(LiveSparkDelta.Added(Series(0, 10), current), Is.EqualTo(current), "trou plus long que la fenêtre");
        });
    }

    [Test]
    public void Redraw_WhenTheTabIsHidden_ShouldWaitEvenForADueOrUnreachableSample()
    {
        Assert.Multiple(() =>
        {
            Assert.That(LiveRhythm.Redraw(paused: true, due: true, reachable: true), Is.False);
            Assert.That(LiveRhythm.Redraw(paused: true, due: false, reachable: false), Is.False);
            Assert.That(LiveRhythm.Redraw(paused: false, due: true, reachable: true), Is.True);
            Assert.That(LiveRhythm.Redraw(paused: false, due: false, reachable: false), Is.True, "panne : dite aussitôt, comme avant");
            Assert.That(LiveRhythm.Redraw(paused: false, due: false, reachable: true), Is.False);
        });
    }

    [Test]
    public void NodeLast_WhenRead_ShouldEqualTheLastValueOfTheWholeSeries()
    {
        LiveSampleDto Sample(int s, double? cpu, bool reachable = true) => new()
        {
            DatacenterId = "dc", At = _T0.AddSeconds(s), Reachable = reachable,
            Nodes = cpu is null ? [] : [new LiveNodePoint("pve1", new LiveMeasures { Cpu = cpu })]
        };
        IReadOnlyList<LiveSampleDto>[] cases =
        [
            [Sample(0, 0.1), Sample(1, 0.2)],
            [Sample(0, 0.1), Sample(1, null)],
            [Sample(0, 0.1), Sample(1, 0.3, reachable: false)],
            []
        ];

        foreach (var samples in cases)
            Assert.That(LivePlot.NodeLast(samples, "pve1", m => m.Cpu), Is.EqualTo(LivePlot.Last(LivePlot.Node(samples, "pve1", m => m.Cpu))));
    }

    // Measurement: bytes sent to the browser for a small 5 min curve at a 1 s rhythm, CPU and I/O wait. Before:
    // the attributes rewritten entirely at each reading (d of the area, of the line and of the second line, data-xs, data-tips, aria-label).
    // After: the "push" message of the new point only, in JSON as Blazor sends it.
    [Test]
    public void Push_WhenASampleArrives_ShouldSendAtMostATenthOfTheFormerAttributes()
    {
        var window = TimeSpan.FromMinutes(5);
        var main = Series(0, 301);
        var second = Series(0, 301, i => 0.01 * (i % 5));
        var end = main[^1].At;
        var top = 1d;
        string Tip(LivePoint p) => $"{LiveFormat.Time(p.At)}~CPU {LiveFormat.Percent(p.Value!.Value)}~Attente E/S {LiveFormat.Percent(0.02)}";

        var trace = LivePlot.Trace(main, end, window, top, 100, 22);
        var shown = LivePlot.Shown(main, end, window);
        var before = new[]
        {
            trace.Area, trace.Line, LivePlot.Trace(second, end, window, top, 100, 22).Line, string.Join(',', trace.Xs.Select(LivePlot.Number)),
            string.Join('|', shown.Select(Tip)), "CPU sur 5 min, maintenant 42 %"
        }.Sum(Encoding.UTF8.GetByteCount);

        var push = new LiveSparkPush(end.ToUnixTimeMilliseconds(), (long)window.TotalMilliseconds, top, 22,
            LiveSparkDelta.Payload([main[^1]], Tip), LiveSparkDelta.Payload([second[^1]], null), "CPU sur 5 min, maintenant 42 %");
        var after = Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(push, _Json));

        TestContext.Out.WriteLine($"LiveSpark, 5 min à 1 s : avant {before} octets par relevé, après {after} octets ({100.0 * after / before:0.0} %)");
        Assert.That(after, Is.LessThanOrEqualTo(before / 10));
    }
}
