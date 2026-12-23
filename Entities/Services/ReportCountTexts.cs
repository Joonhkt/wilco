using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>
///     Report counts with the right agreement: "1 VM read", "2 VMs read", "1 of 1 VM protected", in the language of
///     whoever is looking; a single place for the tiles of the Reports home, Services, Vulnerabilities, Installed and Backups.
/// </summary>
public static class ReportCountTexts
{
    /// <summary>"3 VM lues sur 5" (Services, per datacenter).</summary>
    public static string ReadOf(int read, int running) =>
        T(Words.Of(read, "{0} VM lue sur {1}", "{0} VM lues sur {1}"), read, running);

    /// <summary>"services · 3 VM lues sur 5" (Services tile).</summary>
    public static string ServicesRead(int services, int read, int running) => (services, read) switch
    {
        (1, 1) => T("service · {0} VM lue sur {1}", read, running),
        (1, _) => T("service · {0} VM lues sur {1}", read, running),
        (_, 1) => T("services · {0} VM lue sur {1}", read, running),
        _ => T("services · {0} VM lues sur {1}", read, running)
    };

    /// <summary>"services sur 3 VM · toutes lues", "services sur 3 VM lues sur 5" (Services tile of the Reports home).</summary>
    public static string ServicesOn(int services, int read, int running)
    {
        var head = (services == 1, read == 1) switch
        {
            (true, true) => T("service sur {0} VM@@une", read),
            (true, false) => T("service sur {0} VM", read),
            (false, true) => T("services sur {0} VM@@une", read),
            _ => T("services sur {0} VM", read)
        };
        return head + (read >= running
            ? read == 1 ? T(" · lue") : T(" · toutes lues")
            : read == 1 ? T(" lue sur {0}", running) : T(" lues sur {0}", running));
    }

    /// <summary>"logiciels à risque sur 3 VM lues" (Vulnerabilities tile).</summary>
    public static string AtRiskOn(int atRisk, int read) => (atRisk == 1, read == 1) switch
    {
        (true, true) => T("logiciel à risque sur {0} VM lue", read),
        (true, false) => T("logiciel à risque sur {0} VM lues", read),
        (false, true) => T("logiciels à risque sur {0} VM lue", read),
        _ => T("logiciels à risque sur {0} VM lues", read)
    };

    /// <summary>"3 sur 5 VM protégées" (Backups tile): the agreement follows the total.</summary>
    public static string ProtectedOf(int protectedGuests, int guests) =>
        T(Words.Of(guests, "{0} sur {1} VM protégée", "{0} sur {1} VM protégées"), protectedGuests, guests);

    /// <summary>"3 sur 5 sauvegardées depuis moins de 24 h" (backups report).</summary>
    public static string SavedOf(int protectedGuests, int guests, int hours) => guests == 1
        ? T("{0} sur {1} sauvegardée depuis moins de {2} h", protectedGuests, guests, hours)
        : T("{0} sur {1} sauvegardées depuis moins de {2} h", protectedGuests, guests, hours);

    /// <summary>"toutes sauvegardées depuis moins de 24 h", "sauvegardée depuis moins de 24 h" for a single VM.</summary>
    public static string AllSaved(int guests, int hours) =>
        guests == 1 ? T("sauvegardée depuis moins de {0} h", hours) : T("toutes sauvegardées depuis moins de {0} h", hours);

    /// <summary>Coverage tile of Vulnerabilities: "VMs read, all of them", "VM lues · 2 non lues : pourquoi".</summary>
    public static string ReadCover(int read, int unread) => (read == 1, unread) switch
    {
        (true, 0) => T("VM lue, la seule"),
        (false, 0) => T("VM lues, toutes"),
        (true, 1) => T("VM lue · {0} non lue", unread),
        (true, _) => T("VM lue · {0} non lues", unread),
        (false, 1) => T("VM lues · {0} non lue", unread),
        _ => T("VM lues · {0} non lues", unread)
    };

    /// <summary>"3 VM lues : aucune faille connue, aucun logiciel en fin de support."</summary>
    public static string NothingFound(int read) => read == 1
        ? T("{0} VM lue : aucune faille connue, aucun logiciel en fin de support.", read)
        : T("{0} VM lues : aucune faille connue, aucun logiciel en fin de support.", read);

    /// <summary>Sentence of Installed before a search.</summary>
    public static string SearchPrompt(int read) => read == 1
        ? T("Cherchez un paquet sur la VM lue : ses versions, son système, s'il est à mettre à jour.")
        : T("Cherchez un paquet sur les {0} VM lues : ses versions, ses systèmes, les VM à mettre à jour.", read);

    /// <summary>Searched package, found nowhere.</summary>
    public static string NotFound(string query, int read) => read == 1
        ? T("{0} : pas sur la VM lue.", query)
        : T("{0} : sur aucune des {1} VM lues.", query, read);
}
