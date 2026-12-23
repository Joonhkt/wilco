using System.Diagnostics;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Auth;
using Wilco.Api.Services;
using Wilco.Api.Tests.Integration;

namespace Wilco.Api.Tests.Support;

/// <summary>
///     Adjustable clock of an API shared by a whole class: real time by default, accelerated by a test (<see cref="Speed" />) and reset to 1
///     at the next test. The time never goes backwards on a speed change; a timer keeps the speed at its creation.
/// </summary>
internal sealed class ScalableTimeProvider : TimeProvider
{
    private readonly Lock _Gate = new();
    private DateTimeOffset _Origin = DateTimeOffset.UtcNow;
    private long _OriginTicks = Stopwatch.GetTimestamp();
    private double _Speed = 1;

    public double Speed
    {
        get
        {
            lock (_Gate)
                return _Speed;
        }
        set
        {
            lock (_Gate)
            {
                _Origin = Now();
                _OriginTicks = Stopwatch.GetTimestamp();
                _Speed = value;
            }
        }
    }

    /// <summary>Advances the time at once ("the time has come" without waiting for it); running timers are not advanced by it.</summary>
    public void Advance(TimeSpan by)
    {
        lock (_Gate)
            _Origin += by;
    }

    /// <summary>Back to the real time of day, real speed: at the start of each test.</summary>
    public void Reset()
    {
        lock (_Gate)
        {
            _Origin = DateTimeOffset.UtcNow;
            _OriginTicks = Stopwatch.GetTimestamp();
            _Speed = 1;
        }
    }

    public override DateTimeOffset GetUtcNow()
    {
        lock (_Gate)
            return Now();
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var speed = Speed;
        return System.CreateTimer(callback, state, Scale(dueTime, speed), Scale(period, speed));
    }

    private DateTimeOffset Now() => _Origin + Stopwatch.GetElapsedTime(_OriginTicks) * _Speed;

    private static TimeSpan Scale(TimeSpan value, double speed) =>
        value == Timeout.InfiniteTimeSpan || value <= TimeSpan.Zero || speed <= 1 ? value : value / speed;
}

/// <summary>Reset of an API shared by a class ([OneTimeSetUp]) between two tests.</summary>
internal static class SharedApiHost
{
    /// <summary>
    ///     Jobs of the previous test still running interrupted and awaited (otherwise they would write into the reset database), then
    ///     <see cref="ApiFactory.ResetAsync" />: database, fake Proxmox, simulated network and starting settings.
    /// </summary>
    public static async Task ResetSharedAsync(this ApiFactory factory, WebApplicationFactory<Program>? host = null)
    {
        var jobs = (host ?? factory).Services.GetRequiredService<IJobRunner>();
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (jobs.GetRecent().Where(j => !j.IsFinished).ToList() is { Count: > 0 } running && DateTime.UtcNow < deadline)
        {
            foreach (var job in running)
                await jobs.CancelAsync(job.Id, AppUser.System);
            await Task.Delay(50);
        }

        await factory.ResetAsync(host);
    }
}
