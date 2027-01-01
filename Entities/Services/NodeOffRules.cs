using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     What was read of a node seen offline. <paramref name="Answers" />: everything that still answers (addresses, management card), empty if
///     nothing does; <paramref name="Unproven" />: nothing answers, but nothing shows that this means "powered off".
/// </summary>
public sealed record NodeOffReading(IReadOnlyList<string> Answers, bool Unproven);

/// <summary>
///     Verdict on a node seen offline (pure core, tested): one answer is enough to say that it runs; silence only counts if the card says "off". A
///     node cut from the network is as silent as a node that is off, even where its neighbours answer: the person confirms it.
/// </summary>
public static class NodeOffRules
{
    /// <param name="network">Addresses and ports that answered.</param>
    /// <param name="card">Power according to its management card; unknown: no card, or unreadable.</param>
    public static NodeOffReading Read(IReadOnlyList<string> network, HostPowerState card)
    {
        ArgumentNullException.ThrowIfNull(network);
        // Powering on or off: not off yet, its VMs may still be running.
        IReadOnlyList<string> answers = card is HostPowerState.Unknown or HostPowerState.Off ? network : [.. network, Messages.NodeRemoval_Off_Card];
        return new NodeOffReading(answers, answers.Count == 0 && card != HostPowerState.Off);
    }
}
