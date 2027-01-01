using System.Security.Cryptography;
using System.Text;

namespace Wilco.Api.Tunnel;

/// <summary>The same steps for a module of contract 3: no datacenter, its own code to compare, and a person who types that code.</summary>
public sealed partial class ServiceEnrolement
{
    /// <summary>Wrong codes after which an enrolment is cancelled.</summary>
    internal const int MostWrongCodes = 5;

    private readonly Dictionary<string, int> _WrongCodes = new(StringComparer.Ordinal);

    /// <summary>New enrolment and its token, given this once.</summary>
    internal (EnrolementConnecteur Enrolment, string Token) Invite(string name, string by)
    {
        var token = Base64Url(RandomNumberGenerator.GetBytes(32));
        var now = _Temps.GetUtcNow();
        lock (_Verrou)
        {
            var enrolment = new EnrolementConnecteur(NouvelId(name), Nom(name), [], EtatEnrolement.AttenteDemande, now, now + DureeJeton, by, JetonHache: Hacher(token));
            Ranger(enrolment);
            return (enrolment, token);
        }
    }

    /// <summary><see cref="Demander" /> with another code to compare, made of the public key of the request and of the authority. Null if refused.</summary>
    internal (string Id, ReponseDemande Answer)? RequestModule(string? token, string? request, Func<byte[], byte[], string> code)
    {
        lock (_Verrou)
        {
            if (AcInterne.ClePublique(request) is not { } key || Demander(token, request) is not { } answer || Awaiting(answer.Retrait) is not { } id)
                return null;
            Ranger(_Tous[id] with { Code = code(key, _Ac.Certificat.RawData) });
            return (id, answer);
        }
    }

    /// <summary>
    ///     <see cref="Lier" /> with the code that the person compared. Null if the enrolment does not wait for it, or if the code is another one; after a few
    ///     wrong ones, it is cancelled.
    /// </summary>
    internal EnrolementConnecteur? LinkModule(string id, string? code, string by)
    {
        lock (_Verrou)
        {
            if (Trouver(id) is not { Etat: EtatEnrolement.AttenteLiaison, Code: { } expected })
                return null;
            if (code is not null && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(code)))
            {
                _WrongCodes.Remove(id);
                return Lier(id, by);
            }

            if ((_WrongCodes[id] = _WrongCodes.GetValueOrDefault(id) + 1) >= MostWrongCodes)
            {
                _Logger.LogWarning("Enrolment {Id} cancelled: {Count} wrong codes", id, MostWrongCodes);
                _WrongCodes.Remove(id);
                Revoquer(id, lieAdmis: false);
            }

            return null;
        }
    }

    /// <summary>Enrolment that waits for its link with this ticket; null: none.</summary>
    internal string? Awaiting(string? ticket)
    {
        if (string.IsNullOrEmpty(ticket) || ticket.Length > 128)
            return null;
        var hash = Hacher(ticket);
        lock (_Verrou)
            return _Tous.Values.Select(Expirer).FirstOrDefault(e => e is { Etat: EtatEnrolement.AttenteLiaison, RetraitHache: { } h } && Egaux(h, hash))?.Id;
    }
}
