using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Wilco.Connecteur.Proxmox;

/// <summary>
///     TLS trust by pinned CA (pure core, without network): the presented certificate must chain up to one of the CAs pasted by
///     the administrator — in practice the CA of the Proxmox cluster (<c>/etc/pve/pve-root-ca.pem</c>), which signs the certificate of each node.
///     <list type="bullet">
///         <item>Own trust store (<see cref="X509ChainTrustMode.CustomRootTrust" />): the system authorities do not count.</item>
///         <item>Revocation not checked: a cluster CA does not publish a revocation list (and nothing is downloaded during the handshake).</item>
///         <item>
///             Host name not required, as for the pinned fingerprint: the cluster CA only signs the nodes of this cluster (its key does not
///             leave <c>/etc/pve/priv</c>), while the name by which a node is reached (IP address, DNS alias, VIP, NAT) is not
///             always in its certificate. A renewed certificate, or that of another node, therefore remains accepted.
///         </item>
///     </list>
/// </summary>
internal static class TlsTrust
{
    /// <summary>
    ///     True if <paramref name="certificate" /> is signed by one of the <paramref name="pinned" /> CAs, directly or through the intermediates
    ///     presented by the server, and valid at <paramref name="verificationTime" /> (now by default).
    /// </summary>
    public static bool ChainsToPinnedCa(X509Certificate2 certificate, IEnumerable<X509Certificate2> presented, X509Certificate2Collection pinned,
        DateTime? verificationTime = null)
    {
        if (pinned.Count == 0)
            return false;

        using var chain = new X509Chain();
        var policy = chain.ChainPolicy;
        policy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        policy.CustomTrustStore.AddRange(pinned);
        policy.ExtraStore.AddRange(presented.ToArray());
        policy.RevocationMode = X509RevocationMode.NoCheck;
        policy.DisableCertificateDownloads = true;
        if (verificationTime is { } time)
            policy.VerificationTime = time;

        try
        {
            return chain.Build(certificate);
        }
        catch (CryptographicException)
        {
            return false;
        }
        finally
        {
            // The chain elements are copies created by Build: to dispose (a handshake in CA mode builds one).
            foreach (var element in chain.ChainElements)
            {
                if (!ReferenceEquals(element.Certificate, certificate))
                    element.Certificate.Dispose();
            }
        }
    }

    /// <summary>Intermediate certificates sent by the server, as the TLS validation callback sees them.</summary>
    public static IReadOnlyList<X509Certificate2> Presented(X509Chain? chain) =>
        chain is null ? [] : [.. chain.ChainPolicy.ExtraStore, .. chain.ChainElements.Skip(1).Select(e => e.Certificate)];
}
