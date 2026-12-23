using Entities.Settings;
using Npgsql;

namespace Wilco.Api.Tunnel;

/// <summary>
///     Tunnel settings ("listening open", "tunnel address") read from the database BEFORE building the host: Kestrel must know its
///     ports at startup, before the settings services exist. Database not ready (first startup, missing table) or unreadable:
///     tunnel closed as by default, without stopping the API (listening takes effect at the next startup, as the setting says).
/// </summary>
public static class ReglagesTunnelDemarrage
{
    public static (bool Ouvert, string? Adresse) Lire(IConfiguration configuration)
    {
        if (configuration.GetConnectionString("Wilco") is not { Length: > 0 } connexion)
            return (false, null);
        try
        {
            var texte = new NpgsqlConnectionStringBuilder(connexion) { Pooling = false, Timeout = 3, CommandTimeout = 3 }.ConnectionString;
            using var connexionBase = new NpgsqlConnection(texte);
            connexionBase.Open();
            using var commande = new NpgsqlCommand("SELECT key, value FROM app_settings WHERE key = ANY(@cles)", connexionBase);
            commande.Parameters.AddWithValue("cles", new[] { InstallationSettings.TunnelOpen.Key, InstallationSettings.TunnelAddress.Key });
            using var lecteur = commande.ExecuteReader();
            return Lire(lecteur);
        }
        catch (Exception ex) when (ex is NpgsqlException or InvalidOperationException or System.Net.Sockets.SocketException or TimeoutException)
        {
            return (false, null);
        }
    }

    private static (bool Ouvert, string? Adresse) Lire(NpgsqlDataReader lecteur)
    {
        bool ouvert = false;
        string? adresse = null;
        while (lecteur.Read())
        {
            var (cle, valeur) = (lecteur.GetString(0), lecteur.GetString(1));
            if (cle == InstallationSettings.TunnelOpen.Key)
                ouvert = string.Equals(valeur, "true", StringComparison.OrdinalIgnoreCase);
            else if (cle == InstallationSettings.TunnelAddress.Key)
                adresse = valeur;
        }

        return (ouvert, adresse);
    }
}
