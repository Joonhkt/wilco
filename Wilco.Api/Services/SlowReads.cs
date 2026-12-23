using Entities.Models;
using Entities.Resources;
using Entities.Settings;
using Wilco.Api.Data;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>
///     Read of a datacenter within a read covering several (home, Inventory, reports, MCP): beyond the "Wait for a datacenter
///     before calling it slow" parameter, it is returned without it ("slow, not read") and the others are displayed without waiting for it.
///     Reads only: a write never goes through here, it keeps the timeout of a call.
/// </summary>
internal static class SlowReads
{
    /// <summary>Code of the "slow, not read" error.</summary>
    public const string Code = "PROXMOX_SLOW";

    public static TimeSpan Limit(ISettingsService settings) => TimeSpan.FromSeconds(Math.Max(1, settings.GetInteger(ProxmoxSettings.SlowSeconds)));

    /// <summary>"slow, not read" message of a datacenter (or a PBS) not read in time.</summary>
    public static string Message(DatacenterRecord datacenter, TimeSpan limit) =>
        F(Messages.Error_Proxmox_Slow, datacenter.Name, (int)limit.TotalSeconds);

    public static ErrorDetail Error(DatacenterRecord datacenter, TimeSpan limit) => new() { Code = Code, Message = Message(datacenter, limit) };

    /// <summary>
    ///     <paramref name="read" /> if it finishes before <paramref name="limit" /> (its failure is passed up as is), otherwise (false, default). With
    ///     <paramref name="keepReading" />, the read continues in the background, without the caller's token (it fills its memory: the datacenter
    ///     appears on the next read); otherwise it is cut.
    /// </summary>
    public static async Task<(bool Read, T? Value)> WithinAsync<T>(Func<CancellationToken, Task<T>> read, TimeSpan limit, TimeProvider time,
        bool keepReading, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(read);
        ArgumentNullException.ThrowIfNull(time);
        var cut = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var timer = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var reading = read(keepReading ? CancellationToken.None : cut.Token);
        var waited = Task.Delay(limit, time, timer.Token);
        if (await Task.WhenAny(reading, waited) == reading)
        {
            await timer.CancelAsync();
            cut.Dispose();
            return (true, await reading);
        }

        if (!keepReading)
            await cut.CancelAsync();
        // End of the read left in the background: its failure is observed (never an unobserved exception), its token released.
        _ = reading.ContinueWith(static (task, state) =>
        {
            _ = task.Exception;
            ((CancellationTokenSource)state!).Dispose();
        }, cut, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        ct.ThrowIfCancellationRequested();
        return (false, default);
    }
}
