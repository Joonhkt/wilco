using Wilco.Connecteur.Coffre;

namespace Wilco.Connecteur.Host;

/// <summary>
///     Secrets placed by hand in the vault of the connector VM (root, on the VM): the provisioning token of a datacenter of the zone
///     (<c>wilco-connecteur jeton-provisionnement &lt;datacenter&gt;</c>, secret read from standard input, never as an argument or on screen).
///     An empty input removes the token (provisioning stopped).
/// </summary>
internal static class CoffreHote
{
    public static int JetonProvisionnement(ICoffreSecrets coffre, string datacenter, IReadOnlyCollection<string> datacenters, TextReader entree, TextWriter sortie,
        TextWriter erreurs)
    {
        if (!datacenters.Contains(datacenter, StringComparer.Ordinal))
        {
            erreurs.WriteLine($"Datacenter « {datacenter} » inconnu de ce connecteur.");
            return 1;
        }

        var secret = (entree.ReadLine() ?? "").Trim();
        if (secret.Length == 0)
        {
            sortie.WriteLine(coffre.Effacer(CleSecret.DuProvisionnement(datacenter))
                ? $"Jeton de provisionnement de {datacenter} retiré."
                : $"Aucun jeton de provisionnement pour {datacenter}.");
            return 0;
        }

        coffre.Ecrire(CleSecret.DuProvisionnement(datacenter), secret);
        sortie.WriteLine($"Jeton de provisionnement de {datacenter} posé dans le coffre.");
        return 0;
    }
}
