using System.Globalization;
using System.Net.Sockets;
using Entities.Resources;
using Entities.Services;

namespace Entities.Validation;

public static partial class ProxmoxValidator
{
    /// <summary>
    ///     Address of a node on the second corosync link ("Add the link" window, revalidated by the API): an IPv4, in the chosen network,
    ///     neither that of a link 0, nor that of another node. Null if it passes.
    /// </summary>
    public static string? CorosyncLinkAddress(string? value, string network, IEnumerable<string> link0, IEnumerable<string> others)
    {
        ArgumentNullException.ThrowIfNull(link0);
        ArgumentNullException.ThrowIfNull(others);
        if (NetworkAddress.Ip(value) is not { AddressFamily: AddressFamily.InterNetwork } ip)
            return Messages.Validation_CorosyncAddress;
        if (!NetworkAddress.TryParse(network, out _, out var subnet) || !subnet.Contains(ip))
            return string.Format(CultureInfo.CurrentCulture, Messages.Validation_CorosyncOutside, network);
        var text = ip.ToString();
        if (link0.Any(a => NetworkAddress.Ip(a)?.ToString() == text))
            return Messages.Validation_CorosyncLink0;
        return others.Any(a => NetworkAddress.Ip(a)?.ToString() == text) ? Messages.Validation_CorosyncTaken : null;
    }

    /// <summary>
    ///     New address of a node on a link 1 to 7 ("Change the link" window, revalidated by the API): an IPv4 or IPv6, neither that of a
    ///     link 0, nor that of another node or another link. Null if it passes.
    /// </summary>
    public static string? CorosyncEditAddress(string? value, IEnumerable<string> link0, IEnumerable<string> others)
    {
        ArgumentNullException.ThrowIfNull(link0);
        ArgumentNullException.ThrowIfNull(others);
        if (NetworkAddress.Ip(value) is not { AddressFamily: AddressFamily.InterNetwork or AddressFamily.InterNetworkV6 } ip)
            return Messages.Validation_CorosyncAddress;
        var text = ip.ToString();
        if (link0.Any(a => NetworkAddress.Ip(a)?.ToString() == text))
            return Messages.Validation_CorosyncLink0;
        return others.Any(a => NetworkAddress.Ip(a)?.ToString() == text) ? Messages.Validation_CorosyncTaken : null;
    }

    /// <summary>knet priority of a link: 0 to 255 (lower = used last). Null if it passes.</summary>
    public static string? CorosyncPriority(int? value) => value is null or >= 0 and <= 255 ? null : Messages.Validation_CorosyncPriority;
}
