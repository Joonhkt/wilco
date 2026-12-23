using System.ComponentModel;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;
using Entities.Models;

namespace Wilco.Api.Services;

/// <summary>Wait for a node to come back, in order (PO): ping, then SSH, then Proxmox services.</summary>
internal enum NodeReturnStage
{
    Ping,
    Ssh,
    Proxmox
}

/// <summary>
///     Return of a restarted node (pure core, tested): common deadline for the three waits (ping, SSH, Proxmox services), TCP fallback when
///     ICMP is impossible from the container, checks of each wait, advice when the node stays stuck, card that can show
///     the server screen, image taken from its answer.
/// </summary>
internal static class NodeReturnRules
{
    /// <summary>Maximum size read from the SSH banner (RFC 4253: 255 bytes, CRLF included).</summary>
    public const int BannerMaxBytes = 255;

    /// <summary>Banner of an SSH server ("SSH-2.0-OpenSSH_9.2p1 Debian…").</summary>
    public static bool IsSshBanner(string? text) => text is not null && text.StartsWith("SSH-", StringComparison.Ordinal);

    /// <summary>TCP fallback of the ping: an accepted or refused connection (RST) proves that the host answers on the network.</summary>
    public static bool AnswersTcp(bool reached, bool refused) => reached || refused;

    /// <summary>
    ///     SSH back: banner received and, when the maintenance key is usable on this node (key installed, host key kept), connection
    ///     accepted by this key with the host key verified; without a usable key, the banner is enough.
    /// </summary>
    public static bool SshBack(bool banner, bool keyUsable, bool keyAccepted) => banner && (!keyUsable || keyAccepted);

    /// <summary>
    ///     Proxmox services back: pveproxy answers, node back in the cluster, quorum (a single node, without a cluster: null, accepted).
    /// </summary>
    public static bool ProxmoxBack(bool api, bool back, bool? quorate) => api && back && quorate != false;

    /// <summary>Wait where the node is stuck: the first one, in order, that has not passed; null: everything is back.</summary>
    public static NodeReturnStage? Stuck(bool ping, bool ssh, bool proxmox) =>
        !ping ? NodeReturnStage.Ping : !ssh ? NodeReturnStage.Ssh : !proxmox ? NodeReturnStage.Proxmox : null;

    /// <summary>
    ///     Advice for a node stuck for at least the delay of its wait: no ping, power and cables; ping without SSH, the IPMI;
    ///     SSH without Proxmox, the shell. Before the delay, or nothing stuck: none.
    /// </summary>
    public static NodeReturnHint Hint(NodeReturnStage? stuck, TimeSpan waited, TimeSpan delay) => stuck is null || waited < delay
        ? NodeReturnHint.None
        : stuck switch
        {
            NodeReturnStage.Ping => NodeReturnHint.PowerAndCables,
            NodeReturnStage.Ssh => NodeReturnHint.Ipmi,
            _ => NodeReturnHint.Shell
        };

    /// <summary>Checks of a wait, with the time each one first passed (kept afterwards); those not yet passed: null.</summary>
    public static IReadOnlyList<NodeReturnCheckDto> Mark(IReadOnlyList<NodeReturnCheckDto> checks, IReadOnlySet<NodeReturnCheck> passed, DateTimeOffset at) =>
        [.. checks.Select(c => c.ReachedAt is null && passed.Contains(c.Check) ? c with { ReachedAt = at } : c)];

    /// <summary>Port tried instead of the ping when ICMP is impossible (node SSH).</summary>
    public const int SshPort = 22;

    /// <summary>Port of the node's Proxmox interface and API.</summary>
    public const int ProxmoxPort = 8006;

    /// <summary>Dell OEM action (iDRAC 9) that returns the server screen in base64.</summary>
    public const string DellScreenPath = "/redfish/v1/Dell/Managers/iDRAC.Embedded.1/DellLCService/Actions/DellLCService.ExportServerScreenShot";

    /// <summary>Same action under Managers/…/Oem (recent iDRAC 9 firmwares), tried if the first is absent.</summary>
    public const string DellScreenOemPath = "/redfish/v1/Managers/iDRAC.Embedded.1/Oem/Dell/DellLCService/Actions/DellLCService.ExportServerScreenShot";

    /// <summary>Field of the Dell response that carries the image.</summary>
    public const string DellScreenField = "ServerScreenShotFile";

    private static readonly byte[] _Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
    private static readonly byte[] _Jpeg = [0xFF, 0xD8, 0xFF];

    /// <summary>
    ///     Deadline of the three waits, counted once: the one already set as long as it has not passed; otherwise (first wait, or wait
    ///     restarted after an overrun) now plus the delay.
    /// </summary>
    public static DateTimeOffset Deadline(DateTimeOffset? shared, DateTimeOffset now, TimeSpan limit) => shared is { } deadline && deadline > now ? deadline : now + limit;

    /// <summary>
    ///     Return tries (every 5 s, up to 20 min): the datacenter inventory is only emptied when the state read
    ///     for the node changes (online, offline), never at each try; an impossible reading changes nothing.
    /// </summary>
    public static bool InventoryStale(bool? probedBefore, bool? probedNow) => probedNow is not null && probedBefore != probedNow;

    /// <summary>Node back: seen online by the cluster, booted since the restart (shorter uptime than before).</summary>
    public static bool IsBack(bool online, long uptimeSeconds, long uptimeBefore) => online && uptimeSeconds < uptimeBefore;

    /// <summary>
    ///     ICMP impossible here (container rights, ping utility absent, platform): the wait switches to TCP. An unreachable network or a
    ///     timeout is not one of these: it is "no answer".
    /// </summary>
    public static bool IcmpUnavailable(Exception ex) => ex switch
    {
        PingException { InnerException: { } inner } => IcmpUnavailable(inner),
        SocketException socket => socket.SocketErrorCode is SocketError.AccessDenied or SocketError.ProtocolNotSupported or SocketError.SocketNotSupported
            or SocketError.OperationNotSupported or SocketError.ProtocolType or SocketError.AddressFamilyNotSupported,
        // Ping utility absent or refused (Win32Exception), rights or platform.
        UnauthorizedAccessException or PlatformNotSupportedException or NotSupportedException or Win32Exception => true,
        _ => false
    };

    /// <summary>Card whose screen can be captured: iDRAC (Dell) only; iLO, generic Redfish, IPMI alone or no card: no.</summary>
    public static bool ShowsScreen(ManagementCardKind? kind) => kind == ManagementCardKind.Idrac;

    /// <summary>
    ///     Image of the response: the Dell field (<see cref="DellScreenField" />), otherwise the first base64 text that decodes a PNG or JPEG
    ///     image;
    ///     null without an image.
    /// </summary>
    public static byte[]? Screenshot(JsonElement? body)
    {
        if (body is not { ValueKind: JsonValueKind.Object } root)
            return null;
        if (root.TryGetProperty(DellScreenField, out var field) && Image(field) is { } image)
            return image;
        foreach (var property in root.EnumerateObject())
        {
            if (Image(property.Value) is { } other)
                return other;
        }

        return null;
    }

    /// <summary>MIME type of the image (PNG or JPEG, from its signature); null: not a known image.</summary>
    public static string? ImageType(ReadOnlySpan<byte> bytes) =>
        bytes.StartsWith(_Png) ? "image/png" : bytes.StartsWith(_Jpeg) ? "image/jpeg" : null;

    private static byte[]? Image(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.String || value.GetString() is not { Length: > 16 } text)
            return null;
        try
        {
            var bytes = Convert.FromBase64String(text);
            return ImageType(bytes) is null ? null : bytes;
        }
        catch (FormatException)
        {
            return null;
        }
    }
}
