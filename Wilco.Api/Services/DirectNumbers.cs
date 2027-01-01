using System.Collections.Concurrent;
using Entities.Services;

namespace Wilco.Api.Services;

/// <summary>
///     Operation numbers of a request that acts without a job. An arming by passkey is judged by number: the number is reserved before the first order
///     of the action and shared by its orders. A refusal or a missing answer ends it, and so does the audit entry of the action, which takes it: what
///     comes after is another operation, under another number.
/// </summary>
internal sealed class DirectNumbers
{
    private readonly ConcurrentDictionary<(int Datacenter, string Code), Task<string?>> _Reserved = new();

    /// <summary>Numbers closed by their order, waiting only for the entry that tells what happened.</summary>
    private readonly ConcurrentDictionary<(int Datacenter, string Code), string> _Closed = new();

    /// <summary>
    ///     Number of the order: among the actions it can be a call of (<paramref name="codes" />, most precise first), the one already numbered here,
    ///     otherwise the first.
    /// </summary>
    public Task<string?> GetAsync(int datacenter, IReadOnlyList<string> codes, Func<string, Task<string?>> reserve)
    {
        var key = (datacenter, codes.FirstOrDefault(c => _Reserved.ContainsKey((datacenter, c))) ?? codes[0]);
        return _Reserved.GetOrAdd(key, k =>
        {
            _Closed.TryRemove(k, out _);
            return reserve(k.Code);
        });
    }

    /// <summary>The order that carried this number was refused, or left without an answer: no other one leaves with it.</summary>
    public void Close(string number)
    {
        foreach (var (key, reserved) in _Reserved)
            if (reserved.IsCompletedSuccessfully && reserved.Result == number && _Reserved.TryRemove(key, out _))
                _Closed[key] = number;
    }

    /// <summary>Number for the audit entry of the action, never given again; null if none was reserved.</summary>
    public async Task<string?> TakeAsync(int datacenter, OperationCode? code)
    {
        if (code?.ToString() is not { } known)
            return null;
        return _Reserved.TryRemove((datacenter, known), out var number) ? await number
            : _Closed.TryRemove((datacenter, known), out var closed) ? closed : null;
    }
}
