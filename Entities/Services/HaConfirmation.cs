using Entities.Models;

namespace Entities.Services;

/// <summary>
///     What the page expects from Proxmox after an HA change: the API returns as soon as the configuration is written, but the HA manager
///     (crm) only changes the resource state a few seconds later. As long as the state read again is not the requested one, the tile and the
///     window do not show the old state as if it were the right one: "running".
/// </summary>
/// <param name="Managed">The VM must be under HA (false: removal).</param>
/// <param name="State">Expected resource state (started, stopped, ignored, disabled); null for a removal.</param>
/// <param name="Group">Expected group; null: left as is, empty: none.</param>
/// <param name="Since">Time of the change.</param>
public sealed record HaExpectation(bool Managed, string? State, string? Group, DateTimeOffset Since);

public static class HaConfirmation
{
    public static HaExpectation ForSet(HaRequest request, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(request);
        return new HaExpectation(true, request.State.ToString().ToLowerInvariant(), request.Group, now);
    }

    public static HaExpectation ForRemove(DateTimeOffset now) => new(false, null, null, now);

    /// <summary>
    ///     Is the state read again the requested one? "error" ends the wait too: Proxmox has answered, the tile says what it says. A transient
    ///     state (request_stop, migrate, freeze…) is not a confirmation.
    /// </summary>
    public static bool Confirmed(HaExpectation expected, bool managed, string? state, string? group)
    {
        ArgumentNullException.ThrowIfNull(expected);
        if (!expected.Managed)
            return !managed && string.IsNullOrEmpty(state);
        if (!managed)
            return false;
        var stateOk = state is "error" || string.Equals(state, expected.State, StringComparison.Ordinal);
        var groupOk = expected.Group is null || string.Equals(group ?? "", expected.Group, StringComparison.Ordinal);
        return stateOk && groupOk;
    }

    /// <summary>Longest wait before showing what Proxmox says, confirmed or not: 15 reloads, at least 30 s.</summary>
    public static TimeSpan Timeout(int pollSeconds) => TimeSpan.FromSeconds(Math.Max(30, Math.Max(1, pollSeconds) * 15));

    public static bool Expired(HaExpectation expected, DateTimeOffset now, int pollSeconds)
    {
        ArgumentNullException.ThrowIfNull(expected);
        return now - expected.Since >= Timeout(pollSeconds);
    }
}
