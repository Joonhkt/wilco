using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Stalled Windows installation: Setup waiting on screen no longer writes to its disk, the step fails without waiting for the maximum duration.</summary>
[TestFixture]
public sealed class WindowsInstallWatchTests
{
    private const long Mb = 1024 * 1024;
    private static readonly DateTimeOffset _T0 = new(2026, 11, 6, 12, 0, 0, TimeSpan.Zero);

    private static WindowsInstallWatch Watch() => new(TimeSpan.FromMinutes(20), 50 * Mb);

    [Test]
    public void Observe_WhenDiskWritesStopForTheWindow_ShouldReportIdle()
    {
        var watch = Watch();
        Assert.That(watch.Observe(_T0, 4000 * Mb), Is.False);
        Assert.That(watch.Observe(_T0.AddMinutes(19), 4010 * Mb), Is.False);
        Assert.That(watch.Observe(_T0.AddMinutes(20), 4020 * Mb), Is.True);
    }

    [Test]
    public void Observe_WhenSetupKeepsWriting_ShouldNeverReportIdle()
    {
        var watch = Watch();
        for (var minute = 0; minute <= 120; minute++)
            Assert.That(watch.Observe(_T0.AddMinutes(minute), minute * 60 * Mb), Is.False);
    }

    [Test]
    public void Observe_WhenWritesResumeBeforeTheWindow_ShouldRestartTheWindow()
    {
        var watch = Watch();
        watch.Observe(_T0, 0);
        Assert.That(watch.Observe(_T0.AddMinutes(15), 60 * Mb), Is.False);
        Assert.That(watch.Observe(_T0.AddMinutes(30), 61 * Mb), Is.False);
        Assert.That(watch.Observe(_T0.AddMinutes(35), 62 * Mb), Is.True);
    }

    [Test]
    public void Observe_WhenCounterGoesBackOrIsMissing_ShouldRestartTheWindow()
    {
        var watch = Watch();
        watch.Observe(_T0, 900 * Mb);
        Assert.That(watch.Observe(_T0.AddMinutes(10), 5 * Mb), Is.False);
        Assert.That(watch.Observe(_T0.AddMinutes(25), null), Is.False);
        Assert.That(watch.Observe(_T0.AddMinutes(26), 5 * Mb), Is.False);
        Assert.That(watch.Observe(_T0.AddMinutes(46), 5 * Mb), Is.True);
    }

    [Test]
    public void Observe_WhenWindowIsZero_ShouldNeverReportIdle()
    {
        var watch = new WindowsInstallWatch(TimeSpan.Zero, 50 * Mb);
        watch.Observe(_T0, 1);
        Assert.That(watch.Observe(_T0.AddHours(5), 1), Is.False);
    }
}
