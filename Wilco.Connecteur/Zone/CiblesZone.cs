using Entities.Models;
using System.Net;
using System.Text.Json;
using Wilco.Connecteur.Bmc;
using Wilco.Connecteur.Ssh;

namespace Wilco.Connecteur.Zone;

/// <summary>
///     Targets of a zone known only to the out-of-stack connector: SSH address and key of the nodes, management boards and
///     their passwords, read on its VM. The core never sends them: an order only names the node or the board.
/// </summary>
public interface ICiblesZone
{
    /// <summary>Node reachable over SSH (address, retained host fingerprint) and maintenance key read on the VM, null if it is unknown.</summary>
    CibleSshZone? Ssh(string datacenter, string noeud);

    /// <summary>IPMI board designated by <c>hôte:port</c> (signed argument of the action), null if unknown.</summary>
    IpmiCible? Ipmi(string datacenter, string hote);

    /// <summary>Redfish board designated by its root <c>schéma://autorité</c> (signed argument of the action), null if unknown.</summary>
    RedfishCible? Redfish(string datacenter, string racine);
}

/// <summary>
///     Node of an out-of-stack zone and its maintenance key re-read on the connector VM: the key only goes to this command (the all-in-one
///     vault is not consulted), never to the core nor into a log.
/// </summary>
public sealed record CibleSshZone(SshNodeTarget Cible, string Cle)
{
    public override string ToString() => $"{nameof(CibleSshZone)} {{ Cible = {Cible}, Cle = *** }}";
}

/// <summary>Error codes of a board reading through the tunnel: the core turns them back into the usual error (screen message).</summary>
public static class CodesCarte
{
    /// <summary>Board unreachable, access refused or unreadable response.</summary>
    public const string Illisible = "carte-illisible";

    /// <summary>Board certificate changed (Redfish): the presented certificate travels in the details.</summary>
    public const string Certificat = "carte-certificat";
}

/// <summary>
///     Results of actions returned by the tunnel in <c>Resultat.Donnees</c>, pure core: output of a node command (code, host
///     fingerprint, stderr, lines capped to the end) and response of a Redfish action. Never a secret: the key and the passwords stay with the
///     connector.
/// </summary>
public static class SortiesGestes
{
    /// <summary>Maximum output characters kept (the end): the tunnel frame is limited to 1 MB.</summary>
    public const int MaxCaracteres = 200_000;

    /// <summary>Output of a node command, as JSON; the first lines are removed beyond <see cref="MaxCaracteres" />.</summary>
    public static JsonElement Commande(NodeShellResult sortie, IReadOnlyList<string> lignes)
    {
        var gardees = new List<string>();
        var total = 0;
        for (var i = lignes.Count - 1; i >= 0 && total + lignes[i].Length <= MaxCaracteres; i--)
        {
            gardees.Add(lignes[i]);
            total += lignes[i].Length;
        }

        gardees.Reverse();
        return JsonSerializer.SerializeToElement(new SortieCommande(sortie.ExitCode, sortie.HostKey, sortie.Stderr, gardees, gardees.Count < lignes.Count));
    }

    /// <summary>
    ///     Drops the first lines while more than <see cref="MaxCaracteres" /> remain (the output is still seen as cut); gives the size left,
    ///     line ends included.
    /// </summary>
    internal static long Alleger(List<string> lignes)
    {
        var (reste, premiere) = (0L, lignes.Count);
        while (premiere > 0 && reste <= 2L * MaxCaracteres)
            reste += lignes[--premiere].Length + 1;
        lignes.RemoveRange(0, premiere);
        return reste;
    }

    /// <summary>Output of a command read from a result; error if the shape is unexpected.</summary>
    public static (NodeShellResult Sortie, IReadOnlyList<string> Lignes) LireCommande(JsonElement? donnees)
    {
        var sortie = donnees is { ValueKind: JsonValueKind.Object } d ? d.Deserialize<SortieCommande>() : null;
        if (sortie is null)
            throw new InvalidOperationException("Sortie de commande illisible.");
        return (new NodeShellResult(sortie.Code, sortie.CleHote ?? "", sortie.Stderr ?? ""), sortie.Lignes ?? []);
    }

    /// <summary>Response of a Redfish action, as JSON.</summary>
    public static JsonElement Envoi(RedfishEnvoi envoi) =>
        JsonSerializer.SerializeToElement(new SortieRedfish((int)envoi.Status, envoi.Body, envoi.Location?.ToString(), envoi.Presented));

    /// <summary>Response of a Redfish action read from a result; error if the shape is unexpected.</summary>
    public static RedfishEnvoi LireEnvoi(JsonElement? donnees)
    {
        var envoi = donnees is { ValueKind: JsonValueKind.Object } d ? d.Deserialize<SortieRedfish>() : null;
        if (envoi is null)
            throw new InvalidOperationException("Réponse Redfish illisible.");
        return new RedfishEnvoi((HttpStatusCode)envoi.Statut, envoi.Corps,
            envoi.Location is { } location && Uri.TryCreate(location, UriKind.Absolute, out var uri) ? uri : null, envoi.Presente);
    }

    /// <summary>Power state read on an IPMI board, as JSON.</summary>
    public static JsonElement Alimentation(HostPowerState etat) => JsonSerializer.SerializeToElement(etat.ToString());

    /// <summary>Power state read from a result; error if the shape is unexpected.</summary>
    public static HostPowerState LireAlimentation(JsonElement? donnees) =>
        donnees is { ValueKind: JsonValueKind.String } d && Enum.TryParse<HostPowerState>(d.GetString(), false, out var etat) && Enum.IsDefined(etat)
            ? etat
            : throw new InvalidOperationException("Alimentation illisible.");

    /// <summary>Event log of an IPMI board, as JSON.</summary>
    public static JsonElement Evenements(IReadOnlyList<HardwareEventDto> evenements) => JsonSerializer.SerializeToElement(evenements);

    /// <summary>Log read from a result; error if the shape is unexpected.</summary>
    public static IReadOnlyList<HardwareEventDto> LireEvenements(JsonElement? donnees) =>
        (donnees is { ValueKind: JsonValueKind.Array } d ? d.Deserialize<List<HardwareEventDto>>() : null)
        ?? throw new InvalidOperationException("Journal de carte illisible.");

    private sealed record SortieCommande(int Code, string? CleHote, string? Stderr, List<string>? Lignes, bool Tronquee);

    private sealed record SortieRedfish(int Statut, JsonElement? Corps, string? Location, string? Presente);
}
