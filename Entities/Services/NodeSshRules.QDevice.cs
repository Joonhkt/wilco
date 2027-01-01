using System.Text.RegularExpressions;

namespace Entities.Services;

/// <summary>
///     "Add a QDevice" in one window: "root-pubkey" (read) returns the node's root public key; "qdevice-uninstall" removes
///     corosync-qdevice (rollback); on the third host (a PBS reached with the key), "qnetd-install type:base64,…" installs
///     corosync-qnetd and authorizes each node's key for root (marked "wilco-qdevice"), for the duration of
///     <c>pvecm qdevice setup</c>; "qnetd-remove keys" removes those keys only, "qnetd-remove purge" also removes the package. The
///     script validates each key again (known type, base64 only); everything else is refused. Pure ASCII.
/// </summary>
public static partial class NodeSshRules
{
    /// <summary>First version of the script that knows "root-pubkey", "qdevice-uninstall", "qnetd-install" and "qnetd-remove".</summary>
    public const int QDeviceHostSince = 54;

    /// <summary>Maximum number of node keys per "qnetd-install".</summary>
    public const int QnetdMaxKeys = 8;

    [GeneratedRegex("^(ssh-ed25519|ssh-rsa|ecdsa-sha2-nistp256|ecdsa-sha2-nistp384|ecdsa-sha2-nistp521) ([A-Za-z0-9+/]{32,1400}={0,3})(?: .*)?$")]
    private static partial Regex PublicKeyRegex();

    /// <summary>Public key "type base64" read from the output of "root-pubkey" ("pubkey=…"), without its comment; null: unreadable.</summary>
    public static string? RootPublicKey(string? output)
    {
        foreach (var line in (output ?? "").Split('\n'))
        {
            var text = line.Trim();
            if (text.StartsWith("pubkey=", StringComparison.Ordinal) && PublicKeyRegex().Match(text["pubkey=".Length..]) is { Success: true } m)
                return $"{m.Groups[1].Value} {m.Groups[2].Value}";
        }

        return null;
    }

    /// <summary>"qnetd-install type:base64,…": from 1 to <see cref="QnetdMaxKeys" /> valid keys, without duplicates; otherwise null.</summary>
    public static string? QnetdInstallArgument(IReadOnlyCollection<string> publicKeys)
    {
        ArgumentNullException.ThrowIfNull(publicKeys);
        if (publicKeys.Count is 0 or > QnetdMaxKeys)
            return null;
        var parts = new List<string>();
        foreach (var key in publicKeys.Distinct(StringComparer.Ordinal))
        {
            if (PublicKeyRegex().Match(key) is not { Success: true } m || key.Split(' ').Length != 2)
                return null;
            parts.Add($"{m.Groups[1].Value}:{m.Groups[2].Value}");
        }

        return string.Join(',', parts);
    }
}
