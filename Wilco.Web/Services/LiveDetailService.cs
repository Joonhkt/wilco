using Entities.Models;

namespace Wilco.Services;

/// <summary>
///     Detail window of the live charts to open: the followed object, its name, where it is ("Paris DC1 · pve-node-03"), and the
///     link to its page ("Open the node sheet") when you are not already there. <see cref="Threads" /> weights the CPU of a cluster.
/// </summary>
public sealed record LiveDetailRequest(LiveTarget Target, string Title, string? Where = null, string? Href = null, string? HrefLabel = null,
    IReadOnlyDictionary<string, int>? Threads = null);

/// <summary>Opens the detail window, one per circuit (<c>LiveDetailHost</c> in the layout): a clicked chart calls it.</summary>
internal sealed class LiveDetailService
{
    public event Func<LiveDetailRequest, Task>? Requested;

    public Task OpenAsync(LiveDetailRequest request) => Requested?.Invoke(request) ?? Task.CompletedTask;
}
