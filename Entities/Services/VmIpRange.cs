using System.Globalization;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     Range of VM IPs, as the last number ("from" and "to" in Settings, 2 to 254 by default): New VM, Clone and Relocate only
///     offer and accept those. An end before the start counts as the start.
/// </summary>
public readonly record struct VmIpRange(int From, int To)
{
    /// <summary>The whole usable range of a /24 (.0 network, .1 usually the gateway, .255 broadcast): default setting.</summary>
    public static readonly VmIpRange Default = new(2, 254);

    /// <summary>Range read from Settings; an end before the start is brought back to the start.</summary>
    public static VmIpRange Of(long from, long to) => new((int)from, (int)Math.Max(from, to));

    /// <summary>Is this last number within the range (bounds included)?</summary>
    public bool Contains(int octet) => octet >= From && octet <= To;

    /// <summary>"From 2 to 254" (the configured range) if this last number is absent or outside the range, otherwise null.</summary>
    public string? Refusal(int? octet) =>
        octet is { } o && Contains(o) ? null : string.Format(CultureInfo.CurrentCulture, Messages.NewVm_Refusal_OctetRange, From, To);

    /// <summary>Last numbers of the range, ascending.</summary>
    public IEnumerable<int> Octets() => Enumerable.Range(From, Math.Max(0, To - From + 1));
}
