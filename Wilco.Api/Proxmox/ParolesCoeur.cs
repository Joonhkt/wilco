using System.Security.Cryptography;
using Entities.Settings;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Services;
using Wilco.Contrats;
using Wilco.Contrats.Modules;

namespace Wilco.Api.Proxmox;

/// <summary>
///     What the core tells a connector that takes its word (<see cref="Approbations.Coeur" />): one random identifier for each arming of a person on a datacenter,
///     taken back when the person disarms. In memory, like the arming itself.
/// </summary>
internal sealed class ParolesCoeur(IArmingService arming, ISettingsService settings, TimeProvider temps)
{
    /// <summary>Operations that one identifier covers, the most that a connector takes; then another one.</summary>
    internal const int OperationsMax = 100;

    // A connector takes 25 hours at most.
    private static readonly TimeSpan _PlusLongue = TimeSpan.FromHours(24);

    /// <summary>Left at least to an identifier that is given again.</summary>
    private static readonly TimeSpan _Reste = TimeSpan.FromMinutes(2);
    private readonly Lock _Verrou = new();
    private readonly List<Donnee> _Donnees = [];

    private sealed record Donnee(string Qui, string Connecteur, Proof.Armed Mot)
    {
        public HashSet<string> Operations { get; } = new(StringComparer.Ordinal);
    }

    /// <summary>For an order that the core just allowed. An API key gets an identifier for each order, a job has its own; without an arming, one for this operation.</summary>
    public Proof.Armed Donner(AppUser user, DatacenterRecord datacenter, Ordre ordre)
    {
        var maintenant = temps.GetUtcNow();
        var arme = arming.Status(user.ArmingId, datacenter).ArmedUntil is { } jusque && jusque > maintenant ? jusque : (DateTimeOffset?)null;
        // What a passkey signed here, or an approval, is no arming: this operation alone, for the time of one.
        var nombre = arme is null || user.TokenId is not null ? 1 : OperationsMax;
        var fin = arme ?? maintenant + TimeSpan.FromMinutes(Math.Max(1, settings.GetInteger(SecuritySettings.ArmingMinutes)));
        if (fin > maintenant + _PlusLongue)
            fin = maintenant + _PlusLongue;
        var assez = (fin < maintenant + _Reste ? fin : maintenant + _Reste).ToUnixTimeSeconds();
        var (job, operation) = (ordre.Emetteur.Job, ordre.Emetteur.NumeroOperation ?? ordre.Id);
        lock (_Verrou)
        {
            _Donnees.RemoveAll(d => d.Mot.End <= maintenant.ToUnixTimeSeconds());
            var donnee = user.TokenId is not null
                ? null
                : _Donnees.Find(d => (d.Qui, d.Connecteur, d.Mot.Place, d.Mot.Job) == (user.ArmingId, ordre.Connecteur, datacenter.Id, job) && d.Mot.Count == nombre && d.Mot.End >= assez
                                     && (d.Operations.Count < d.Mot.Count || d.Operations.Contains(operation)));
            if (donnee is null)
                _Donnees.Add(donnee = new Donnee(user.ArmingId, ordre.Connecteur, new Proof.Armed(Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32)), user.Id, job,
                    datacenter.Id, nombre, fin.ToUnixTimeSeconds())));
            donnee.Operations.Add(operation);
            return donnee.Mot;
        }
    }

    /// <summary>What the connectors must take back: used up too, for work may still run under it.</summary>
    public IReadOnlyList<(string Connecteur, PorteeRevoquee Parole)> Retirer(string qui, string datacenter)
    {
        lock (_Verrou)
        {
            var retirees = _Donnees.FindAll(d => d.Qui == qui && d.Mot.Place == datacenter);
            _Donnees.RemoveAll(retirees.Contains);
            return [.. retirees.Select(d => (d.Connecteur, new PorteeRevoquee(d.Mot.Arming, DateTimeOffset.FromUnixTimeSeconds(d.Mot.End))))];
        }
    }
}
