using System.Globalization;
using Microsoft.Data.Sqlite;
using Wilco.Contrats;

namespace Wilco.Portail;

/// <summary>Local state of a request on the portal side.</summary>
public enum EtatDemande
{
    /// <summary>Not yet sent to the core (link cut, or waiting for the core's next message).</summary>
    EnAttente,

    /// <summary>Sent once, never resent; outcome not yet received.</summary>
    Transmise,
    Acceptee,
    Refusee,
}

/// <summary>Request as seen by the portal.</summary>
public sealed record DemandeLocale(DemandePortail Demande, EtatDemande Etat, string? Code);

/// <summary>View of a client and the time the core pushed it ("data from N s ago").</summary>
public sealed record VueRecue(VueClient Vue, DateTimeOffset Recue);

/// <summary>
///     Local storage of the portal (SQLite): last view pushed by the core, client by client, and request queue. The portal touches no
///     other database. A request is only accepted into the queue on a server of that client's view.
/// </summary>
public sealed class MagasinPortail
{
    private readonly string _Connexion;
    private readonly Lock _Verrou = new();

    public MagasinPortail(string chemin)
    {
        Preparer(chemin);
        // Never created by an opening: a file that disappears while the portal runs is an error, not a new empty database.
        _Connexion = new SqliteConnectionStringBuilder { DataSource = chemin, Pooling = false, Mode = SqliteOpenMode.ReadWrite }.ToString();
        using var cnx = Ouvrir();
        Executer(cnx, """
            CREATE TABLE IF NOT EXISTS vues (client TEXT PRIMARY KEY, json BLOB NOT NULL, recue TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS demandes (id TEXT PRIMARY KEY, client TEXT NOT NULL, serveur TEXT NOT NULL, geste TEXT NOT NULL,
              personne TEXT NOT NULL, emise TEXT NOT NULL, etat TEXT NOT NULL, code TEXT);
            CREATE TABLE IF NOT EXISTS lien (cle TEXT PRIMARY KEY, valeur TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS sessions_fermees (id TEXT PRIMARY KEY, jusqua TEXT NOT NULL);
            CREATE INDEX IF NOT EXISTS ix_demandes_client_emise ON demandes (client, emise);
            CREATE INDEX IF NOT EXISTS ix_demandes_etat ON demandes (etat);
            """);
        // Database from before restores: column added once ("sauvegarde|mode|demarrer|confirmation", empty outside restores).
        using (var info = Commande(cnx, "SELECT COUNT(*) FROM pragma_table_info('demandes') WHERE name = 'restauration'"))
            if (Convert.ToInt32(info.ExecuteScalar(), CultureInfo.InvariantCulture) == 0)
                Executer(cnx, "ALTER TABLE demandes ADD COLUMN restauration TEXT");
        // Database from before partners: partner code of each view, to read a partner's clients in one query.
        using (var info = Commande(cnx, "SELECT COUNT(*) FROM pragma_table_info('vues') WHERE name = 'partenaire'"))
            if (Convert.ToInt32(info.ExecuteScalar(), CultureInfo.InvariantCulture) == 0)
                Executer(cnx, "ALTER TABLE vues ADD COLUMN partenaire TEXT");
        // Database from before the send time: a request expires from the time it was sent, not from the time it was issued.
        using (var info = Commande(cnx, "SELECT COUNT(*) FROM pragma_table_info('demandes') WHERE name = 'transmise'"))
            if (Convert.ToInt32(info.ExecuteScalar(), CultureInfo.InvariantCulture) == 0)
                Executer(cnx, "ALTER TABLE demandes ADD COLUMN transmise TEXT");
    }

    /// <summary>
    ///     File of the database, for the portal only (requests, people, closed sessions). Absent: created. Emptied (interrupted copy, full
    ///     disk): refused, otherwise the portal would start over in silence without its closed sessions nor its pending requests.
    /// </summary>
    private static void Preparer(string chemin)
    {
        if (!File.Exists(chemin))
        {
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
            if (!OperatingSystem.IsWindows())
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            new FileStream(chemin, options).Dispose();
            return;
        }

        if (new FileInfo(chemin).Length == 0)
            throw new InvalidOperationException($"Base du portail vide ({chemin}) : restaurez-la, ou effacez ce fichier pour repartir de zéro.");
        ReserverAuPortail(chemin, UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }

    /// <summary>Rights of a file or folder that already exists brought back to the portal alone; a volume that refuses it changes nothing.</summary>
    internal static void ReserverAuPortail(string chemin, UnixFileMode droits)
    {
        if (OperatingSystem.IsWindows())
            return;
        try
        {
            File.SetUnixFileMode(chemin, droits);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            // File of another owner, or file system without rights: read as before.
        }
    }

    /// <summary>
    ///     An in-place restore runs in the background on the core side (awaited shutdown, then restore): its outcome comes back well after
    ///     the validity of the other actions; it only expires after this duration since it was sent.
    /// </summary>
    public static readonly TimeSpan ValiditeRestaurationDefaut = TimeSpan.FromHours(6);

    /// <summary>Replaces all the views with the pushed ones (an absent client loses its own).</summary>
    public void RemplacerVues(PousseeVues poussee, DateTimeOffset recue)
    {
        lock (_Verrou)
        {
            using var cnx = Ouvrir();
            using var tx = cnx.BeginTransaction();
            Executer(cnx, "DELETE FROM vues", tx);
            foreach (var vue in poussee.Vues)
            {
                using var cmd = Commande(cnx, "INSERT INTO vues (client, json, recue, partenaire) VALUES ($c, $j, $r, $p)", tx);
                cmd.Parameters.AddWithValue("$c", vue.Client);
                cmd.Parameters.AddWithValue("$p", (object?)vue.Partenaire ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$j", SerialisationSync.Ecrire(new PousseeVues(poussee.V, poussee.Emise, [vue])));
                cmd.Parameters.AddWithValue("$r", Texte(recue));
                cmd.ExecuteNonQuery();
            }

            Ecrire(cnx, tx, "derniere-reception", Texte(recue));
            tx.Commit();
        }
    }

    /// <summary>View of a client, or null if it has none (never that of another).</summary>
    public VueRecue? LireVue(string client)
    {
        lock (_Verrou)
        {
            using var cnx = Ouvrir();
            using var cmd = Commande(cnx, "SELECT json, recue FROM vues WHERE client = $c");
            cmd.Parameters.AddWithValue("$c", client);
            using var lecteur = cmd.ExecuteReader();
            if (!lecteur.Read() || SerialisationSync.Lire((byte[])lecteur[0]) is not PousseeVues { Vues: [var vue] }
                                || !string.Equals(vue.Client, client, StringComparison.Ordinal))
                return null;
            return new VueRecue(vue, Date(lecteur.GetString(1)));
        }
    }

    /// <summary>Views of a partner's clients (code pushed by the core), by name; never those of another partner.</summary>
    public IReadOnlyList<VueRecue> LireVuesPartenaire(string partenaire)
    {
        lock (_Verrou)
        {
            using var cnx = Ouvrir();
            using var cmd = Commande(cnx, "SELECT json, recue, client FROM vues WHERE partenaire = $p");
            cmd.Parameters.AddWithValue("$p", partenaire);
            using var lecteur = cmd.ExecuteReader();
            var liste = new List<VueRecue>();
            while (lecteur.Read())
                if (SerialisationSync.Lire((byte[])lecteur[0]) is PousseeVues { Vues: [var vue] } && string.Equals(vue.Partenaire, partenaire, StringComparison.Ordinal)
                                                                                                  && string.Equals(vue.Client, lecteur.GetString(2), StringComparison.Ordinal))
                    liste.Add(new VueRecue(vue, Date(lecteur.GetString(1))));
            return [.. liste.OrderBy(v => v.Vue.Nom, StringComparer.CurrentCulture)];
        }
    }

    /// <summary>Stores the active theme pushed by the core (JSON), to serve it again after a restart.</summary>
    public void RangerTheme(string json)
    {
        lock (_Verrou)
        {
            using var cnx = Ouvrir();
            using var tx = cnx.BeginTransaction();
            Ecrire(cnx, tx, "theme", json);
            tx.Commit();
        }
    }

    /// <summary>Stored theme (JSON), or null if the core never pushed one.</summary>
    public string? LireTheme()
    {
        lock (_Verrou)
        {
            using var cnx = Ouvrir();
            using var cmd = Commande(cnx, "SELECT valeur FROM lien WHERE cle = 'theme'");
            return cmd.ExecuteScalar() as string;
        }
    }

    /// <summary>Last message received from the core, or null if never.</summary>
    public DateTimeOffset? DerniereReception()
    {
        lock (_Verrou)
        {
            using var cnx = Ouvrir();
            using var cmd = Commande(cnx, "SELECT valeur FROM lien WHERE cle = 'derniere-reception'");
            return cmd.ExecuteScalar() is string valeur ? Date(valeur) : null;
        }
    }

    /// <summary>Age of the data in seconds ("data from N s ago"), null if nothing has ever been received.</summary>
    public long? AgeSecondes(DateTimeOffset maintenant) =>
        DerniereReception() is { } recue ? Math.Max(0, (long)(maintenant - recue).TotalSeconds) : null;

    /// <summary>
    ///     Queues a request. Refusal (null) if the server is not in this client's view or if the format is wrong: the core rechecks anyway.
    /// </summary>
    public DemandePortail? Demander(string client, string serveur, GestePortail geste, string personne, DateTimeOffset maintenant,
        Restauration? restauration = null) => Demander(client, serveur, geste, personne, maintenant, restauration, uneFois: false, out _);

    /// <summary>
    ///     <see cref="Demander(string, string, GestePortail, string, DateTimeOffset, Restauration?)" />, only once: if there is already a
    ///     request in progress (pending or sent) for this server and this action, nothing is written and <paramref name="deja" /> says so.
    ///     The check and the write are done under the same lock: two submissions of the same form do not make two actions.
    /// </summary>
    public DemandePortail? DemanderUneFois(string client, string serveur, GestePortail geste, string personne, DateTimeOffset maintenant,
        Restauration? restauration, out bool deja) => Demander(client, serveur, geste, personne, maintenant, restauration, uneFois: true, out deja);

    private DemandePortail? Demander(string client, string serveur, GestePortail geste, string personne, DateTimeOffset maintenant,
        Restauration? restauration, bool uneFois, out bool deja)
    {
        deja = false;
        var demande = new DemandePortail(Guid.NewGuid().ToString("D"), client, serveur, geste, personne, maintenant, restauration);
        // A restore only targets a backup from the list of THIS server in the view of THIS client.
        if (!RegleSync.EstBienFormee(demande) || LireVue(client) is not { } vue || vue.Vue.Serveurs.FirstOrDefault(s => s.Id == serveur) is not { } visee
            || (restauration is not null && (visee.Sauvegardes ?? []).All(b => b.Id != restauration.Sauvegarde)))
            return null;
        lock (_Verrou)
        {
            using var cnx = Ouvrir();
            if (uneFois)
            {
                using var enCours = Commande(cnx, "SELECT COUNT(*) FROM demandes WHERE client = $c AND serveur = $s AND geste = $g AND etat IN ('EnAttente', 'Transmise')");
                enCours.Parameters.AddWithValue("$c", client);
                enCours.Parameters.AddWithValue("$s", serveur);
                enCours.Parameters.AddWithValue("$g", geste.ToString());
                if (Convert.ToInt32(enCours.ExecuteScalar(), CultureInfo.InvariantCulture) > 0)
                {
                    deja = true;
                    return null;
                }
            }

            using var cmd = Commande(cnx, """
                INSERT INTO demandes (id, client, serveur, geste, personne, emise, etat, restauration) VALUES ($i, $c, $s, $g, $p, $e, $t, $r)
                """);
            cmd.Parameters.AddWithValue("$r", restauration is null ? DBNull.Value : EcrireRestauration(restauration));
            cmd.Parameters.AddWithValue("$i", demande.Id);
            cmd.Parameters.AddWithValue("$c", client);
            cmd.Parameters.AddWithValue("$s", serveur);
            cmd.Parameters.AddWithValue("$g", geste.ToString());
            cmd.Parameters.AddWithValue("$p", personne);
            cmd.Parameters.AddWithValue("$e", Texte(maintenant));
            cmd.Parameters.AddWithValue("$t", nameof(EtatDemande.EnAttente));
            cmd.ExecuteNonQuery();
        }

        return demande;
    }

    /// <summary>
    ///     Pending requests, marked as sent (with the time) in the same transaction: each one leaves only once. With
    ///     <paramref name="validite" />, a request "sent" longer ago than the validity (outcome never came back: core restarted in between)
    ///     is expired without being resent (the core may have executed it: never replayed); it no longer blocks the action. A restore waits
    ///     <paramref name="validiteRestauration" /> (<see cref="ValiditeRestaurationDefaut" /> without a value). An unreadable request
    ///     (unknown action after a rollback to an earlier version) is refused (format), never sent.
    /// </summary>
    public IReadOnlyList<DemandePortail> PrendreATransmettre(DateTimeOffset? maintenant = null, TimeSpan? validite = null, TimeSpan? validiteRestauration = null)
    {
        lock (_Verrou)
        {
            using var cnx = Ouvrir();
            using var tx = cnx.BeginTransaction();
            if (maintenant is { } now && validite is { } duree)
            {
                using var expire = Commande(cnx, $"""
                    UPDATE demandes SET etat = 'Refusee', code = $c WHERE etat = 'Transmise'
                      AND COALESCE(transmise, emise) < CASE WHEN geste = '{nameof(GestePortail.Restaurer)}' THEN $limiteRestauration ELSE $limite END
                    """, tx);
                expire.Parameters.AddWithValue("$c", CodesDemande.Expiree);
                expire.Parameters.AddWithValue("$limite", Texte(now - duree));
                expire.Parameters.AddWithValue("$limiteRestauration", Texte(now - Max(duree, validiteRestauration ?? ValiditeRestaurationDefaut)));
                expire.ExecuteNonQuery();
            }

            var demandes = new List<DemandePortail>();
            foreach (var (id, demande) in LireIds(cnx, "WHERE etat = 'EnAttente' ORDER BY emise", tx))
            {
                using var marque = Commande(cnx, "UPDATE demandes SET etat = $t, code = $c, transmise = $h WHERE id = $i", tx);
                marque.Parameters.AddWithValue("$t", demande is null ? nameof(EtatDemande.Refusee) : nameof(EtatDemande.Transmise));
                marque.Parameters.AddWithValue("$c", demande is null ? CodesDemande.Format : DBNull.Value);
                // Without a clock (call without a time): no send time, the issue time counts as before.
                marque.Parameters.AddWithValue("$h", maintenant is { } heure ? Texte(heure) : DBNull.Value);
                marque.Parameters.AddWithValue("$i", id);
                marque.ExecuteNonQuery();
                if (demande is not null)
                    demandes.Add(demande.Demande);
            }

            tx.Commit();
            return demandes;
        }
    }

    private static TimeSpan Max(TimeSpan a, TimeSpan b) => a > b ? a : b;

    /// <summary>Deletes finished requests (accepted or refused) older than <paramref name="conservation" />.</summary>
    public int Purger(DateTimeOffset maintenant, TimeSpan conservation)
    {
        lock (_Verrou)
        {
            using var cnx = Ouvrir();
            using var cmd = Commande(cnx, "DELETE FROM demandes WHERE etat IN ('Acceptee', 'Refusee') AND emise < $limite");
            cmd.Parameters.AddWithValue("$limite", Texte(maintenant - conservation));
            return cmd.ExecuteNonQuery();
        }
    }

    /// <summary>
    ///     Closes a session at logout: its cookie, even replayed, no longer opens anything until <paramref name="jusqua" /> (its absolute
    ///     end, beyond which it is refused anyway). Closed sessions whose end has passed are forgotten along the way.
    /// </summary>
    public void FermerSession(string id, DateTimeOffset jusqua, DateTimeOffset maintenant)
    {
        lock (_Verrou)
        {
            using var cnx = Ouvrir();
            using var tx = cnx.BeginTransaction();
            using (var purge = Commande(cnx, "DELETE FROM sessions_fermees WHERE jusqua < $maintenant", tx))
            {
                purge.Parameters.AddWithValue("$maintenant", Texte(maintenant));
                purge.ExecuteNonQuery();
            }

            using (var cmd = Commande(cnx, "INSERT OR REPLACE INTO sessions_fermees (id, jusqua) VALUES ($id, $jusqua)", tx))
            {
                cmd.Parameters.AddWithValue("$id", id);
                cmd.Parameters.AddWithValue("$jusqua", Texte(jusqua));
                cmd.ExecuteNonQuery();
            }

            tx.Commit();
        }
    }

    /// <summary>True if the session was closed by a logout.</summary>
    public bool SessionFermee(string id)
    {
        lock (_Verrou)
        {
            using var cnx = Ouvrir();
            using var cmd = Commande(cnx, "SELECT COUNT(*) FROM sessions_fermees WHERE id = $id");
            cmd.Parameters.AddWithValue("$id", id);
            return Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture) > 0;
        }
    }

    /// <summary>Records that a confirmation from the core has just arrived without a change of view (data age reset to zero).</summary>
    public void NoterConfirmation(DateTimeOffset recue)
    {
        lock (_Verrou)
        {
            using var cnx = Ouvrir();
            using var tx = cnx.BeginTransaction();
            Ecrire(cnx, tx, "derniere-reception", Texte(recue));
            tx.Commit();
        }
    }

    /// <summary>
    ///     Records the received outcomes; an outcome for an unknown request is ignored. An outcome arriving after expiry by the portal
    ///     (action longer than the validity) replaces "too old": the real outcome is shown.
    /// </summary>
    public void AppliquerIssues(IssuesDemandes issues)
    {
        lock (_Verrou)
        {
            using var cnx = Ouvrir();
            using var tx = cnx.BeginTransaction();
            foreach (var issue in issues.Issues)
            {
                using var cmd = Commande(cnx, "UPDATE demandes SET etat = $t, code = $c WHERE id = $i AND (etat = 'Transmise' OR (etat = 'Refusee' AND code = $expiree))", tx);
                cmd.Parameters.AddWithValue("$expiree", CodesDemande.Expiree);
                cmd.Parameters.AddWithValue("$t", issue.Statut == StatutDemande.Acceptee ? nameof(EtatDemande.Acceptee) : nameof(EtatDemande.Refusee));
                cmd.Parameters.AddWithValue("$c", (object?)issue.Code ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$i", issue.Id);
                cmd.ExecuteNonQuery();
            }

            tx.Commit();
        }
    }

    /// <summary>Requests of a client (never those of another).</summary>
    public IReadOnlyList<DemandeLocale> LireDemandes(string client)
    {
        lock (_Verrou)
        {
            using var cnx = Ouvrir();
            return Lire(cnx, "WHERE client = $c ORDER BY emise DESC", client, null);
        }
    }

    // Unreadable rows (unknown action or state: rollback to an earlier version, row written by hand) kept off the screens.
    private static List<DemandeLocale> Lire(SqliteConnection cnx, string filtre, string? client, SqliteTransaction? tx) =>
        [.. LireIds(cnx, filtre, tx, client).Select(l => l.Demande).OfType<DemandeLocale>()];

    private static List<(string Id, DemandeLocale? Demande)> LireIds(SqliteConnection cnx, string filtre, SqliteTransaction? tx, string? client = null)
    {
        using var cmd = Commande(cnx, "SELECT id, client, serveur, geste, personne, emise, etat, code, restauration FROM demandes " + filtre, tx);
        if (client is not null)
            cmd.Parameters.AddWithValue("$c", client);
        using var l = cmd.ExecuteReader();
        var liste = new List<(string, DemandeLocale?)>();
        while (l.Read())
        {
            if (!Enum.TryParse<GestePortail>(l.GetString(3), out var geste) || !Enum.IsDefined(geste)
                || !Enum.TryParse<EtatDemande>(l.GetString(6), out var etat) || !Enum.IsDefined(etat)
                || !DateTimeOffset.TryParse(l.GetString(5), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var emise))
            {
                liste.Add((l.GetString(0), null));
                continue;
            }

            var demande = new DemandePortail(l.GetString(0), l.GetString(1), l.GetString(2), geste, l.GetString(4), emise,
                l.IsDBNull(8) ? null : LireRestauration(l.GetString(8)));
            liste.Add((l.GetString(0), new DemandeLocale(demande, etat, l.IsDBNull(7) ? null : l.GetString(7))));
        }

        return liste;
    }

    private static string EcrireRestauration(Restauration r) =>
        string.Join('|', r.Sauvegarde, r.Mode, r.Demarrer ? "1" : "0", r.Confirmation ?? "");

    private static Restauration? LireRestauration(string texte) =>
        texte.Split('|') is [var sauvegarde, var mode, var demarrer, var confirmation] && Enum.TryParse<ModeRestauration>(mode, out var m)
            ? new Restauration(sauvegarde, m, demarrer == "1", confirmation.Length == 0 ? null : confirmation)
            : null;

    private SqliteConnection Ouvrir()
    {
        var cnx = new SqliteConnection(_Connexion);
        cnx.Open();
        return cnx;
    }

    private static SqliteCommand Commande(SqliteConnection cnx, string sql, SqliteTransaction? tx = null)
    {
        var cmd = cnx.CreateCommand();
        cmd.CommandText = sql;
        cmd.Transaction = tx;
        return cmd;
    }

    private static void Executer(SqliteConnection cnx, string sql, SqliteTransaction? tx = null)
    {
        using var cmd = Commande(cnx, sql, tx);
        cmd.ExecuteNonQuery();
    }

    private static void Ecrire(SqliteConnection cnx, SqliteTransaction tx, string cle, string valeur)
    {
        using var cmd = Commande(cnx, "INSERT INTO lien (cle, valeur) VALUES ($k, $v) ON CONFLICT (cle) DO UPDATE SET valeur = $v", tx);
        cmd.Parameters.AddWithValue("$k", cle);
        cmd.Parameters.AddWithValue("$v", valeur);
        cmd.ExecuteNonQuery();
    }

    private static string Texte(DateTimeOffset date) => date.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    private static DateTimeOffset Date(string texte) => DateTimeOffset.Parse(texte, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
}
