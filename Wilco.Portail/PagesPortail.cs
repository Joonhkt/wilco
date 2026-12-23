using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Unicode;
using Wilco.Contrats;

namespace Wilco.Portail;

/// <summary>Antiforgery token of a form (hidden field name and value).</summary>
public sealed record JetonFormulaire(string Champ, string Valeur);

/// <summary>What every logged-in page knows: who, which client, data freshness, settings.</summary>
public sealed record ContextePage(IdentitePortail Identite, string NomClient, long? AgeSecondes, ReglagesPortail Reglages, JetonFormulaire Jeton,
    DateTimeOffset Maintenant);

/// <summary>
///     HTML rendering of the screens: pure functions, all text coming from the core or the user is encoded, no script,
///     no inline style (the content security policy forbids them).
/// </summary>
public static class PagesPortail
{
    /// <summary>Loading indicator of the portal: the artificial horizon of the logo (same drawing as the core's LoadingSpinner, scale and edge marks hidden at this size); the theme image replaces it.</summary>
    private const string HorizonArtificiel =
        "<svg viewBox=\"0 0 64 64\" focusable=\"false\" aria-hidden=\"true\"><g class=\"as-cadran as-roulis\"><circle class=\"as-ciel\" cx=\"32\" cy=\"32\" r=\"32\"/>"
        + "<g class=\"as-disque\"><g class=\"as-tangage\"><rect class=\"as-sol\" x=\"-40\" y=\"32\" width=\"144\" height=\"80\"/><line class=\"as-horizon\" x1=\"-40\" y1=\"32\" x2=\"104\" y2=\"32\"/></g></g>"
        + "<path class=\"as-repere\" d=\"M32 8.2L28.2 14.4L35.8 14.4Z\"/></g>"
        + "<g class=\"as-avion\" transform=\"translate(32 32) scale(1.38) translate(-32 -34)\"><rect x=\"30.7\" y=\"25\" width=\"2.6\" height=\"8\" rx=\"1.3\"/>"
        + "<rect x=\"17.5\" y=\"35.2\" width=\"29\" height=\"3\" rx=\"1.5\"/><circle cx=\"32\" cy=\"36\" r=\"5.6\"/>"
        + "<circle cx=\"24.5\" cy=\"39.8\" r=\"2.7\"/><circle cx=\"39.5\" cy=\"39.8\" r=\"2.7\"/></g></svg>";

    private static readonly HtmlEncoder _Encodeur = HtmlEncoder.Create(UnicodeRanges.All);

    private static string E(string? texte) => _Encodeur.Encode(texte ?? "");

    public static string Connexion(IReadOnlyList<IdentitePortail> identites, JetonFormulaire jeton, string? message)
    {
        var h = new StringBuilder();
        h.Append("<div class=\"carte connexion\"><h1>Portail client</h1>");
        h.Append("<p class=\"discret\">Connectez-vous avec le compte de votre entreprise pour voir vos serveurs.</p>");
        if (message is not null)
            h.Append("<div class=\"bandeau alerte\">").Append(E(message)).Append("</div>");
        if (identites.Count == 0)
            h.Append("<div class=\"bandeau alerte\">Aucun compte n'est disponible pour l'instant.</div>");
        for (var i = 0; i < identites.Count; i++)
        {
            h.Append("<form method=\"post\" action=\"/signin\">").Append(Jeton(jeton));
            h.Append("<input type=\"hidden\" name=\"compte\" value=\"").Append(i.ToString(CultureInfo.InvariantCulture)).Append("\">");
            h.Append("<button class=\"bouton compte\" type=\"submit\"><b>").Append(E(identites[i].Nom)).Append("</b><span>")
                .Append(E(identites[i].Personne)).Append("</span></button></form>");
        }

        h.Append("<p class=\"note\">Fournisseur d'identité de démonstration.</p></div>");
        return Gabarit("Connexion", h.ToString(), null);
    }

    /// <summary>Login closed: neither a client directory received from the core, nor a demo allowed.</summary>
    public static string ConnexionIndisponible(string? message) => Gabarit("Connexion",
        "<div class=\"carte connexion\"><h1>Portail client</h1>" + Bandeau(message)
        + "<div class=\"bandeau alerte\">La connexion n'est pas encore disponible. Réessayez dans quelques minutes.</div></div>", null);

    /// <summary>Client directory, after a logout or a refusal: a single button to log in again (never an automatic login again).</summary>
    public static string ConnexionAnnuaire(string? message) => Gabarit("Connexion",
        "<div class=\"carte connexion\"><h1>Portail client</h1>" + Bandeau(message)
        + "<a class=\"bouton vert\" href=\"/signin\">Se connecter</a></div>", null);

    /// <summary>Person known to the directory, without any open client: this message only.</summary>
    public static string SansAcces() => Gabarit("Connexion",
        "<div class=\"carte connexion\"><h1>Portail client</h1><div class=\"bandeau alerte\">Votre compte n'a pas encore accès au portail.</div></div>", null);

    /// <summary>Person with several clients: they choose which one to open (same style as the demo login).</summary>
    public static string Choisir(string nom, IReadOnlyList<(string Client, string NomClient)> clients, JetonFormulaire jeton)
    {
        var h = new StringBuilder();
        h.Append("<div class=\"carte connexion\"><h1>Portail client</h1>");
        h.Append("<p class=\"discret\">").Append(E(nom)).Append(" : choisissez le client à ouvrir.</p>");
        foreach (var (client, nomClient) in clients)
        {
            h.Append("<form method=\"post\" action=\"/signin/choose\">").Append(Jeton(jeton));
            h.Append("<input type=\"hidden\" name=\"client\" value=\"").Append(E(client)).Append("\">");
            h.Append("<button class=\"bouton compte\" type=\"submit\"><b>").Append(E(nomClient)).Append("</b></button></form>");
        }

        h.Append("</div>");
        return Gabarit("Choisir un client", h.ToString(), null);
    }

    private static string Bandeau(string? message) => message is null ? "" : "<div class=\"bandeau\">" + E(message) + "</div>";

    public static string Accueil(ContextePage ctx, VueClient? vue, IReadOnlyList<DemandeLocale> demandes, string? message) =>
        Accueil(ctx, vue is null ? [] : [vue], FiltrePortail.Aucun, demandes, message);

    /// <summary>
    ///     Home: a client sees its servers by environment then by role; a partner, its Client and Environment filters then one block per
    ///     client. <paramref name="vues" /> are already only those allowed to the person.
    /// </summary>
    public static string Accueil(ContextePage ctx, IReadOnlyList<VueClient> vues, FiltrePortail filtre, IReadOnlyList<DemandeLocale> demandes, string? message)
    {
        var partenaire = ctx.Identite.Partenaire is not null;
        var visibles = RegleVues.Appliquer(vues, partenaire ? filtre : FiltrePortail.Aucun);
        var tous = vues.SelectMany(v => v.Serveurs).ToList();
        var serveurs = visibles.SelectMany(v => v.Serveurs.Select(s => new ServeurVu(v, s))).ToList();
        var h = new StringBuilder();
        h.Append(Bandeaux(ctx, message));
        var aVoir = serveurs.Count(x => SanteDe(ctx, x).Niveau == NiveauSante.AVoir);
        h.Append("<div class=\"entete\"><h1>Vos serveurs</h1>");
        if (serveurs.Count > 0)
            h.Append(PastilleAVoir(aVoir, true));
        h.Append("<span class=\"discret\">").Append(Compte(tous.Count, "serveur"));
        if (partenaire)
            h.Append(" chez ").Append(Compte(vues.Count, "client"));
        h.Append(MisAJour(ctx)).Append("</span></div>");

        if (partenaire && vues.Count == 0)
        {
            h.Append("<div class=\"carte vide\"><b>Aucun client rattaché</b><p>").Append(E(ctx.NomClient)).Append(" n'a encore aucun client.");
            if (ctx.Reglages.ContactSupport is { } contact)
                h.Append(" Écrivez au support : ").Append(E(contact));
            h.Append("</p></div>");
            return Gabarit("Vos serveurs", h.ToString(), ctx);
        }

        if (partenaire)
            h.Append(Filtres(vues, filtre, serveurs.Count, tous.Count));

        // Unreachable datacenter: the last known list, said to be "not up to date".
        foreach (var v in visibles.Where(v => v.LueLe is not null))
        {
            h.Append("<div class=\"bandeau alerte\"><span>").Append(partenaire ? "<b>" + E(v.Nom) + "</b> : " : "")
                .Append("le datacenter ne répond pas, état");
            h.Append(v.LueLe > DateTimeOffset.UnixEpoch
                ? " du " + TimeZoneInfo.ConvertTime(v.LueLe.Value, Fuseau(ctx)).ToString("dd/MM HH:mm", CultureInfo.InvariantCulture) + " (pas à jour)."
                : " inconnu pour l'instant.");
            h.Append("</span></div>");
        }

        foreach (var x in serveurs.Where(x => x.Serveur.Etat is EtatServeur.Eteint or EtatServeur.Suspendu))
        {
            h.Append("<div class=\"bandeau alerte\"><span><b>").Append(E(x.Serveur.Nom)).Append("</b>").Append(partenaire ? " (" + E(x.Vue.Nom) + ")" : "")
                .Append(" est ").Append(x.Serveur.Etat == EtatServeur.Eteint ? "arrêté" : "suspendu").Append(".</span>");
            if (RegleEcrans.GestePermis(GestePortail.Demarrer, x.Vue))
                h.Append(BoutonGeste(ctx, x.Serveur, GestePortail.Demarrer, "/"));
            h.Append("</div>");
        }

        // The alert carries its button: "Open" leads to the server's page.
        foreach (var x in serveurs.Where(x => x.Serveur.Etat == EtatServeur.Allume && SanteDe(ctx, x).Niveau == NiveauSante.AVoir))
            h.Append("<div class=\"bandeau alerte\"><span><b>").Append(E(x.Serveur.Nom)).Append("</b>").Append(partenaire ? " (" + E(x.Vue.Nom) + ")" : "")
                .Append(" : ").Append(E(SanteDe(ctx, x).Texte.Replace("À voir : ", "", StringComparison.Ordinal))).Append(".</span><a class=\"bouton\" href=\"/serveur/")
                .Append(E(x.Serveur.Id)).Append("\">Ouvrir</a></div>");

        if (partenaire && filtre.Actif && serveurs.Count == 0)
            h.Append("<div class=\"carte vide\"><b>Aucun serveur ne correspond</b><p>").Append(E(SansResultat(vues, filtre)))
                .Append("</p><a class=\"bouton\" href=\"/\">Effacer les filtres</a></div>");
        else if (serveurs.Count == 0)
            h.Append("<div class=\"carte vide\">Aucun serveur à afficher pour l'instant.</div>");
        else if (partenaire)
            foreach (var v in visibles.Where(v => v.Serveurs.Count > 0))
            {
                var enUn = filtre.Environnements is [var seul] ? " en " + RegleVues.LibelleEnvironnement(seul) : "";
                h.Append("<section class=\"client\"><div class=\"entete\"><h2>").Append(E(v.Nom)).Append("</h2><span class=\"discret\">")
                    .Append(Compte(v.Serveurs.Count, "serveur")).Append(enUn).Append("</span></div>");
                h.Append(Blocs(ctx, v, filtre.Environnements.Count != 1)).Append("</section>");
            }
        else
            h.Append(Blocs(ctx, visibles[0], true));

        if (serveurs.Any(x => x.Serveur.Capacite is not null))
            h.Append("<p class=\"note\">Max sur 24 h et sur 30 j : <span class=\"puce ok\">vert</span> <span class=\"puce warn\">orange</span> ")
                .Append("<span class=\"puce bad\">rouge</span> aux seuils de la Santé ; le détail s'ouvre au clic sur la carte.</p>");
        h.Append(Demandes("Vos dernières demandes", [.. demandes.OrderByDescending(d => d.Demande.Emise).Take(5)], tous, Fuseau(ctx)));
        return Gabarit("Vos serveurs", h.ToString(), ctx);
    }

    private static SanteServeur SanteDe(ContextePage ctx, ServeurVu x) => RegleEcrans.Sante(x.Serveur, ctx.Reglages.SeuilAlertePourcent, x.Vue.Seuils);

    private static string PastilleAVoir(int aVoir, bool okSiAucun) => aVoir == 0
        ? okSiAucun ? "<span class=\"pastille ok\">Tout va bien</span>" : ""
        : $"<span class=\"pastille attention\">{aVoir.ToString(CultureInfo.InvariantCulture)} point{(aVoir > 1 ? "s" : "")} à voir</span>";

    /// <summary>Servers of a view by environment (headers if at least one has one), each sorted by role.</summary>
    private static string Blocs(ContextePage ctx, VueClient vue, bool entetes)
    {
        var groupes = RegleVues.Groupes(vue.Serveurs);
        var h = new StringBuilder();
        var montrer = entetes && groupes.Any(g => g.Environnement is not null);
        foreach (var g in groupes)
        {
            if (montrer)
                h.Append("<div class=\"entete env\"><h3>").Append(RegleVues.LibelleEnvironnement(g.Environnement)).Append("</h3><span class=\"discret\">")
                    .Append(Compte(g.Serveurs.Count, "serveur")).Append("</span>")
                    .Append(PastilleAVoir(g.Serveurs.Count(s => SanteDe(ctx, new ServeurVu(vue, s)).Niveau == NiveauSante.AVoir), false)).Append("</div>");
            h.Append("<div class=\"grille\">");
            foreach (var s in g.Serveurs)
                h.Append(Carte(ctx, vue, s));
            h.Append("</div>");
        }

        return h.ToString();
    }

    private static string Carte(ContextePage ctx, VueClient vue, ServeurClient s)
    {
        var h = new StringBuilder();
        h.Append("<a class=\"carte serveur\" href=\"/serveur/").Append(E(s.Id)).Append("\"><span class=\"ligne\"><b class=\"nom\">").Append(E(s.Nom)).Append("</b>");
        if (RegleVues.LibelleRole(s.Role) is { } role)
            h.Append("<span class=\"role\">").Append(role).Append("</span>");
        h.Append("</span><span class=\"pastilles\">");
        // Without an environment: never hidden, said on the card.
        if (s.Environnement is null)
            h.Append("<span class=\"pastille neutre\">Sans environnement</span>");
        h.Append(PastilleEtat(s.Etat)).Append(PastilleSante(SanteDe(ctx, new ServeurVu(vue, s)))).Append("</span>");
        if (s.DemarreDepuisSecondes is { } d)
            h.Append("<span class=\"discret\">Allumé depuis ").Append(RegleEcrans.Duree(d)).Append("</span>");
        h.Append(MesuresCarte(s.Capacite, vue.Seuils));
        h.Append("<span class=\"sauvegarde\"><span class=\"titre\">Dernière sauvegarde</span><b")
            .Append(s.Sauvegardes is not { Count: > 0 } && s.SauvegardesMasquees is > 0 ? " title=\"" + E(RegleEcrans.SauvegardesNonMontrees) + "\"" : "").Append('>')
            .Append(E(RegleEcrans.DerniereSauvegarde(s.Sauvegardes, ctx.Maintenant, Fuseau(ctx), s.SauvegardesMasquees))).Append("</b></span>");
        return h.Append("</a>").ToString();
    }

    /// <summary>"Metrics" block of a card: disk, max CPU and max RAM over 24 h and 30 d; without a reading, "no measurement yet" (never 0%).</summary>
    private static string MesuresCarte(CapaciteServeur? c, SeuilsCapacite? seuils)
    {
        if (RegleVues.SansMesure(c))
            return "<span class=\"mesures vide\">pas encore de mesure</span>";
        var h = new StringBuilder("<span class=\"mesures\">");
        h.Append("<span class=\"m\"><span class=\"k\">Disque</span>");
        if (RegleVues.DisquePourcent(c) is { } d)
        {
            var ton = Classe(RegleVues.Ton(d, seuils?.DisqueOrange, seuils?.DisqueRouge));
            h.Append(Jauge(d, ton)).Append("<span class=\"v\">").Append(RegleVues.Go(c!.DisqueUtilise!.Value)).Append(" / ").Append(RegleVues.Go(c.DisqueTotal!.Value))
                .Append(" Go</span>").Append(Puce(d, null, ton));
        }
        else
        {
            h.Append("<span class=\"na\">pas encore de mesure</span>");
        }

        h.Append("</span>");
        h.Append(LignePics("CPU max", c!.CpuMax24h, c.CpuMax30j, seuils?.CpuOrange, seuils?.CpuRouge));
        h.Append(LignePics("RAM max", c.RamMax24h, c.RamMax30j, seuils?.RamOrange, seuils?.RamRouge));
        return h.Append("</span>").ToString();
    }

    private static string LignePics(string titre, double? jour, double? mois, int? orange, int? rouge)
    {
        var h = new StringBuilder("<span class=\"m\"><span class=\"k\">").Append(titre).Append("</span>");
        if (jour is null && mois is null)
            return h.Append("<span class=\"na\">pas encore de mesure</span></span>").ToString();
        return h.Append("<span class=\"pr\">").Append(Puce(jour, "24 h", Classe(RegleVues.Ton(jour, orange, rouge))))
            .Append(Puce(mois, "30 j", Classe(RegleVues.Ton(mois, orange, rouge)))).Append("</span></span>").ToString();
    }

    private static string Puce(double? pourcent, string? periode, string ton) =>
        "<span class=\"puce " + ton + "\"><b>" + (pourcent is { } p ? Pourcent(p) : "–") + "</b>" + (periode is null ? "" : "<small>" + periode + "</small>") + "</span>";

    // Rounded down: the figure shown only reaches a threshold if the value does (89.6% is not displayed as "90%" in green).
    private static string Pourcent(double p) => ((int)Math.Clamp(Math.Floor(p), 0, 100)).ToString(CultureInfo.InvariantCulture) + " %";

    private static string Classe(TonMesure ton) => ton switch { TonMesure.Ok => "ok", TonMesure.Orange => "warn", TonMesure.Rouge => "bad", _ => "neutre" };

    /// <summary>Gauge in SVG (no inline style: the content policy forbids it).</summary>
    private static string Jauge(double pourcent, string ton) =>
        "<svg class=\"jauge\" viewBox=\"0 0 100 6\" preserveAspectRatio=\"none\" aria-hidden=\"true\"><rect class=\"fond\" width=\"100\" height=\"6\" rx=\"3\"/><rect class=\""
        + ton + "\" width=\"" + Math.Clamp(Math.Round(pourcent), 0, 100).ToString("0", CultureInfo.InvariantCulture) + "\" height=\"6\" rx=\"3\"/></svg>";

    /// <summary>Partner's Client and Environment filters: checkbox lists (GET form, without script), one counter per value.</summary>
    private static string Filtres(IReadOnlyList<VueClient> vues, FiltrePortail filtre, int visibles, int total)
    {
        var tous = vues.SelectMany(v => v.Serveurs).ToList();
        var h = new StringBuilder("<form class=\"filtres\" method=\"get\" action=\"/\">");
        var resumeClient = filtre.Clients.Count == 0 ? "tous" : $"{filtre.Clients.Count} sur {vues.Count}";
        h.Append("<details class=\"filtre\"><summary>Client : ").Append(resumeClient).Append("</summary><div class=\"liste\">");
        h.Append("<a class=\"tous\" href=\"").Append(Adresse([], filtre.Environnements)).Append("\">Tous les clients</a>");
        foreach (var v in vues)
            h.Append(Case("client", v.Client, v.Nom, v.Serveurs.Count, filtre.Clients.Contains(v.Client)));
        h.Append("<div class=\"pied\"><span class=\"discret\">").Append(filtre.Clients.Count).Append(" sur ").Append(vues.Count)
            .Append(" cochés</span><a href=\"").Append(Adresse([], filtre.Environnements)).Append("\">Effacer</a><button class=\"bouton\" type=\"submit\">Appliquer</button></div></div></details>");
        var resumeEnv = filtre.Environnements.Count switch
        {
            0 => "tous",
            1 => RegleVues.LibelleEnvironnement(filtre.Environnements[0]),
            var n => $"{n} sur {RegleVues.Environnements.Count}",
        };
        h.Append("<details class=\"filtre\"><summary>Environnement : ").Append(resumeEnv).Append("</summary><div class=\"liste\">");
        h.Append("<a class=\"tous\" href=\"").Append(Adresse(filtre.Clients, [])).Append("\">Tous les environnements</a>");
        foreach (var e in RegleVues.Environnements)
            h.Append(Case("env", RegleVues.CodeEnvironnement(e), RegleVues.LibelleEnvironnement(e), tous.Count(s => s.Environnement == e), filtre.Environnements.Contains(e)));
        h.Append("<div class=\"pied\"><span class=\"discret\">").Append(filtre.Environnements.Count).Append(" sur ").Append(RegleVues.Environnements.Count)
            .Append(" coché").Append(filtre.Environnements.Count > 1 ? "s" : "").Append("</span><a href=\"").Append(Adresse(filtre.Clients, []))
            .Append("\">Effacer</a><button class=\"bouton\" type=\"submit\">Appliquer</button></div></div></details>");
        if (filtre.Actif)
            h.Append("<span class=\"discret\">").Append(visibles).Append(" sur ").Append(Compte(total, "serveur"))
                .Append("</span><a class=\"bouton sobre\" href=\"/\">Effacer les filtres</a>");
        return h.Append("</form>").ToString();
    }

    private static string Case(string champ, string valeur, string libelle, int compte, bool cochee) =>
        "<label class=\"case\"><input type=\"checkbox\" name=\"" + champ + "\" value=\"" + E(valeur) + "\"" + (cochee ? " checked" : "") + "> <span>"
        + E(libelle) + "</span><span class=\"compte\">" + compte.ToString(CultureInfo.InvariantCulture) + "</span></label>";

    private static string Adresse(IEnumerable<string> clients, IEnumerable<EnvironnementServeur> envs)
    {
        var q = clients.Select(c => "client=" + Uri.EscapeDataString(c)).Concat(envs.Select(e => "env=" + RegleVues.CodeEnvironnement(e))).ToList();
        return E(q.Count == 0 ? "/" : "/?" + string.Join('&', q));
    }

    private static string SansResultat(IReadOnlyList<VueClient> vues, FiltrePortail filtre)
    {
        var clients = filtre.Clients.Count == 0 ? "" : " de " + string.Join(", ", vues.Where(v => filtre.Clients.Contains(v.Client)).Select(v => v.Nom));
        var envs = filtre.Environnements.Count == 0 ? "" : " en " + string.Join(", ", filtre.Environnements.Select(e => RegleVues.LibelleEnvironnement(e)));
        return "Aucun serveur" + clients + envs + ".";
    }

    public static string Fiche(ContextePage ctx, ServeurClient serveur, IReadOnlyList<DemandeLocale> demandes, string? message, VueClient? vue = null)
    {
        var sante = RegleEcrans.Sante(serveur, ctx.Reglages.SeuilAlertePourcent, vue?.Seuils);
        var h = new StringBuilder();
        h.Append(Bandeaux(ctx, message));
        // Partner: client and environment at the top.
        if (ctx.Identite.Partenaire is not null && vue is not null)
            h.Append("<p class=\"fil\"><a class=\"retour\" href=\"/\">Vos serveurs</a> › <a class=\"retour\" href=\"/?client=").Append(E(Uri.EscapeDataString(vue.Client)))
                .Append("\">").Append(E(vue.Nom)).Append("</a> › <b>").Append(E(serveur.Nom)).Append("</b></p>");
        else
            h.Append("<p><a class=\"retour\" href=\"/\">← Vos serveurs</a></p>");
        h.Append("<div class=\"entete\"><h1>").Append(E(serveur.Nom)).Append("</h1>");
        if (RegleVues.LibelleRole(serveur.Role) is { } role)
            h.Append("<span class=\"role\">").Append(role).Append("</span>");
        if (serveur.Environnement is not null || vue?.Serveurs.Any(s => s.Environnement is not null) == true)
            h.Append("<span class=\"pastille neutre\">").Append(RegleVues.LibelleEnvironnement(serveur.Environnement)).Append("</span>");
        h.Append(PastilleEtat(serveur.Etat)).Append(PastilleSante(sante));
        if (serveur.DemarreDepuisSecondes is { } d)
            h.Append("<span class=\"discret\">Allumé depuis ").Append(RegleEcrans.Duree(d)).Append("</span>");
        h.Append("</div><div class=\"gestes\">");
        foreach (var geste in new[] { GestePortail.Demarrer, GestePortail.Redemarrer, GestePortail.Arreter, GestePortail.RedemarrerService }
                     .Where(g => RegleEcrans.GestePermis(g, vue)))
            h.Append(BoutonGeste(ctx, serveur, geste, "/serveur/" + serveur.Id));
        // Never the "mesures" class (column block of the home cards): it stacked these three cards. "chiffres":
        // the three on one row, at the width of the Metrics card below (otherwise the third wrapped onto its own line).
        h.Append("</div><div class=\"grille chiffres\">");
        h.Append(Mesure("Processeur", serveur.Cpu, serveur.Etat)).Append(Mesure("Mémoire", serveur.Memoire, serveur.Etat));
        h.Append("<div class=\"carte mesure\"><span class=\"titre\">Sauvegarde</span><b class=\"valeur petit\">")
            .Append(E(RegleEcrans.DerniereSauvegarde(serveur.Sauvegardes, ctx.Maintenant, Fuseau(ctx), serveur.SauvegardesMasquees))).Append("</b></div>");
        h.Append("</div>");
        h.Append(Courbes(ctx, serveur.Capacite, vue?.Seuils));
        h.Append(Sauvegardes(ctx, serveur, vue));
        h.Append(Demandes("Vos demandes pour ce serveur", demandes.Where(x => x.Demande.Serveur == serveur.Id).Take(10).ToList(), [serveur], Fuseau(ctx)));
        return Gabarit(serveur.Nom, h.ToString(), ctx);
    }

    /// <summary>Server metrics, read only: disk, then curves of max CPU and RAM over 24 h and 30 days.</summary>
    private static string Courbes(ContextePage ctx, CapaciteServeur? c, SeuilsCapacite? seuils)
    {
        var h = new StringBuilder("<div class=\"carte\"><h2>Mesures</h2>");
        if (RegleVues.SansMesure(c))
            return h.Append("<p class=\"discret\">pas encore de mesure</p></div>").ToString();
        var fuseau = Fuseau(ctx);
        h.Append("<div class=\"mgrid\"><span></span><span class=\"hh\">Dernières 24 h</span><span class=\"hh\">30 derniers jours</span>");
        h.Append("<span class=\"k\">Disque</span><span class=\"large\">");
        if (RegleVues.DisquePourcent(c) is { } d)
        {
            var ton = Classe(RegleVues.Ton(d, seuils?.DisqueOrange, seuils?.DisqueRouge));
            h.Append(Puce(d, null, ton)).Append(Jauge(d, ton)).Append("<span class=\"discret\">").Append(RegleVues.Go(c!.DisqueUtilise!.Value)).Append(" / ")
                .Append(RegleVues.Go(c.DisqueTotal!.Value)).Append(" Go</span>");
        }
        else
        {
            h.Append("<span class=\"discret\">pas encore de mesure</span>");
        }

        h.Append("</span>");
        foreach (var (titre, jour, mois, lire, orange) in new (string, double?, double?, Func<PointCapacite, double?>, int?)[]
                 {
                     ("CPU max", c!.CpuMax24h, c.CpuMax30j, p => p.Cpu, seuils?.CpuOrange),
                     ("RAM max", c.RamMax24h, c.RamMax30j, p => p.Ram, seuils?.RamOrange),
                 })
        {
            h.Append("<span class=\"k\">").Append(titre).Append("</span>");
            h.Append(Courbe(jour, c.Points24h, lire, orange, p => "à " + TimeZoneInfo.ConvertTime(p.T, fuseau).ToString("HH:mm", CultureInfo.InvariantCulture), RegleSync.Points24hMax));
            h.Append(Courbe(mois, c.Points30j, lire, orange, p => "le " + TimeZoneInfo.ConvertTime(p.T, fuseau).ToString("dd/MM", CultureInfo.InvariantCulture), RegleSync.Points30jMax));
        }

        h.Append("</div>");
        if (seuils is not null)
            h.Append("<p class=\"note\">Pointillé : seuil orange de la Santé (RAM ").Append(seuils.RamOrange).Append(" %, CPU ").Append(seuils.CpuOrange)
                .Append(" %), quand il entre dans la courbe ; échelle adaptée à chaque courbe. Lecture seule.</p>");
        return h.Append("</div>").ToString();
    }

    /// <summary>A curve (SVG without script): max of the period, time of the peak and average; without a point, the value alone or "no measurement yet".</summary>
    private static string Courbe(double? max, IReadOnlyList<PointCapacite>? points, Func<PointCapacite, double?> lire, int? orange, Func<PointCapacite, string> quand, int borne)
    {
        var lus = (points ?? []).TakeLast(borne).Where(p => lire(p) is { } v && !double.IsNaN(v)).ToList();
        var h = new StringBuilder("<span class=\"mch\">");
        if (max is null && lus.Count == 0)
            return h.Append("<span class=\"discret\">pas encore de mesure</span></span>").ToString();
        if (lus.Count > 0)
        {
            var valeurs = lus.Select(p => Math.Clamp(lire(p)!.Value, 0, 100)).ToList();
            var haut = Math.Min(100, Math.Max(10, Math.Ceiling(valeurs.Max() * 1.15 / 10) * 10));
            string X(int i) => (valeurs.Count == 1 ? 100 : 200.0 * i / (valeurs.Count - 1)).ToString("0.#", CultureInfo.InvariantCulture);
            string Y(double v) => (54 - v / haut * 50).ToString("0.#", CultureInfo.InvariantCulture);
            var pic = valeurs.IndexOf(valeurs.Max());
            h.Append("<svg class=\"sv2\" viewBox=\"0 0 200 56\" preserveAspectRatio=\"none\" aria-hidden=\"true\">");
            if (orange is { } o && o <= haut)
                h.Append("<line class=\"th\" x1=\"0\" x2=\"200\" y1=\"").Append(Y(o)).Append("\" y2=\"").Append(Y(o)).Append("\"/>");
            h.Append("<polyline class=\"ln\" points=\"").Append(string.Join(' ', valeurs.Select((v, i) => X(i) + "," + Y(v)))).Append("\"/>");
            h.Append("<circle class=\"pk\" r=\"2.5\" cx=\"").Append(X(pic)).Append("\" cy=\"").Append(Y(valeurs[pic])).Append("\"/></svg>");
            h.Append("<span class=\"cap2\"><b>").Append(Pourcent(max ?? valeurs[pic])).Append("</b> ").Append(E(quand(lus[pic])))
                .Append("<span class=\"sp\"></span>moyenne ").Append(Pourcent(valeurs.Average())).Append("</span>");
        }
        else
        {
            h.Append("<span class=\"cap2\"><b>").Append(Pourcent(max!.Value)).Append("</b></span>");
        }

        return h.Append("</span>").ToString();
    }

    /// <summary>
    ///     "Restore" window, as a separate page (no script on the portal): "Beside" by default and advised, "In place" in red with the server
    ///     name to type again. Each choice has its button: a single action, never a confirmation on top.
    /// </summary>
    public static string Restaurer(ContextePage ctx, ServeurClient serveur, SauvegardeClient sauvegarde, string? message, string? nomClient = null)
    {
        var fuseau = Fuseau(ctx);
        // In the middle of a sentence ("Sauvegarde du mardi…", "depuis le mardi…"): the day without a capital.
        var complet = RegleEcrans.JourComplet(sauvegarde.Creee, fuseau);
        var jour = char.ToLowerInvariant(complet[0]) + complet[1..];
        var h = new StringBuilder();
        h.Append(Bandeaux(ctx, message));
        h.Append("<p><a class=\"retour\" href=\"/serveur/").Append(E(serveur.Id)).Append("\">← ").Append(E(serveur.Nom)).Append("</a></p>");
        h.Append("<form class=\"carte restaurer\" method=\"post\" action=\"/serveur/").Append(E(serveur.Id)).Append("/restaurer\">").Append(Jeton(ctx.Jeton));
        h.Append("<input type=\"hidden\" name=\"sauvegarde\" value=\"").Append(E(sauvegarde.Id)).Append("\">");
        h.Append("<h1>Restaurer ").Append(E(serveur.Nom)).Append("</h1>");
        h.Append("<p class=\"discret\">Sauvegarde du <b>").Append(E(jour)).Append("</b> · ").Append(E(RegleEcrans.Taille(sauvegarde.Taille))).Append("</p>");
        h.Append("<div class=\"choix\"><b>À côté (conseillé)</b><span class=\"discret\">Une copie « ").Append(E(serveur.Nom))
            .Append("-restauration » est créée. Le serveur actuel ne bouge pas.</span>");
        h.Append("<label class=\"case\"><input type=\"checkbox\" name=\"demarrer\" value=\"1\"> Démarrer la copie une fois restaurée</label>");
        h.Append("<button class=\"bouton vert\" type=\"submit\" name=\"mode\" value=\"acote\">Restaurer à côté</button></div>");
        h.Append("<div class=\"choix danger\"><b>Sur place</b><span class=\"discret\">Le serveur actuel est arrêté puis remplacé par la sauvegarde. Sans retour.</span>");
        h.Append("<span class=\"discret\">Ce qui a changé depuis le ").Append(E(jour)).Append(" sera perdu.</span>");
        h.Append("<label for=\"confirmation\">Recopiez le nom du serveur pour confirmer</label>");
        h.Append("<input id=\"confirmation\" class=\"champ\" name=\"confirmation\" type=\"text\" maxlength=\"63\" autocomplete=\"off\" placeholder=\"")
            .Append(E(serveur.Nom)).Append("\">");
        h.Append("<button class=\"bouton rouge\" type=\"submit\" name=\"mode\" value=\"surplace\">Restaurer sur place</button></div>");
        h.Append("<div class=\"cible\"><span><b>").Append(E(nomClient ?? ctx.NomClient)).Append("</b></span><span>").Append(E(serveur.Nom))
            .Append("</span><a class=\"bouton\" href=\"/serveur/").Append(E(serveur.Id)).Append("\">Annuler</a></div></form>");
        return Gabarit("Restaurer " + serveur.Nom, h.ToString(), ctx);
    }

    private static TimeZoneInfo Fuseau(ContextePage ctx) => RegleEcrans.Fuseau(ctx.Reglages.Fuseau);

    private static string MisAJour(ContextePage ctx) => ctx.AgeSecondes is { } age
        ? " · mis à jour à " + TimeZoneInfo.ConvertTime(ctx.Maintenant - TimeSpan.FromSeconds(age), Fuseau(ctx)).ToString("HH:mm", CultureInfo.InvariantCulture)
        : "";

    private static string Sauvegardes(ContextePage ctx, ServeurClient serveur, VueClient? vue)
    {
        var liste = serveur.Sauvegardes ?? [];
        var h = new StringBuilder("<div class=\"carte\"><h2>Sauvegardes</h2>");
        if (liste.Count == 0)
            return h.Append("<p class=\"discret\">").Append(serveur.SauvegardesMasquees is > 0 ? E(RegleEcrans.SauvegardesNonMontrees) : "Aucune sauvegarde pour l'instant.")
                .Append("</p></div>").ToString();
        var fuseau = Fuseau(ctx);
        h.Append("<p class=\"discret\">").Append(liste.Count == 1 ? "La dernière" : liste.Count.ToString(CultureInfo.InvariantCulture) + " dernières").Append("</p><ul class=\"demandes\">");
        // List already limited by the "Backups shown to clients" setting (VuesPortail.Construire): never a second cap here.
        foreach (var b in liste.OrderByDescending(x => x.Creee))
        {
            h.Append("<li><span>").Append(E(RegleEcrans.JourComplet(b.Creee, fuseau))).Append("</span><span class=\"discret\">")
                .Append(E(RegleEcrans.JourRelatif(b.Creee, ctx.Maintenant, fuseau))).Append("</span><span class=\"discret\">")
                .Append(E(RegleEcrans.Taille(b.Taille))).Append("</span>");
            if (RegleEcrans.GestePermis(GestePortail.Restaurer, vue) && RegleEcrans.GestePossible(GestePortail.Restaurer, serveur.Etat))
                h.Append("<a class=\"bouton jaune\" href=\"/serveur/").Append(E(serveur.Id)).Append("/restaurer/").Append(E(b.Id)).Append("\">Restaurer</a>");
            h.Append("</li>");
        }

        return h.Append("</ul></div>").ToString();
    }

    public static string Introuvable(ContextePage? ctx) =>
        Gabarit("Introuvable", "<div class=\"carte vide\">Cette page n'existe pas. <a href=\"/\">Retour à vos serveurs</a></div>", ctx);

    /// <summary>Refusal without a page of its own (unknown address, expired form, too many requests): a sentence and the way back, never a blank page.
    /// Without a session, the way back leads to login ("/" would redirect there anyway, counting against its limit).</summary>
    public static string Refus(int code, bool connecte) => Gabarit("Portail client", "<div class=\"carte vide\">" + code switch
    {
        StatusCodes.Status404NotFound => "Cette page n'existe pas.",
        StatusCodes.Status429TooManyRequests => "Trop de demandes en peu de temps. Réessayez dans une minute.",
        StatusCodes.Status400BadRequest => connecte ? "Cette page a expiré. Revenez à vos serveurs et recommencez." : "Cette page a expiré. Reconnectez-vous et recommencez.",
        _ => "Cette demande n'a pas pu aboutir.",
    } + (connecte ? " <a href=\"/\">Retour à vos serveurs</a>" : " <a href=\"/signin\">Se connecter</a>") + "</div>", null);

    private static string Bandeaux(ContextePage ctx, string? message)
    {
        var h = new StringBuilder();
        if (message is not null)
            h.Append("<div class=\"bandeau info\">").Append(E(message)).Append("</div>");
        if (ctx.AgeSecondes is not { } age)
            h.Append("<div class=\"bandeau attention\">Aucune donnée reçue pour l'instant. " + RappelValidite(ctx) + "</div>");
        else if (age > ctx.Reglages.DonneesAnciennesSecondes)
            h.Append("<div class=\"bandeau attention\">Données d'il y a ").Append(RegleEcrans.Age(age))
                .Append(" : le lien est coupé. ").Append(RappelValidite(ctx)).Append("</div>");
        return h.ToString();
    }

    /// <summary>What happens to a request when the link is cut: executed only if the link comes back within its validity, otherwise refused.</summary>
    private static string RappelValidite(ContextePage ctx) =>
        "Une demande n'est exécutée que si le lien revient dans les " + RegleEcrans.Age((long)ctx.Reglages.ValiditeDemande.TotalSeconds)
        + " qui suivent son envoi ; au-delà, elle est refusée.";

    private static string BoutonGeste(ContextePage ctx, ServeurClient serveur, GestePortail geste, string retour)
    {
        var possible = RegleEcrans.GestePossible(geste, serveur.Etat);
        var ton = geste switch { GestePortail.Demarrer => "vert", GestePortail.Arreter => "rouge", _ => "jaune" };
        var h = new StringBuilder();
        h.Append("<form method=\"post\" action=\"/serveur/").Append(E(serveur.Id)).Append("/geste\">").Append(Jeton(ctx.Jeton));
        h.Append("<input type=\"hidden\" name=\"geste\" value=\"").Append(RegleEcrans.NomGeste(geste)).Append("\">");
        h.Append("<input type=\"hidden\" name=\"retour\" value=\"").Append(retour == "/" ? "accueil" : "fiche").Append("\">");
        h.Append("<button class=\"bouton ").Append(ton).Append("\" type=\"submit\"").Append(possible ? "" : " disabled").Append('>')
            .Append(RegleEcrans.LibelleGeste(geste)).Append("</button></form>");
        return h.ToString();
    }

    private static string Mesure(string titre, double? pourcent, EtatServeur etat)
    {
        var h = new StringBuilder("<div class=\"carte mesure\"><span class=\"titre\">").Append(E(titre)).Append("</span>");
        if (pourcent is { } p)
        {
            var arrondi = (int)Math.Clamp(Math.Floor(p), 0, 100);
            h.Append("<b class=\"valeur\">").Append(arrondi.ToString(CultureInfo.InvariantCulture)).Append(" %</b>");
            h.Append("<progress max=\"100\" value=\"").Append(arrondi.ToString(CultureInfo.InvariantCulture)).Append("\"></progress>");
        }
        else
        {
            // "Server off" only if it is: a running server, or one in an unknown state, without a measurement is not said to be off.
            h.Append("<b class=\"valeur\">–</b><span class=\"discret\">").Append(etat == EtatServeur.Eteint ? "Serveur éteint" : "Pas de mesure").Append("</span>");
        }

        return h.Append("</div>").ToString();
    }

    private static string Demandes(string titre, IReadOnlyList<DemandeLocale> demandes, IReadOnlyList<ServeurClient> serveurs, TimeZoneInfo fuseau)
    {
        if (demandes.Count == 0)
            return "";
        var h = new StringBuilder("<div class=\"carte\"><h2>").Append(E(titre)).Append("</h2><ul class=\"demandes\">");
        foreach (var d in demandes)
        {
            var nom = serveurs.FirstOrDefault(s => s.Id == d.Demande.Serveur)?.Nom ?? "serveur retiré";
            var (classe, libelle) = d.Etat switch
            {
                EtatDemande.Acceptee => ("ok", "Fait"),
                EtatDemande.Refusee => ("danger", "Refusé"),
                _ => ("attente", "En attente"),
            };
            h.Append("<li><span>").Append(RegleEcrans.LibelleDemande(d.Demande)).Append(" <b>").Append(E(nom)).Append("</b></span>");
            // Time in the portal's time zone, like "updated at" and the backups of the same page (never a UTC time next to local times).
            h.Append("<span class=\"discret\">").Append(TimeZoneInfo.ConvertTime(d.Demande.Emise, fuseau).ToString("dd/MM HH:mm", CultureInfo.InvariantCulture)).Append("</span>");
            h.Append("<span class=\"pastille ").Append(classe).Append("\">").Append(classe == "attente" ? "<span class=\"app-spinner\" aria-hidden=\"true\">" + HorizonArtificiel + "</span><span>" + libelle + "</span>" : libelle).Append("</span>");
            if (d.Etat == EtatDemande.Refusee)
                h.Append("<span class=\"discret\">").Append(E(RegleEcrans.RaisonRefus(d.Code))).Append("</span>");
            h.Append("</li>");
        }

        return h.Append("</ul></div>").ToString();
    }

    private static string PastilleEtat(EtatServeur etat) => etat switch
    {
        EtatServeur.Allume => "<span class=\"pastille ok\">En marche</span>",
        EtatServeur.Eteint => "<span class=\"pastille neutre\">Arrêté</span>",
        EtatServeur.Suspendu => "<span class=\"pastille neutre\">Suspendu</span>",
        _ => "<span class=\"pastille neutre\">État inconnu</span>",
    };

    private static string PastilleSante(SanteServeur sante) =>
        $"<span class=\"pastille {(sante.Niveau == NiveauSante.Bien ? "ok" : "attention")}\">{E(sante.Texte)}</span>";

    private static string Jeton(JetonFormulaire jeton) =>
        $"<input type=\"hidden\" name=\"{E(jeton.Champ)}\" value=\"{E(jeton.Valeur)}\">";

    private static string Compte(int n, string mot) => n > 1 ? $"{n} {mot}s" : $"{n} {mot}";

    private static string Gabarit(string titre, string corps, ContextePage? ctx)
    {
        var h = new StringBuilder("<!doctype html><html lang=\"fr\"><head><meta charset=\"utf-8\">");
        h.Append("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\"><meta name=\"robots\" content=\"noindex\">");
        h.Append("<title>").Append(E(titre)).Append(ctx?.Identite.Partenaire is null ? " · Portail client" : " · Portail partenaire").Append("</title>");
        h.Append("<link rel=\"stylesheet\" href=\"/theme.css\"><link rel=\"stylesheet\" href=\"/portail.css\"><link rel=\"stylesheet\" href=\"" + RegleThemePortail.AdresseCss + "\"></head><body>");
        h.Append("<header class=\"haut\"><span class=\"marque\" aria-hidden=\"true\"></span><b>").Append(E(ctx?.NomClient ?? "Portail client")).Append("</b>");
        if (ctx is not null)
        {
            h.Append("<span class=\"discret\">").Append(ctx.Identite.Partenaire is null ? "Portail client" : "Portail partenaire")
                .Append("</span><span class=\"espace\"></span><span class=\"avatar\">")
                .Append(E(RegleEcrans.Initiales(ctx.Identite.Nom))).Append("</span><span>").Append(E(ctx.Identite.Nom)).Append("</span>");
            h.Append("<form method=\"post\" action=\"/signout\">").Append(Jeton(ctx.Jeton))
                .Append("<button class=\"bouton sobre\" type=\"submit\">Se déconnecter</button></form>");
        }

        h.Append("</header><main>").Append(corps).Append("</main>");
        if (ctx?.Reglages.ContactSupport is { } contact)
            h.Append("<footer>Une question ? Écrivez au support : ").Append(E(contact)).Append("</footer>");
        return h.Append("</body></html>").ToString();
    }
}
