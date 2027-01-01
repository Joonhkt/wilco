using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace Wilco.Connecteur.Host;

/// <summary>
///     SSH keys of the nodes without a configured fingerprint: the first one seen is kept (state folder, never the configuration), then
///     required, restarts included. An unreadable file refuses the connection: it never becomes a first contact again.
/// </summary>
internal sealed class ClesHotesFichier(string chemin, ILogger logger)
{
    private static readonly JsonSerializerOptions _Json = new() { WriteIndented = true };
    private readonly Lock _Verrou = new();

    /// <summary>Fingerprint kept for this node, null before the first connection.</summary>
    public string? Lire(string datacenter, string noeud)
    {
        lock (_Verrou)
            return Toutes().GetValueOrDefault(Cle(datacenter, noeud));
    }

    /// <summary>Keeps the first fingerprint seen; false if another one was kept in the meantime, or if it cannot be written.</summary>
    public bool Retenir(string datacenter, string noeud, string empreinte)
    {
        lock (_Verrou)
        {
            try
            {
                var cles = Toutes();
                if (cles.TryGetValue(Cle(datacenter, noeud), out var connue))
                    return string.Equals(connue, empreinte, StringComparison.Ordinal);
                cles[Cle(datacenter, noeud)] = empreinte;
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(chemin))!);
                var provisoire = chemin + ".tmp";
                File.WriteAllBytes(provisoire, JsonSerializer.SerializeToUtf8Bytes(cles, _Json));
                File.Move(provisoire, chemin, true);
                logger.LogInformation("Clé SSH de {Datacenter}/{Noeud} retenue à la première connexion : {Empreinte}", datacenter, noeud, empreinte);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                logger.LogError(ex, "Clés SSH des nœuds illisibles ou non enregistrées ({Chemin}) : connexion refusée", chemin);
                return false;
            }
        }
    }

    private Dictionary<string, string> Toutes() =>
        File.Exists(chemin) ? JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllBytes(chemin), _Json) ?? [] : [];

    private static string Cle(string datacenter, string noeud) => datacenter + "/" + noeud;
}
