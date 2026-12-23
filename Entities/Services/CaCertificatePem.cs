using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Entities.Resources;

namespace Entities.Services;

/// <summary>Authority certificate read from a pasted PEM: what the interface displays so that the CA can be recognized.</summary>
public sealed record CaCertificateInfo(string Subject, DateTimeOffset NotAfter, string Fingerprint);

/// <summary>
///     CA pasted in PEM format (CA of a Proxmox cluster: <c>/etc/pve/pve-root-ca.pem</c>): reading and checking, without network, shared
///     by the interface and the API. Only accepts authority certificates (basicConstraints CA:TRUE extension) and refuses any text that
///     contains a private key (it must never leave the cluster).
/// </summary>
public static class CaCertificatePem
{
    /// <summary>Pasted text: 20,000 characters at most (an RSA 4096 CA is about 2,000 characters).</summary>
    public const int MaxLength = 20_000;

    /// <summary>Most certificates: a cluster CA, or the root and intermediates of an internal PKI.</summary>
    public const int MaxCertificates = 5;

    private const string CertificateLabel = "CERTIFICATE";

    /// <summary>Null if the text contains only readable authority certificates, otherwise the error message.</summary>
    public static string? Validate(string? pem)
    {
        if (!TryRead(pem, out var certificates, out var error))
            return error;
        DisposeAll(certificates);
        return null;
    }

    /// <summary>Certificates of the PEM (to be disposed by the caller), or false and the error message to display.</summary>
    public static bool TryRead(string? pem, out X509Certificate2Collection certificates, [NotNullWhen(false)] out string? error)
    {
        certificates = [];
        error = Check(pem);
        if (error is not null)
            return false;

        var remaining = pem.AsSpan();
        while (PemEncoding.TryFind(remaining, out var fields))
        {
            if (remaining[fields.Label].SequenceEqual(CertificateLabel))
            {
                if (certificates.Count == MaxCertificates)
                    error = string.Format(CultureInfo.CurrentCulture, Messages.PointsEntree_Validation_CaTooMany, MaxCertificates);
                else if (Load(remaining[fields.Base64Data], fields.DecodedDataLength) is not { } certificate)
                    error = Messages.PointsEntree_Validation_CaUnreadable;
                else
                {
                    certificates.Add(certificate);
                    if (!IsAuthority(certificate))
                        error = string.Format(CultureInfo.CurrentCulture, Messages.PointsEntree_Validation_CaNotAuthority, certificate.Subject);
                }

                if (error is not null)
                    break;
            }

            remaining = remaining[fields.Location.End..];
        }

        error ??= certificates.Count == 0 ? Messages.PointsEntree_Validation_CaUnreadable : null;
        if (error is null)
            return true;

        DisposeAll(certificates);
        certificates = [];
        return false;
    }

    /// <summary>Normalized PEM (the certificates alone, re-encoded, without surrounding text), or null if empty or invalid.</summary>
    public static string? Normalize(string? pem)
    {
        if (!TryRead(pem, out var certificates, out _))
            return null;
        try
        {
            return string.Join('\n', certificates.Select(c => c.ExportCertificatePem())) + "\n";
        }
        finally
        {
            DisposeAll(certificates);
        }
    }

    /// <summary>Subject, end of validity and SHA-256 fingerprint of each certificate; empty if the PEM is empty or invalid.</summary>
    public static IReadOnlyList<CaCertificateInfo> Describe(string? pem)
    {
        if (!TryRead(pem, out var certificates, out _))
            return [];
        try
        {
            return certificates.Select(c => new CaCertificateInfo(c.Subject, new DateTimeOffset(c.NotAfter.ToUniversalTime(), TimeSpan.Zero),
                Fingerprint(c))).ToList();
        }
        finally
        {
            DisposeAll(certificates);
        }
    }

    /// <summary>SHA-256 fingerprint in the format of the Proxmox interface ("AA:BB:…").</summary>
    public static string Fingerprint(X509Certificate2 certificate) => Fingerprint(certificate.RawData);

    /// <summary>SHA-256 fingerprint of a raw certificate (DER), in the same format; used by the API during the TLS handshake.</summary>
    public static string Fingerprint(byte[] rawData) =>
        string.Join(':', SHA256.HashData(rawData).Select(b => b.ToString("X2", CultureInfo.InvariantCulture)));

    /// <summary>Authority certificate: basicConstraints extension present with CA:TRUE (a node certificate carries CA:FALSE).</summary>
    public static bool IsAuthority(X509Certificate2 certificate) =>
        certificate.Extensions.OfType<X509BasicConstraintsExtension>().Any(e => e.CertificateAuthority);

    private static string? Check(string? pem)
    {
        if (string.IsNullOrWhiteSpace(pem))
            return Messages.PointsEntree_Validation_CaUnreadable;
        if (pem.Length > MaxLength)
            return string.Format(CultureInfo.CurrentCulture, Messages.PointsEntree_Validation_CaTooLong, MaxLength);
        // "PRIVATE KEY", "RSA PRIVATE KEY", "ENCRYPTED PRIVATE KEY"...: nothing is read or kept, and the reason is given.
        return pem.Contains("PRIVATE KEY", StringComparison.OrdinalIgnoreCase) ? Messages.PointsEntree_Validation_CaPrivateKey : null;
    }

    private static X509Certificate2? Load(ReadOnlySpan<char> base64, int length)
    {
        var der = new byte[length];
        if (!Convert.TryFromBase64Chars(base64, der, out var written))
            return null;
        try
        {
            return X509CertificateLoader.LoadCertificate(der.AsSpan(0, written));
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    private static void DisposeAll(X509Certificate2Collection certificates)
    {
        foreach (var certificate in certificates)
            certificate.Dispose();
    }
}
