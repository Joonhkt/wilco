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

    /// <summary>Mark of the keys installed for root on the third host: "qnetd-remove" removes only those.</summary>
    public const string QDeviceKeyMark = "wilco-qdevice";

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

    /// <summary>Cases placed in the script's "case". Messages in ASCII, without accents even in the comments.</summary>
    public const string QDeviceHostCommands =
        """
        root-pubkey) no_arg
            [ -s /root/.ssh/id_rsa.pub ] || { echo "no root key on $node" >&2; exit 3; }
            echo "pubkey=$(head -n 1 /root/.ssh/id_rsa.pub)" ;;
        qdevice-uninstall) no_arg
            if dpkg-query -W -f='${Status}' corosync-qdevice 2>/dev/null | grep -q 'ok installed'; then
              DEBIAN_FRONTEND=noninteractive apt-get remove -y corosync-qdevice >/dev/null; echo qdevice=removed
            else echo qdevice=absent; fi ;;
        qnetd-install) [ -n "$arg" ] && [ ${#arg} -le 12000 ] || refuse
            case "$arg" in *[!A-Za-z0-9+/=:,-]*|,*|*,|*,,*) refuse ;; esac
            qn_ifs=$IFS; IFS=,
            for qn_k in $arg; do
              case "$qn_k" in ssh-ed25519:?*|ssh-rsa:?*|ecdsa-sha2-nistp256:?*|ecdsa-sha2-nistp384:?*|ecdsa-sha2-nistp521:?*) ;; *) IFS=$qn_ifs; refuse ;; esac
              case "${qn_k#*:}" in *:*|*[!A-Za-z0-9+/=]*) IFS=$qn_ifs; refuse ;; esac
            done
            IFS=$qn_ifs
            if dpkg-query -W -f='${Status}' corosync-qnetd 2>/dev/null | grep -q 'ok installed'; then echo qnetd=present
            else DEBIAN_FRONTEND=noninteractive apt-get install -y corosync-qnetd >/dev/null; echo qnetd=installed; fi
            mkdir -p /root/.ssh; chmod 700 /root/.ssh; touch /root/.ssh/authorized_keys; chmod 600 /root/.ssh/authorized_keys
            [ ! -s /root/.ssh/authorized_keys ] || [ -z "$(tail -c 1 /root/.ssh/authorized_keys)" ] || echo >> /root/.ssh/authorized_keys
            IFS=,
            for qn_k in $arg; do
              qn_line="${qn_k%%:*} ${qn_k#*:} @MARK@"
              grep -qxF -- "$qn_line" /root/.ssh/authorized_keys || printf '%s\n' "$qn_line" >> /root/.ssh/authorized_keys
            done
            IFS=$qn_ifs
            echo keys=added ;;
        qnetd-remove) case "$arg" in keys|purge) ;; *) refuse ;; esac
            if [ -f /root/.ssh/authorized_keys ]; then sed -i '/ @MARK@$/d' /root/.ssh/authorized_keys; fi
            if [ "$arg" = purge ]; then DEBIAN_FRONTEND=noninteractive apt-get purge -y corosync-qnetd >/dev/null 2>&1 || true; echo qnetd=removed
            else echo keys=removed; fi ;;
        """;

    /// <summary>Templates (after the previous ones).</summary>
    private static string QDeviceHostText() => QDeviceHostCommands.Replace("\r\n", "\n", StringComparison.Ordinal)
        .Replace("@MARK@", QDeviceKeyMark, StringComparison.Ordinal);
}
