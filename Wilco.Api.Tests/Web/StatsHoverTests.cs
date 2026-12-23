extern alias WilcoWeb;

using StatsHover = WilcoWeb::Wilco.Pages.Stats.StatsHover;

namespace Wilco.Api.Tests.Web;

/// <summary>Synchronized hover of the stats charts: the hovered time is shared, notifications are grouped by screen frame.</summary>
[TestFixture]
public sealed class StatsHoverTests
{
    private static readonly DateTimeOffset _T0 = new(2026, 11, 12, 8, 0, 0, TimeSpan.Zero);

    [Test]
    public async Task Set_WhenManyMovesInOneFrame_ShouldNotifyOnceWithTheLastTime()
    {
        var hover = new StatsHover();
        var chart = new object();
        var notified = 0;
        hover.Changed += () => Interlocked.Increment(ref notified);

        var flushed = NextChange(hover);
        for (var i = 0; i < 50; i++)
            hover.Set(_T0.AddMinutes(i), chart);
        await flushed;

        Assert.Multiple(() =>
        {
            Assert.That(notified, Is.EqualTo(1));
            Assert.That(hover.At, Is.EqualTo(_T0.AddMinutes(49)));
            Assert.That(hover.Source, Is.SameAs(chart));
        });
    }

    [Test]
    public async Task Clear_WhenAnotherChartTookOver_ShouldKeepTheTimeOfTheNewOne()
    {
        var hover = new StatsHover();
        object first = new(), second = new();

        var flushed = NextChange(hover);
        hover.Set(_T0, first);
        hover.Set(_T0.AddMinutes(3), second);
        hover.Clear(first);
        await flushed;
        Assert.That(hover.At, Is.EqualTo(_T0.AddMinutes(3)), "le graphique quitté ne vide pas celui qui a pris la main");

        flushed = NextChange(hover);
        hover.Clear(second);
        await flushed;
        Assert.Multiple(() =>
        {
            Assert.That(hover.At, Is.Null);
            Assert.That(hover.Source, Is.Null);
        });
    }

    [Test]
    public async Task Set_WhenSameTimeAndChart_ShouldNotNotifyAgain()
    {
        var hover = new StatsHover();
        var chart = new object();
        var notified = 0;
        hover.Changed += () => Interlocked.Increment(ref notified);

        var flushed = NextChange(hover);
        hover.Set(_T0, chart);
        await flushed;
        hover.Set(_T0, chart);

        Assert.That(notified, Is.EqualTo(1), "même heure et même graphique : rien n'est programmé, donc rien à attendre");
    }

    /// <summary>Task finished at the next hover notification (10 s at most): waits for the frame instead of a fixed delay.</summary>
    private static Task NextChange(StatsHover hover)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        hover.Changed += () => done.TrySetResult();
        return done.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }
}
