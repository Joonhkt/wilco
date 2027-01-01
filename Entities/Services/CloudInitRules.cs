using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>Cloud-init value read by GET …/cloudinit: key, current value (in the image), pending value, pending deletion.</summary>
public sealed record CloudInitPendingValue(string Key, string? Value, string? Pending, bool Delete);

/// <summary>
///     Cloud-init of a VM: SSH keys (Proxmox format: lines encoded like a URL), address of the network cards
///     (ipconfigN: "ip=dhcp" or "ip=10.0.0.5/24,gw=10.0.0.1"), state of the image and pending changes in plain words. Pure core, tested.
/// </summary>
public static partial class CloudInitRules
{
    private const string Masked = "**********";

    private static readonly HashSet<string> _KeyTypes = new(StringComparer.Ordinal)
    {
        "ssh-ed25519", "ssh-rsa", "ecdsa-sha2-nistp256", "ecdsa-sha2-nistp384", "ecdsa-sha2-nistp521", "sk-ssh-ed25519@openssh.com",
        "sk-ecdsa-sha2-nistp256@openssh.com"
    };

    /// <summary>
    ///     An OpenSSH public key ("ssh-ed25519 AAAA… name"): name (comment, otherwise the type), short type, SHA256 fingerprint like ssh-keygen;
    ///     null if the line is not one.
    /// </summary>
    public static CloudInitKeyDto? ParseKey(string? line)
    {
        var text = (line ?? "").Trim();
        // A line break in the comment used to write a second key into authorized_keys.
        if (text.Any(char.IsControl))
            return null;
        var parts = text.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2 || !_KeyTypes.Contains(parts[0]))
            return null;
        byte[] blob;
        try
        {
            blob = Convert.FromBase64String(parts[1]);
        }
        catch (FormatException)
        {
            return null;
        }

        if (!IsWellFormedBlob(parts[0], blob))
            return null;
        var type = parts[0].Replace("ssh-", "", StringComparison.Ordinal).Replace("-sha2-nistp", " ", StringComparison.Ordinal)
            .Replace("@openssh.com", "", StringComparison.Ordinal);
        var name = parts.Length > 2 && parts[2].Trim().Length > 0 ? parts[2].Trim() : type;
        return new CloudInitKeyDto(name, type, NodeSshRules.Fingerprint(blob), string.Join(' ', parts.Select(p => p.Trim())));
    }

    /// <summary>
    ///     Blob of a public key read like ssh-keygen does (RFC 4253, 5656, 8709): it starts with its own type (the same as the line), then
    ///     the fields of the type, with their real size (ed25519: 32 bytes; ecdsa: named curve and uncompressed point; rsa: exponent and
    ///     modulus of at least 1,024 bits; sk: application), with nothing after. "AAAAIExemple" (valid base64, not a key) is refused.
    /// </summary>
    private static bool IsWellFormedBlob(string type, byte[] blob)
    {
        var offset = 0;
        if (ReadString(blob, ref offset) is not { } own || System.Text.Encoding.ASCII.GetString(own) != type)
            return false;
        var ok = type switch
        {
            "ssh-ed25519" => ReadString(blob, ref offset)?.Length == 32,
            "sk-ssh-ed25519@openssh.com" => ReadString(blob, ref offset)?.Length == 32 && ReadString(blob, ref offset) is { Length: > 0 },
            "ssh-rsa" => ReadString(blob, ref offset) is { Length: > 0 } e && e.Length <= 16 && ReadString(blob, ref offset) is { } n
                         && n.SkipWhile(b => b == 0).Count() >= 128,
            _ when type.StartsWith("ecdsa-sha2-", StringComparison.Ordinal) || type.StartsWith("sk-ecdsa-sha2-", StringComparison.Ordinal) =>
                EcdsaPoint(type, blob, ref offset) && (!type.StartsWith("sk-", StringComparison.Ordinal) || ReadString(blob, ref offset) is { Length: > 0 }),
            _ => false
        };
        return ok && offset == blob.Length;
    }

    /// <summary>Curve named like the type (nistp256, 384, 521) then uncompressed point (0x04, 2 coordinates the size of the curve).</summary>
    private static bool EcdsaPoint(string type, byte[] blob, ref int offset)
    {
        var curve = type[(type.LastIndexOf('-') + 1)..].Replace("@openssh.com", "", StringComparison.Ordinal);
        int? size = curve switch { "nistp256" => 32, "nistp384" => 48, "nistp521" => 66, _ => null };
        return size is { } bytes && ReadString(blob, ref offset) is { } name && System.Text.Encoding.ASCII.GetString(name) == curve
               && ReadString(blob, ref offset) is { } point && point.Length == 1 + 2 * bytes && point[0] == 0x04;
    }

    /// <summary>SSH string (length on 4 big-endian bytes, then the bytes); null if it overruns the blob.</summary>
    private static byte[]? ReadString(byte[] blob, ref int offset)
    {
        if (blob.Length - offset < 4)
            return null;
        var length = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(blob.AsSpan(offset, 4));
        if (length > (uint)(blob.Length - offset - 4))
            return null;
        var value = blob.AsSpan(offset + 4, (int)length).ToArray();
        offset += 4 + (int)length;
        return value;
    }

    /// <summary>RSA shorter than 2,048 bits: refused in "My SSH keys".</summary>
    public const int MinRsaBits = 2048;

    /// <summary>Maximum length of the name of a personal key (the comment of the line), that of its column.</summary>
    public const int MaxKeyName = 128;

    /// <summary>Size of an RSA key ("ssh-rsa AAAA…") read from its blob (e, then n); null for another type or an unreadable key.</summary>
    public static int? RsaBits(string? line)
    {
        var parts = (line ?? "").Trim().Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2 || parts[0] != "ssh-rsa")
            return null;
        try
        {
            var blob = Convert.FromBase64String(parts[1]);
            var offset = 0;
            ReadOnlySpan<byte> Next()
            {
                var length = (int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(blob.AsSpan(offset, 4));
                var value = blob.AsSpan(offset + 4, length);
                offset += 4 + length;
                return value;
            }

            Next();
            Next();
            var n = Next();
            while (n.Length > 0 && n[0] == 0)
                n = n[1..];
            return n.Length == 0 ? 0 : (n.Length - 1) * 8 + 32 - System.Numerics.BitOperations.LeadingZeroCount(n[0]);
        }
        catch (Exception ex) when (ex is FormatException or ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    /// <summary>
    ///     A personal key ("My SSH keys") refused: several keys pasted at once (the 2nd would end up in the name), authorized_keys options
    ///     before the key (command=, from=), unreadable line, malformed blob, RSA under 2,048 bits, or name (comment) longer than
    ///     128 characters; null if it is accepted.
    /// </summary>
    public static string? PersonalKeyRefusal(string? line)
    {
        if (IsPrivateKey(line))
            return Messages.SshKey_PrivateKeyPasted;
        var tokens = (line ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var types = tokens.Select((t, i) => (t, i)).Where(p => _KeyTypes.Contains(p.t)).Select(p => p.i).ToList();
        if (types.Count > 1)
            return Messages.SshKey_OneKeyPerAdd;
        if (types is [> 0 and var at])
            return string.Format(CultureInfo.CurrentCulture, Messages.SshKey_OptionsBefore, OptionNames(string.Join(' ', tokens[..at])), tokens[at]);
        return ParseKey(line) is not { } key || (key.Type == "rsa" && RsaBits(line) is null) ? Messages.Validation_SshKey
            : RsaBits(line) is { } bits && bits < MinRsaBits ? string.Format(CultureInfo.CurrentCulture, Messages.SshKey_RsaTooShort, bits)
            : key.Name.Length > MaxKeyName ? string.Format(CultureInfo.CurrentCulture, Messages.SshKey_NameTooLong, MaxKeyName)
            : null;
    }

    /// <summary>
    ///     A PRIVATE key pasted instead of the public one ("-----BEGIN OPENSSH PRIVATE KEY-----", RSA, EC, PuTTY): specific message, nothing is kept.
    /// </summary>
    public static bool IsPrivateKey(string? text) =>
        text is not null && (text.Contains("PRIVATE KEY-----", StringComparison.Ordinal) || text.Contains("PuTTY-User-Key-File", StringComparison.Ordinal));

    /// <summary>Names of the authorized_keys options ("command=, no-pty") without their quoted values, which can be long.</summary>
    private static string OptionNames(string options)
    {
        var names = new List<string>();
        var current = new System.Text.StringBuilder();
        var quoted = false;
        var inValue = false;
        foreach (var c in options)
        {
            if (c == '"')
                quoted = !quoted;
            else if (!quoted && c == ',')
            {
                Flush();
                continue;
            }
            else if (!quoted && c == '=')
                inValue = true;
            if (!inValue && !quoted && c != '"')
                current.Append(c);
        }

        Flush();
        return string.Join(", ", names);

        void Flush()
        {
            var name = current.ToString().Trim();
            if (name.Length > 0)
                names.Add(inValue ? name + "=" : name);
            current.Clear();
            inValue = false;
        }
    }

    /// <summary>Keys of the source followed by the added ones, without duplicates (same fingerprint); unreadable added lines are skipped.</summary>
    public static IReadOnlyList<string> MergeKeys(IEnumerable<CloudInitKeyDto> existing, IEnumerable<string> added)
    {
        ArgumentNullException.ThrowIfNull(existing);
        ArgumentNullException.ThrowIfNull(added);
        return [.. existing.Concat(added.Select(ParseKey).OfType<CloudInitKeyDto>()).DistinctBy(k => k.Fingerprint).Select(k => k.Line)];
    }

    /// <summary>
    ///     Keys to set, including the one still in the "Paste a key" box (pasted without clicking "Add"): added if it is readable and
    ///     not already there, so that it is never lost silently.
    /// </summary>
    public static IReadOnlyList<string> WithPasted(IReadOnlyList<string> keys, string? pasted)
    {
        ArgumentNullException.ThrowIfNull(keys);
        return ParseKey(pasted) is { } key && !keys.Contains(key.Line, StringComparer.Ordinal) ? [.. keys, key.Line] : keys;
    }

    /// <summary>"Paste a key" box filled with something other than a public key: the reason (the action waits); null if it is empty or readable.</summary>
    public static string? PastedRefusal(string? pasted) =>
        string.IsNullOrWhiteSpace(pasted) || ParseKey(pasted) is not null ? null : Messages.CloudInit_PastedUnreadable;

    /// <summary>Keys of the configuration ("sshkeys", encoded like a URL, one per line); unreadable lines are skipped.</summary>
    public static IReadOnlyList<CloudInitKeyDto> ParseKeys(string? stored)
    {
        if (string.IsNullOrWhiteSpace(stored))
            return [];
        string text;
        try
        {
            text = Uri.UnescapeDataString(stored);
        }
        catch (UriFormatException)
        {
            text = stored;
        }

        return [.. text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(ParseKey).OfType<CloudInitKeyDto>()];
    }

    /// <summary>Does this save decide who may come into the VM: account, password, SSH keys?</summary>
    public static bool ChangesAccess(CloudInitDto current, CloudInitUpdateRequest request)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(request);
        return request.Password is not null
               || request.User.Trim() != current.User.Trim()
               || (!current.Windows && EncodeKeys(request.Keys) != EncodeKeys(current.Keys.Select(k => k.Line)));
    }

    /// <summary>Value of "sshkeys" for Proxmox: one key per line, the whole encoded like a URL (%20, %0A); empty without a key.</summary>
    public static string EncodeKeys(IEnumerable<string> lines) =>
        Uri.EscapeDataString(string.Join('\n', lines.Select(l => l.Trim()).Where(l => l.Length > 0).Distinct(StringComparer.Ordinal)));

    /// <summary>Address of a network card (ipconfigN): "ip=dhcp" → DHCP; "ip=10.0.0.5/24,gw=10.0.0.1" → static; nothing → none.</summary>
    public static (CloudInitAddressMode Mode, string? Address, string? Gateway) ParseIpConfig(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return (CloudInitAddressMode.None, null, null);
        var parts = value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.Split('=', 2)).Where(p => p.Length == 2).ToDictionary(p => p[0], p => p[1], StringComparer.Ordinal);
        var ip = parts.GetValueOrDefault("ip");
        return ip switch
        {
            null => (CloudInitAddressMode.None, null, null),
            "dhcp" => (CloudInitAddressMode.Dhcp, null, null),
            _ => (CloudInitAddressMode.Static, ip, parts.GetValueOrDefault("gw"))
        };
    }

    /// <summary>
    ///     Value of ipconfigN (IPv4); null: the key is removed (no address). The other parts of the current value
    ///     (<paramref name="current" />: "ip6=", "gw6=") are kept: the dialog only sets the IPv4.
    /// </summary>
    public static string? IpConfig(CloudInitAddressMode mode, string? address, string? gateway, string? current = null)
    {
        var ipv4 = mode switch
        {
            CloudInitAddressMode.Dhcp => "ip=dhcp",
            CloudInitAddressMode.Static => $"ip={address?.Trim()}{(string.IsNullOrWhiteSpace(gateway) ? "" : ",gw=" + gateway.Trim())}",
            _ => null
        };
        var kept = (current ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Where(p => p.Split('=', 2)[0] is not ("ip" or "gw"));
        var value = string.Join(',', new[] { ipv4 }.OfType<string>().Concat(kept));
        return value.Length == 0 ? null : value;
    }

    /// <summary>DNS servers entered ("198.51.100.10, 198.51.100.11") as a "nameserver" value: separated by spaces.</summary>
    public static string Nameservers(string? text) =>
        string.Join(' ', (text ?? "").Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

    /// <summary>"nameserver" of the configuration, displayed separated by commas.</summary>
    public static string DisplayNameservers(string? value) =>
        string.Join(", ", (value ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

    /// <summary>State: no drive, pending changes, or image up to date.</summary>
    public static CloudInitState State(bool hasDrive, IEnumerable<CloudInitPendingValue> values) =>
        !hasDrive ? CloudInitState.NoDrive : values.Any(v => v.Pending is not null || v.Delete) ? CloudInitState.Pending : CloudInitState.UpToDate;

    /// <summary>
    ///     Pending changes in plain words: SSH keys added ("+ SSH key equipe-support") or removed, address of a network card ("net0: a → b"),
    ///     account, password (never its value), DNS, domain, package updates.
    /// </summary>
    public static IReadOnlyList<string> Changes(IEnumerable<CloudInitPendingValue> values)
    {
        var lines = new List<string>();
        foreach (var v in values.Where(v => v.Pending is not null || v.Delete).OrderBy(v => v.Key, StringComparer.Ordinal))
        {
            var after = v.Delete ? null : v.Pending;
            switch (v.Key)
            {
                case "sshkeys":
                    var before = ParseKeys(v.Value).Select(k => k.Fingerprint).ToHashSet(StringComparer.Ordinal);
                    var now = ParseKeys(after);
                    lines.AddRange(now.Where(k => !before.Contains(k.Fingerprint)).Select(k => string.Format(CultureInfo.CurrentCulture, Messages.CloudInit_Change_KeyAdded, k.Name)));
                    lines.AddRange(ParseKeys(v.Value).Where(k => now.All(n => n.Fingerprint != k.Fingerprint))
                        .Select(k => string.Format(CultureInfo.CurrentCulture, Messages.CloudInit_Change_KeyRemoved, k.Name)));
                    break;
                case "cipassword":
                    lines.Add(Messages.CloudInit_Change_Password);
                    break;
                default:
                    lines.Add(string.Format(CultureInfo.CurrentCulture, Messages.CloudInit_Change_Value, Label(v.Key), Shown(v.Key, v.Value), Shown(v.Key, after)));
                    break;
            }
        }

        return lines;
    }

    /// <summary>Configuration keys that cloud-init reads (GET …/cloudinit returns them, and only they count in the state).</summary>
    public static bool IsCloudInitKey(string key) =>
        key is "ciuser" or "cipassword" or "sshkeys" or "nameserver" or "searchdomain" or "ciupgrade" or "citype" or "cicustom"
        || (key.StartsWith("ipconfig", StringComparison.Ordinal) && key[8..].All(char.IsAsciiDigit) && key.Length > 8);

    /// <summary>An IPv4 address written as four numbers (gateway, DNS).</summary>
    public static bool IsIpv4(string? text) =>
        IPAddress.TryParse(text?.Trim(), out var ip) && ip.AddressFamily == AddressFamily.InterNetwork && text!.Trim().Count(c => c == '.') == 3;

    /// <summary>Two identical IPv4 addresses (the prefix of the first one, if any, is ignored).</summary>
    public static bool SameAddress(string cidrOrIp, string ip) =>
        IPAddress.TryParse(cidrOrIp.Split('/')[0].Trim(), out var first) && IPAddress.TryParse(ip.Trim(), out var second) && first.Equals(second);

    /// <summary>The IPv4 address is in the network of "10.0.120.40/24" (same prefix, same network bits).</summary>
    public static bool InNetwork(string cidr, string ip)
    {
        var parts = cidr.Trim().Split('/');
        if (parts.Length != 2 || !IPAddress.TryParse(parts[0], out var network) || !IPAddress.TryParse(ip.Trim(), out var address)
            || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var prefix) || prefix is < 0 or > 32)
            return false;
        var mask = prefix == 0 ? 0u : uint.MaxValue << (32 - prefix);
        return (Bits(network) & mask) == (Bits(address) & mask);

        static uint Bits(IPAddress value) => System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(value.GetAddressBytes());
    }

    /// <summary>An IPv4 address with its prefix ("10.0.120.40/24", prefix from 1 to 32).</summary>
    public static bool IsCidr(string? text)
    {
        var parts = (text ?? "").Trim().Split('/');
        return parts.Length == 2 && IsIpv4(parts[0]) && int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var prefix) && prefix is >= 1 and <= 32;
    }

    /// <summary>
    ///     Generated configuration (GET …/cloudinit/dump) without a password: "password:" (Linux hash, Windows plain text) and its variants in
    ///     user-data, "admin_pass" in meta-data (Windows); the rest of the text is kept as is. A value over several lines (block, list, quotes),
    ///     the "chpasswd" block (except "expire") and a line that holds a password among other keys are hidden whole.
    /// </summary>
    public static string MaskSecrets(string? text)
    {
        var shown = new StringBuilder();
        // Column of the key whose value goes on below: the deeper lines belong to it. Pending: nothing was written yet in place of the value.
        var (column, pending, chpasswd) = (-1, false, false);
        foreach (var raw in AdminPassRegex().Replace(text ?? "", m => m.Groups["key"].Value + "\"" + Masked + "\"").Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            var end = raw[line.Length..] + "\n";
            var indent = line.Length - line.TrimStart(' ', '\t').Length;
            if (column >= 0 && (indent == line.Length || indent > column))
            {
                if (chpasswd && ExpireLineRegex().IsMatch(line))
                    shown.Append(line).Append(end);
                else if (pending && indent < line.Length)
                {
                    shown.Append(line.AsSpan(0, indent)).Append(Masked).Append(end);
                    pending = false;
                }
                else if (indent == line.Length)
                    shown.Append(end);

                continue;
            }

            column = -1;
            if (SecretKeyRegex().Match(line) is { Success: true } key)
            {
                var value = key.Groups["value"].Value;
                (column, chpasswd) = (key.Groups["name"].Index, key.Groups["name"].Value.Equals("chpasswd", StringComparison.OrdinalIgnoreCase));
                pending = value.Length == 0 || value[0] == '#';
                shown.Append(key.Groups["key"].Value).Append(pending ? value : Masked).Append(end);
                if (!pending && IsOpen(value))
                    break;
            }
            else if (SecretInsideRegex().IsMatch(line))
            {
                shown.Append(line.AsSpan(0, indent)).Append(Masked).Append(end);
                column = indent;
                if (IsOpen(line))
                    break;
            }
            else
                shown.Append(line).Append(end);
        }

        // The last line has no line break of its own.
        if (shown.Length > 0)
            shown.Length--;
        return shown.ToString();
    }

    /// <summary>Quotes or brackets left open: the value goes on below, at any column, and everything that follows is hidden.</summary>
    private static bool IsOpen(string text) =>
        (text[0] is '"' or '\'' && text.Count(c => c == text[0]) % 2 == 1)
        || text.Count(c => c is '{' or '[') > text.Count(c => c is '}' or ']');

    [GeneratedRegex(@"^(?<key>[ \t-]*[""']?(?<name>password|passwd|plain_text_passwd|hashed_passwd|chpasswd)[""']?[ \t]*:[ \t]*)(?<value>.*)$", RegexOptions.IgnoreCase)]
    private static partial Regex SecretKeyRegex();

    [GeneratedRegex(@"(?<![\w-])(?:(?:password|passwd|plain_text_passwd|hashed_passwd)[""']?[ \t]*[:=]|chpasswd(?![\w-]))", RegexOptions.IgnoreCase)]
    private static partial Regex SecretInsideRegex();

    [GeneratedRegex(@"^[ \t]*[""']?expire[""']?[ \t]*:[ \t]*[A-Za-z]{2,5}[ \t]*$", RegexOptions.IgnoreCase)]
    private static partial Regex ExpireLineRegex();

    [GeneratedRegex(@"(?<key>""admin_pass""\s*:\s*)""(?:[^""\\]|\\.)*""", RegexOptions.IgnoreCase)]
    private static partial Regex AdminPassRegex();

    private static string Label(string key) => key switch
    {
        "ciuser" => Entities.Localization.Text.T("utilisateur"),
        "nameserver" => "DNS",
        "searchdomain" => Entities.Localization.Text.T("domaine"),
        "ciupgrade" => Entities.Localization.Text.T("mise à jour des paquets"),
        _ when key.StartsWith("ipconfig", StringComparison.Ordinal) => "net" + key[8..],
        _ => key
    };

    private static string Shown(string key, string? value) => value switch
    {
        null or "" => Entities.Localization.Text.T("rien"),
        _ when key.StartsWith("ipconfig", StringComparison.Ordinal) => ParseIpConfig(value) switch
        {
            (CloudInitAddressMode.Dhcp, _, _) => "DHCP",
            (CloudInitAddressMode.Static, var ip, _) => ip ?? value,
            _ => value
        },
        _ when key == "ciupgrade" => value == "1" ? Entities.Localization.Text.T("oui") : Entities.Localization.Text.T("non"),
        _ => value
    };
}
