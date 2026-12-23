using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Wilco.Portail;

/// <summary>Loading of the screens' certificate: an unreadable file turns off the screens instead of bringing down the whole portal.</summary>
public static class ChargeurEcrans
{
    public sealed record Chargement(X509Certificate2? Certificat, string? Erreur);

    public static Chargement Charger(string certificat, string cle)
    {
        try
        {
            return new Chargement(X509Certificate2.CreateFromPemFile(certificat, cle), null);
        }
        catch (Exception ex) when (ex is CryptographicException or IOException or ArgumentException or UnauthorizedAccessException)
        {
            return new Chargement(null, ex.GetType().Name);
        }
    }
}
