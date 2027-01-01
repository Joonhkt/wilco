using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Wilco.Portail;

/// <summary>Loading of the screens' certificate: an unreadable file turns off the screens instead of bringing down the whole portal.</summary>
public static class ChargeurEcrans
{
    /// <summary><paramref name="Chaine" />: the certificates that follow the first one in the file (intermediate authorities), sent with it.</summary>
    public sealed record Chargement(X509Certificate2? Certificat, string? Erreur, X509Certificate2Collection? Chaine = null);

    public static Chargement Charger(string certificat, string cle)
    {
        try
        {
            var charge = X509Certificate2.CreateFromPemFile(certificat, cle);
            var chaine = new X509Certificate2Collection();
            chaine.ImportFromPemFile(certificat);
            chaine.RemoveAt(0);
            return new Chargement(charge, null, chaine);
        }
        catch (Exception ex) when (ex is CryptographicException or IOException or ArgumentException or UnauthorizedAccessException)
        {
            return new Chargement(null, ex.GetType().Name);
        }
    }
}
