using Entities.Services;
using Wilco.Connecteur.Proxmox;
using Wilco.Contrats;

namespace Wilco.Connecteur.Zone.Passkeys;

/// <summary>What the guest of a write is for the operation that sends it (<see cref="InvitesCrees" />).</summary>
public enum OrigineInvite
{
    /// <summary>Another guest: the default, which the strictest rules refuse.</summary>
    Autre,

    /// <summary>Created under this operation number.</summary>
    Creee,

    /// <summary>Not known here: the core only chooses the proof to carry, the connector judges.</summary>
    NonJugee
}

/// <summary>
///     Guests created under an operation number: the actions that create one may only write to these. The acceptance of a creation proves nothing (Proxmox
///     looks for the number of a clone in the task only): a guest is created once its task has succeeded, read from Proxmox by the connector itself.
///     Also the orders that an operation sends once only. In memory: after a restart, nothing was created.
/// </summary>
internal sealed class InvitesCrees(TimeProvider temps)
{
    /// <summary>An operation is forgotten after this time; the rest of its action is then refused.</summary>
    private static readonly TimeSpan _Memoire = TimeSpan.FromDays(2);

    private readonly Lock _Verrou = new();
    private readonly List<Creation> _Creations = [];
    private readonly List<Unique> _Uniques = [];

    /// <summary>
    ///     True if another order of this kind already took the place of its operation (<see cref="JugeGestes.SorteUnique" />); otherwise this one takes it,
    ///     and keeps it even if its answer is lost. Refused, it gives it back (<see cref="Rendre" />).
    /// </summary>
    public bool DejaEnvoyee(Ordre ordre, ProxmoxWrite ecriture)
    {
        if (JugeGestes.SorteUnique(ecriture) is not { } sorte || OperationDe(ordre) is not { } operation)
            return false;
        lock (_Verrou)
        {
            _Uniques.RemoveAll(u => u.Le < temps.GetUtcNow() - _Memoire);
            if (_Uniques.Find(u => u.Operation == operation && u.Sorte == sorte) is { } pris)
                return pris.Ordre != ordre.Id;
            _Uniques.Add(new Unique(operation, sorte, ordre.Id, temps.GetUtcNow()));
            return false;
        }
    }

    /// <summary>This order did not leave.</summary>
    public void Rendre(Ordre ordre)
    {
        lock (_Verrou)
            _Uniques.RemoveAll(u => u.Ordre == ordre.Id);
    }

    /// <summary>Proxmox accepted the order, with this task if it gave one. A guest deleted or overwritten is no longer the one created, whoever asked.</summary>
    public void Acceptee(Ordre ordre, string? upid)
    {
        lock (_Verrou)
        {
            _Creations.RemoveAll(c => c.Le < temps.GetUtcNow() - _Memoire);
            if (RetirePar(ordre.Corps) is { } retire)
                _Creations.RemoveAll(c => c.Operation.Datacenter == ordre.Datacenter && c.Numero == retire);
            if (upid is not null && CreePar(ordre.Corps) is var (type, numero) && OperationDe(ordre) is { } operation)
                _Creations.Add(new Creation(operation, type, numero, upid, temps.GetUtcNow()));
        }
    }

    /// <summary>
    ///     What the guest of this write is for the operation; <paramref name="lireFin" /> gives the end of a task (null while it runs or cannot be read).
    /// </summary>
    public async Task<OrigineInvite> OrigineAsync(Ordre ordre, ProxmoxWrite ecriture, Func<string, Task<string?>> lireFin)
    {
        if (PorteePasskey.InviteDe(ecriture)?.Split('/') is not [var type, var numero] || OperationDe(ordre) is not { } operation)
            return OrigineInvite.Autre;
        List<Creation> attendues;
        lock (_Verrou)
            attendues = [.. _Creations.Where(c => c.Operation == operation && c.Type == type && c.Numero == numero)];

        foreach (var creation in attendues)
        {
            if (creation.Faite)
                return OrigineInvite.Creee;
            if (await lireFin(creation.Upid) is not { } fin)
                continue;
            lock (_Verrou)
            {
                if (TaskExitRules.Of(fin) is not (TaskExit.Ok or TaskExit.Warnings))
                    _Creations.Remove(creation);
                else if (_Creations.Contains(creation))
                {
                    // Its number was free: an older guest of that number is gone.
                    _Creations.RemoveAll(c => c != creation && c.Faite && c.Operation.Datacenter == operation.Datacenter && c.Numero == numero);
                    creation.Faite = true;
                    return OrigineInvite.Creee;
                }
            }
        }

        return OrigineInvite.Autre;
    }

    private static Operation? OperationDe(Ordre ordre) =>
        ordre is { Datacenter: { } datacenter, Emetteur: { Oid: { } oid, NumeroOperation: { } numero } } ? new Operation(oid, datacenter, numero) : null;

    /// <summary>Kind and number of the guest a write creates: a new one, a clone, or a restore that does not overwrite.</summary>
    private static (string Type, string Numero)? CreePar(CorpsOrdre corps) =>
        corps is Ecriture ecriture && EstMethode(ecriture, "POST") ? PorteePasskey.Segments(ecriture.Chemin) switch
        {
            ["nodes", _, "qemu" or "lxc"] s when Champ(ecriture, "force") is null && Champ(ecriture, "vmid") is { } numero => (s[2], numero),
            ["nodes", _, "qemu" or "lxc", _, "clone"] s when Champ(ecriture, "newid") is { } numero => (s[2], numero),
            _ => null
        } : null;

    /// <summary>Number of the guest an order deletes or overwrites.</summary>
    private static string? RetirePar(CorpsOrdre corps) => corps switch
    {
        Geste { Nom: GestesVm.Restaurer } geste when CatalogueVm.Argument(geste, GestesVm.Force) == "1" => CatalogueVm.Argument(geste, GestesVm.VmId),
        Ecriture ecriture => PorteePasskey.Segments(ecriture.Chemin) switch
        {
            ["nodes", _, "qemu" or "lxc", var numero] when EstMethode(ecriture, "DELETE") => numero,
            ["nodes", _, "qemu" or "lxc"] when EstMethode(ecriture, "POST") && Champ(ecriture, "force") is not null => Champ(ecriture, "vmid"),
            _ => null
        },
        _ => null
    };

    private static bool EstMethode(Ecriture ecriture, string methode) => string.Equals(ecriture.Methode, methode, StringComparison.OrdinalIgnoreCase);

    private static string? Champ(Ecriture ecriture, string nom) => ecriture.Formulaire.FirstOrDefault(c => c.Nom == nom)?.Valeur;

    private sealed record Operation(string Oid, string Datacenter, string Numero);

    private sealed record Unique(Operation Operation, string Sorte, string Ordre, DateTimeOffset Le);

    private sealed class Creation(Operation operation, string type, string numero, string upid, DateTimeOffset le)
    {
        public Operation Operation { get; } = operation;
        public string Type { get; } = type;
        public string Numero { get; } = numero;
        public string Upid { get; } = upid;
        public DateTimeOffset Le { get; } = le;

        /// <summary>Its task has succeeded.</summary>
        public bool Faite { get; set; }
    }
}
