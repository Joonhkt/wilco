using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Services;

/// <summary>
///     Arming codes requested in an MCP client, shown in the person's bell (by mail and in the bell,
///     not Teams): in memory only, for the lifetime of the code; never in the database, never in the audit or a log. Read only by the
///     signed-in person (<see cref="BellViewer.OwnSession" />): a key that could read the bell would give the code to the model.
/// </summary>
internal sealed class BellNotices(TimeProvider time)
{
    private sealed record Notice(string OwnerId, string Id, string Code, string What, int Seconds, DateTimeOffset At, DateTimeOffset ExpiresAt);

    private readonly List<Notice> _Notices = [];
    private readonly Lock _Lock = new();

    /// <summary>A code for this person, for up to <paramref name="seconds" /> seconds.</summary>
    public void AddArmingCode(string ownerId, string code, string what, int seconds)
    {
        var now = time.GetUtcNow();
        lock (_Lock)
        {
            _Notices.RemoveAll(n => n.ExpiresAt <= now);
            _Notices.Add(new Notice(ownerId, Guid.NewGuid().ToString("N"), code, what, seconds, now, now.AddSeconds(seconds)));
        }
    }

    /// <summary>The code, removed: it has been used, or it has no attempt left.</summary>
    public void RemoveCode(string ownerId, string code)
    {
        lock (_Lock)
            _Notices.RemoveAll(n => n.OwnerId == ownerId && n.Code == code);
    }

    /// <summary>The lines of this person only, those whose code is still valid.</summary>
    public IReadOnlyList<BellItemDto> For(string ownerId)
    {
        var now = time.GetUtcNow();
        lock (_Lock)
            return [.. _Notices.Where(n => n.OwnerId == ownerId && n.ExpiresAt > now)
                .Select(n => BellRules.FromArmingCode(n.Id, n.Code, n.What, (int)Math.Max(1, (n.ExpiresAt - now).TotalSeconds), n.At))];
    }
}
