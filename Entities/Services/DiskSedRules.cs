using System.Globalization;
using System.Text.RegularExpressions;
using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Hardware disk encryption (SED, TCG Opal): reading of the "disk-sed-scan" output, decoded TCG level 0
///     discovery, displayed encryption of a disk or an OSD, and choice of encryption when creating OSDs. Pure core.
/// </summary>
public static partial class DiskSedRules
{
    /// <summary>Size of the level 0 discovery header (length, version, reserved, vendor specific).</summary>
    private const int Level0HeaderLength = 48;

    /// <summary>The reason without the "node:" that starts it ("pve1: script at version 67" → "script at version 67"), so as not to repeat the node name already written before.</summary>
    public static string WithoutNodePrefix(string reason, string node)
    {
        ArgumentNullException.ThrowIfNull(reason);
        ArgumentException.ThrowIfNullOrEmpty(node);
        var trimmed = reason.TrimStart();
        if (!trimmed.StartsWith(node, StringComparison.Ordinal))
            return reason;
        var rest = trimmed[node.Length..].TrimStart();
        return rest.StartsWith(':') ? rest[1..].TrimStart() : reason;
    }

    /// <summary>
    ///     Disks read from the "disk-sed-scan" output: one block per disk, opened by "disk=/dev/x tran=y"; empty or unreadable output:
    ///     no disk.
    /// </summary>
    public static IReadOnlyList<DiskSedDto> Parse(string? output)
    {
        var disks = new List<DiskSedDto>();
        if (string.IsNullOrWhiteSpace(output))
            return disks;
        DiskBlock? current = null;
        string? section = null;
        foreach (var raw in output.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            var line = raw.TrimEnd();
            if (DiskLine().Match(line) is { Success: true } head)
            {
                if (current is not null)
                    disks.Add(current.Read());
                current = new DiskBlock(head.Groups[1].Value, head.Groups[2].Value);
                section = null;
                continue;
            }

            if (current is null || line == "sed-scan-end")
                continue;
            switch (line)
            {
                case "sedutil-begin" or "smart-begin" or "identify-begin":
                    section = line[..^"-begin".Length];
                    continue;
                case "sedutil-end" or "smart-end" or "identify-end":
                    section = null;
                    continue;
                case "nvme-absent":
                    current.NvmeAbsent = true;
                    continue;
            }

            switch (section)
            {
                case "sedutil":
                    current.Sedutil.Add(line);
                    break;
                case "smart":
                    current.Smart.Add(line);
                    break;
                case "identify":
                    current.Identify.Add(line);
                    break;
                default:
                    if (line.StartsWith("oacs=", StringComparison.Ordinal))
                        current.Oacs = line["oacs=".Length..].Trim();
                    else if (line.StartsWith("l0=", StringComparison.Ordinal))
                        current.Level0 = line["l0=".Length..].Trim();
                    break;
            }
        }

        if (current is not null)
            disks.Add(current.Read());
        return disks;
    }

    /// <summary>Result of the TCG level 0 discovery: standard read and locking.</summary>
    public sealed record Level0Result(DiskSedSupport Support, string? Standard, DiskSedLocking Locking, bool? Locked = null);

    /// <summary>
    ///     Decoded TCG level 0 discovery (Security Protocol 1, ComID 1): 48-byte header, then descriptors (2-byte code, version,
    ///     length). Locking (0x0002): LockingEnabled (bit 1), Locked (bit 2), MediaEncryption (bit 3). Standards: Enterprise 0x0100, Opal 1.0 0x0200, Opal 2.0 0x0203,
    ///     Opalite 0x0301, Pyrite 1.0 0x0302, Pyrite 2.0 0x0303, Ruby 0x0304. A response too short or empty: null.
    /// </summary>
    public static Level0Result? Level0(ReadOnlySpan<byte> data)
    {
        if (data.Length < Level0HeaderLength + 4)
            return null;
        var declared = (data[0] << 24) | (data[1] << 16) | (data[2] << 8) | data[3];
        if (declared <= Level0HeaderLength - 4)
            return null;
        var end = Math.Min(data.Length, declared + 4);
        var support = DiskSedSupport.Tcg;
        string? standard = null;
        var locking = DiskSedLocking.Unknown;
        bool? mediaEncryption = null;
        bool? locked = null;
        var any = false;
        for (var at = Level0HeaderLength; at + 4 <= end;)
        {
            var code = (data[at] << 8) | data[at + 1];
            var length = data[at + 3];
            if (at + 4 + length > end)
                break;
            any = true;
            if (code == 0x0002 && length >= 1)
            {
                var flags = data[at + 4];
                locking = (flags & 0x02) != 0 ? DiskSedLocking.Enabled : DiskSedLocking.Disabled;
                locked = (flags & 0x04) != 0;
                mediaEncryption = (flags & 0x08) != 0;
            }
            else if (Ssc(code) is { } ssc && Rank(ssc.Support) > Rank(support))
                (support, standard) = ssc;

            at += 4 + length;
        }

        if (!any)
            return null;
        // Opal without announced data encryption: only a lock (like Pyrite).
        if (support is DiskSedSupport.Opal && mediaEncryption is false)
            support = DiskSedSupport.Pyrite;
        return new Level0Result(support, standard, locking, locked);
    }

    /// <summary>Level 0 discovery written in hexadecimal (od -tx1, spaces removed); unreadable: null.</summary>
    public static Level0Result? Level0(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex) || hex.Length % 2 != 0)
            return null;
        try
        {
            return Level0(Convert.FromHexString(hex));
        }
        catch (FormatException)
        {
            return null;
        }
    }

    /// <summary>Displayed encryption: SED enabled first (it already encrypts everything), then dm-crypt, then SED possible; unknown as long as nothing is read.</summary>
    public static DiskEncryptionKind Kind(DiskSedDto? sed, bool? dmCrypt)
    {
        var hardware = sed?.Support is DiskSedSupport.Opal or DiskSedSupport.Enterprise;
        if (hardware && sed!.Locking == DiskSedLocking.Enabled)
            return DiskEncryptionKind.SedEnabled;
        if (dmCrypt == true)
            return DiskEncryptionKind.DmCrypt;
        if (hardware)
            return DiskEncryptionKind.SedPossible;
        return sed?.Support is DiskSedSupport.None or DiskSedSupport.AtaSecurity or DiskSedSupport.Pyrite ? DiskEncryptionKind.None : DiskEncryptionKind.Unknown;
    }

    /// <summary>The disk already encrypts by itself (Opal or Enterprise, locking enabled): the only condition of the "Hardware" choice.</summary>
    public static bool HardwareReady(DiskSedDto? sed) => Kind(sed, null) == DiskEncryptionKind.SedEnabled;

    /// <summary>
    ///     Disks of an OSD creation that prevent the "Hardware (SED)" choice (not read, or SED not enabled); empty: all already encrypt by
    ///     themselves. Enabling the SED of a disk is not done by wilco.
    /// </summary>
    public static IReadOnlyList<string> HardwareBlockers(IEnumerable<(string Node, string DevPath)> disks,
        Func<string, string, DiskSedDto?> sedOf) =>
        disks.Where(d => !HardwareReady(sedOf(d.Node, d.DevPath))).Select(d => $"{d.Node} {NodePlanRules.ShortDevice(d.DevPath)}").ToList();

    /// <summary>
    ///     "Hardware (SED)" accepted only if the person confirms that the global range locks on power-off: the
    ///     LockingEnabled bit of the discovery says that the lock is in place, not that the global range locks (case of an "initialSetup"
    ///     alone); this range can only be read with the disk password. Without "Hardware": nothing to confirm.
    /// </summary>
    public static bool HardwareRangeAccepted(bool hardware, bool rangeConfirmed) => !hardware || rangeConfirmed;

    /// <summary>
    ///     Choice kept when the ticked disks change: never "Hardware" by default (the global range cannot be
    ///     verified); "Hardware" removed as soon as a ticked disk does not have it (or nothing is ticked).
    /// </summary>
    public static CephOsdEncryption DefaultChoice(int chosen, int blockers, CephOsdEncryption current) =>
        current == CephOsdEncryption.Hardware && (chosen == 0 || blockers > 0) ? CephOsdEncryption.None : current;

    /// <summary>
    ///     OSDs without any encryption, READ as such (neither dm-crypt nor SED enabled, and the SED read says "none" or "possible"): those of the
    ///     "Disks without encryption" check. An unread SED stays unknown, never counted here (<see cref="Unread" />).
    /// </summary>
    public static IReadOnlyList<CephOsdEncryptionDto> Unencrypted(IEnumerable<CephOsdEncryptionDto> osds) =>
        osds.Where(o => o.DmCrypt == false && o.Kind is DiskEncryptionKind.None or DiskEncryptionKind.SedPossible)
            .OrderBy(o => o.Host, StringComparer.Ordinal).ThenBy(o => o.OsdId).ToList();

    /// <summary>OSDs whose encryption could not be read (no dm-crypt, unreadable SED): neither "encrypted" nor "without encryption".</summary>
    public static IReadOnlyList<CephOsdEncryptionDto> Unread(IEnumerable<CephOsdEncryptionDto> osds) =>
        osds.Where(o => o.DmCrypt != true && o.Kind == DiskEncryptionKind.Unknown)
            .OrderBy(o => o.Host, StringComparer.Ordinal).ThenBy(o => o.OsdId).ToList();

    private static (DiskSedSupport Support, string Standard)? Ssc(int code) => code switch
    {
        0x0100 => (DiskSedSupport.Enterprise, "Enterprise"),
        0x0200 => (DiskSedSupport.Opal, "Opal 1.0"),
        0x0203 => (DiskSedSupport.Opal, "Opal 2.0"),
        0x0301 => (DiskSedSupport.Opal, "Opalite"),
        0x0304 => (DiskSedSupport.Opal, "Ruby"),
        0x0302 => (DiskSedSupport.Pyrite, "Pyrite 1.0"),
        0x0303 => (DiskSedSupport.Pyrite, "Pyrite 2.0"),
        _ => null
    };

    /// <summary>A standard that encrypts takes precedence over Pyrite (a disk can announce both).</summary>
    private static int Rank(DiskSedSupport support) => support switch
    {
        DiskSedSupport.Opal or DiskSedSupport.Enterprise => 3,
        DiskSedSupport.Pyrite => 2,
        DiskSedSupport.Tcg => 1,
        _ => 0
    };

    /// <summary>Block of a disk in the script output.</summary>
    private sealed class DiskBlock(string devPath, string transport)
    {
        public List<string> Sedutil { get; } = [];
        public List<string> Smart { get; } = [];
        public List<string> Identify { get; } = [];
        public string? Oacs { get; set; }
        public string? Level0 { get; set; }
        public bool NvmeAbsent { get; set; }

        public DiskSedDto Read()
        {
            var dto = new DiskSedDto { DevPath = devPath };
            // 1. sedutil-cli --query: the full discovery, whatever the bus.
            if (FromSedutil(Sedutil) is { } sedutil)
                return dto with { Support = sedutil.Support, Standard = sedutil.Standard, Locking = sedutil.Locking, Locked = sedutil.Locked };
            // 2. NVMe: level 0 discovery read by nvme security-recv, after OACS (bit 0: Security Send/Receive).
            if (DiskSedRules.Level0(Level0) is { } level0)
                return dto with { Support = level0.Support, Standard = level0.Standard, Locking = level0.Locking, Locked = level0.Locked };
            if (ParseHex(Oacs) is { } oacs)
                return (oacs & 1) == 0 ? dto with { Support = DiskSedSupport.None, Locking = DiskSedLocking.Disabled } : dto with { Reason = DiskSedReason.DiscoveryUnreadable };
            if (transport == "usb")
                return dto with { Reason = DiskSedReason.Usb };
            if (transport == "sas")
                return dto with { Reason = DiskSedReason.Sas };
            // 3. smartctl: NVMe without nvme-cli ("Optional Admin Commands … Security"), SATA (ATA Security, Trusted Computing from IDENTIFY).
            var admin = Smart.FirstOrDefault(l => l.StartsWith("Optional Admin Commands", StringComparison.OrdinalIgnoreCase));
            if (admin is not null)
                return admin.Contains(" Security", StringComparison.Ordinal)
                    ? dto with { Support = DiskSedSupport.Tcg, Reason = DiskSedReason.TypeUnread }
                    : dto with { Support = DiskSedSupport.None, Locking = DiskSedLocking.Disabled };
            if (Identify.Any(l => TrustedComputing().IsMatch(l)))
                return dto with { Support = DiskSedSupport.Tcg, Reason = DiskSedReason.TypeUnread };
            var security = Smart.FirstOrDefault(l => l.StartsWith("ATA Security is:", StringComparison.OrdinalIgnoreCase));
            if (security is not null)
                return security.Contains("Unavailable", StringComparison.OrdinalIgnoreCase)
                    ? dto with { Support = DiskSedSupport.None, Locking = DiskSedLocking.Disabled }
                    : dto with { Support = DiskSedSupport.AtaSecurity, Locking = DiskSedLocking.Disabled };
            return dto with { Reason = NvmeAbsent || Smart.Count == 0 ? DiskSedReason.NoTool : DiskSedReason.DiscoveryUnreadable };
        }

        private static int? ParseHex(string? text) =>
            text is { Length: > 2 } && text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            && int.TryParse(text.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var value)
                ? value
                : null;
    }

    /// <summary>
    ///     Output of "sedutil-cli --query": the announced functions ("Opal SSC V2.00 function (0x0203)") and the locking line
    ///     ("LockingEnabled = Y"); disk without TCG ("Invalid or unsupported disk") or empty block: null.
    /// </summary>
    private static Level0Result? FromSedutil(IReadOnlyList<string> lines)
    {
        if (lines.Count == 0)
            return null;
        var support = DiskSedSupport.Tcg;
        string? standard = null;
        var any = false;
        foreach (var line in lines)
        {
            if (FeatureCode().Match(line) is not { Success: true } feature)
                continue;
            any = true;
            if (Ssc(int.Parse(feature.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture)) is { } ssc && Rank(ssc.Support) > Rank(support))
                (support, standard) = ssc;
        }

        if (!any)
            return lines.Any(l => l.Contains("unsupported", StringComparison.OrdinalIgnoreCase) || l.Contains("No TCG", StringComparison.OrdinalIgnoreCase))
                ? new Level0Result(DiskSedSupport.None, null, DiskSedLocking.Disabled)
                : null;
        var locking = string.Join(' ', lines) is var all && LockingEnabled().Match(all) is { Success: true } enabled
            ? enabled.Groups[1].Value == "Y" ? DiskSedLocking.Enabled : DiskSedLocking.Disabled
            : DiskSedLocking.Unknown;
        var sedutilLocked = LockedFlag().Match(string.Join(' ', lines)) is { Success: true } lockedMatch ? lockedMatch.Groups[1].Value == "Y" : (bool?)null;
        if (support is DiskSedSupport.Opal && MediaEncrypt().Match(string.Join(' ', lines)) is { Success: true } media && media.Groups[1].Value == "N")
            support = DiskSedSupport.Pyrite;
        return new Level0Result(support, standard, locking, sedutilLocked);
    }

    [GeneratedRegex(@"^disk=(/dev/[A-Za-z0-9]+) tran=([a-z0-9]*)$", RegexOptions.CultureInvariant)]
    private static partial Regex DiskLine();

    [GeneratedRegex(@"function \(0x([0-9A-Fa-f]{4})\)", RegexOptions.CultureInvariant)]
    private static partial Regex FeatureCode();

    [GeneratedRegex(@"\bLocked\s*=\s*([YN])", RegexOptions.CultureInvariant)]
    private static partial Regex LockedFlag();

    [GeneratedRegex(@"LockingEnabled\s*=\s*([YN])", RegexOptions.CultureInvariant)]
    private static partial Regex LockingEnabled();

    [GeneratedRegex(@"MediaEncrypt\s*=\s*([YN])", RegexOptions.CultureInvariant)]
    private static partial Regex MediaEncrypt();

    /// <summary>"smartctl --identify" line: bit 0 of word 48 set to 1 ("0 1 Trusted Computing feature set supported").</summary>
    [GeneratedRegex(@"\b0\s+1\s+Trusted Computing feature set supported", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex TrustedComputing();
}
