using System.Reflection;
using System.Security.Claims;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Wilco.Contrats;

namespace Wilco.Portail;

/// <summary>Which path is served on which port: /sync only on the link port (mTLS), the screens only on their port.</summary>
public static class IsolationPorts
{
    public static bool Autorise(int portLocal, string? chemin, int portSync) =>
        portLocal == portSync ? string.Equals(chemin, RegleSync.Chemin, StringComparison.Ordinal) : !string.Equals(chemin, RegleSync.Chemin, StringComparison.Ordinal);
}

/// <summary>
///     Client screens: login through the identity provider, home, page of a server, action requests from the closed list. The client
///     ALWAYS comes from the session, never from the request; the portal only reads its local database (view pushed by the core)
///     and calls nothing outside.
/// </summary>
public static class EcransPortail
{
    /// <summary>OpenID Connect handler of the client directory (Entra External ID).</summary>
    public const string SchemaAnnuaire = "externalid";

    /// <summary>Short cookie between the return from the directory and the choice of client (person and open clients, never a group).</summary>
    public const string SchemaChoix = "portail-choix";

    private const string Cookie = "portail-session";
    private const string PolitiqueGestes = "gestes";
    private const string PolitiquePages = "pages";

    private static readonly Dictionary<string, string> _Messages = new(StringComparer.Ordinal)
    {
        ["demande"] = "Demande envoyée. Elle apparaît ci-dessous avec son suivi.",
        ["etat"] = "Ce geste n'est pas possible dans l'état actuel du serveur.",
        ["deja"] = "Une demande identique est déjà en cours pour ce serveur.",
        ["invalide"] = "Demande non reconnue.",
        ["interdit"] = "Ce geste n'est pas permis pour votre compte.",
        ["restauration"] = "Restauration demandée. Elle apparaît ci-dessous avec son suivi.",
        ["confirmation"] = "Le nom recopié ne correspond pas à celui du serveur. Rien n'a été restauré.",
        ["limite"] = "Trop de demandes en peu de temps. Réessayez dans une minute.",
        ["refus"] = "Ce compte ne peut pas ouvrir le portail.",
        ["echec"] = "La connexion n'a pas abouti. Réessayez.",
        ["sortie"] = "Vous êtes déconnecté.",
    };

    /// <summary>Reason given when the portal itself refuses the person coming back from the directory (staff role, unreadable identity).</summary>
    internal const string RaisonRefus = "rôle du personnel ou personne illisible";

    /// <summary>
    ///     Message code after a failed return from the directory: "refus" only if the portal or the token validation rejected the person;
    ///     expired login, cancelled at the directory or other failure: "echec", neutral message (the account is not at fault).
    /// </summary>
    internal static string CodeEchecAnnuaire(Exception? echec)
    {
        for (var e = echec; e is not null; e = e.InnerException)
            if (e is Microsoft.IdentityModel.Tokens.SecurityTokenException || e.Message == RaisonRefus)
                return "refus";
        return "echec";
    }

    /// <summary>Address where a failed return from the directory sends the person.</summary>
    internal static string RedirectionEchecAnnuaire(Exception? echec) => "/signin?m=" + CodeEchecAnnuaire(echec);

    public static void Ajouter(WebApplicationBuilder builder, ReglagesPortail reglages)
    {
        builder.Services.TryAddSingleton<ThemeActifPortail>();
        builder.Services.TryAddSingleton<ReglagesPoussesPortail>();
        // Demo (without password): only on explicit request, and never in "externalid" mode.
        var demo = reglages.ModeIdentite == ReglagesPortail.ModeDemo && reglages.DemoAutorisee
            ? builder.Configuration.GetSection("Portail:Identite:Demo").GetChildren().Select(c => c.Value)
            : [];
        var revendications = OptionsRevendications.Lire(builder.Configuration.GetSection("Portail:Identite:Revendications"));
        builder.Services.AddSingleton<IFournisseurIdentite>(new FournisseurDemo(demo));
        builder.Services.TryAddSingleton<AnnuairePortail>();
        builder.Services.AddSingleton<IConfigureOptions<OpenIdConnectOptions>, OptionsAnnuaire>();
        builder.Services.AddDataProtection().SetApplicationName("wilco-portail").PersistKeysToFileSystem(DossierSession(reglages.DossierSession));
        builder.Services.AddAntiforgery(o =>
        {
            o.Cookie.Name = "portail-csrf";
            o.Cookie.HttpOnly = true;
            o.Cookie.SameSite = SameSiteMode.Strict;
            o.Cookie.SecurePolicy = CookieSecurePolicy.Always;
            o.FormFieldName = "jeton";
        });
        var authentification = builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(o =>
        {
            o.Cookie.Name = Cookie;
            o.Cookie.HttpOnly = true;
            // Lax: the return from the directory is a navigation coming from another site; each form keeps its antiforgery token (Strict).
            o.Cookie.SameSite = SameSiteMode.Lax;
            o.Cookie.SecurePolicy = CookieSecurePolicy.Always;
            o.ExpireTimeSpan = TimeSpan.FromMinutes(reglages.SessionMinutes);
            o.SlidingExpiration = true;
            o.LoginPath = "/signin";
            // Forged, old or role-carrying cookie, absolute lifetime exceeded, group → client link removed: session refused, back to login;
            // role changed in the pushed links: applied right away.
            o.Events.OnValidatePrincipal = async c =>
            {
                var annuaire = c.HttpContext.RequestServices.GetRequiredService<AnnuairePortail>();
                var (valable, remplacant) = RevendicationsPortail.Revalider(c.Principal!, AnnuairePortail.Mode(annuaire.Config, reglages),
                    annuaire.Config?.Acces ?? [], c.HttpContext.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow(),
                    TimeSpan.FromMinutes(reglages.SessionMaxMinutes));
                // Session closed by "Log out" (or without an id): the cookie, even replayed, no longer opens anything.
                var fermee = RevendicationsPortail.SessionDe(c.Principal!) is not { } session
                             || c.HttpContext.RequestServices.GetRequiredService<MagasinPortail>().SessionFermee(session);
                if (!RevendicationsPortail.SessionValable(c.Principal!) || !valable || fermee)
                {
                    c.RejectPrincipal();
                    await c.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
                }
                else if (remplacant is not null)
                {
                    c.ReplacePrincipal(remplacant);
                    c.ShouldRenew = true;
                }
            };
            o.Events.OnRedirectToLogin = c =>
            {
                c.Response.Redirect("/signin");
                return Task.CompletedTask;
            };
        });
        authentification.AddCookie(SchemaChoix, o =>
        {
            o.Cookie.Name = SchemaChoix;
            o.Cookie.HttpOnly = true;
            o.Cookie.SameSite = SameSiteMode.Lax;
            o.Cookie.SecurePolicy = CookieSecurePolicy.Always;
            o.ExpireTimeSpan = TimeSpan.FromMinutes(10);
            o.SlidingExpiration = false;
        });
        authentification.AddOpenIdConnect(SchemaAnnuaire, o =>
        {
            o.SignInScheme = SchemaChoix;
            o.ResponseType = "code";
            o.ResponseMode = "query";
            o.UsePkce = true;
            o.MapInboundClaims = false;
            o.SaveTokens = false;
            o.GetClaimsFromUserInfoEndpoint = false;
            o.Scope.Clear();
            o.Scope.Add("openid");
            o.Scope.Add("profile");
            o.Scope.Add("email");
            // Signing keys and token exchange: only at the addresses the directory announces, never elsewhere on its behalf.
            o.BackchannelHttpHandler = new SocketsHttpHandler { AllowAutoRedirect = false };
            o.CallbackPath = LimiteConnexion.RetourAnnuaire;
            o.SignedOutCallbackPath = "/signout-callback-oidc";
            o.SignedOutRedirectUri = "/signin?m=sortie";
            o.CorrelationCookie.SameSite = SameSiteMode.Lax;
            o.CorrelationCookie.SecurePolicy = CookieSecurePolicy.Always;
            o.NonceCookie.SameSite = SameSiteMode.Lax;
            o.NonceCookie.SecurePolicy = CookieSecurePolicy.Always;
            o.TokenValidationParameters.NameClaimType = "name";
            o.TokenValidationParameters.ValidAlgorithms = [SecurityAlgorithms.RsaSha256, SecurityAlgorithms.RsaSsaPssSha256, SecurityAlgorithms.EcdsaSha256];
            o.Events.OnTokenValidated = c =>
            {
                var acces = c.HttpContext.RequestServices.GetRequiredService<AnnuairePortail>().Config?.Acces ?? [];
                if (RevendicationsPortail.DepuisAnnuaire(c.Principal!.Claims, revendications, acces) is not { } personne)
                {
                    c.Fail(RaisonRefus);
                    return Task.CompletedTask;
                }

                c.Principal = RevendicationsPortail.PrincipalChoix(personne, SchemaChoix);
                return Task.CompletedTask;
            };
            o.Events.OnRemoteFailure = c =>
            {
                c.Response.Redirect(RedirectionEchecAnnuaire(c.Failure));
                c.HandleResponse();
                return Task.CompletedTask;
            };
        });
        builder.Services.AddAuthorization();
        builder.Services.AddRateLimiter(o =>
        {
            o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            o.AddPolicy(PolitiqueGestes, http => RateLimitPartition.GetFixedWindowLimiter(
                http.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "anonyme", _ => new FixedWindowRateLimiterOptions { PermitLimit = 20, Window = TimeSpan.FromMinutes(1) }));
            // Pages of a logged-in person: each page reads the database under the common lock; one session does not slow down
            // the others. Without a session: nothing here (authorization redirects to login, limited separately).
            o.AddPolicy(PolitiquePages, http => http.User.Identity?.IsAuthenticated == true && http.User.FindFirstValue(ClaimTypes.NameIdentifier) is { } personne
                ? RateLimitPartition.GetFixedWindowLimiter(personne, _ => new FixedWindowRateLimiterOptions { PermitLimit = reglages.PagesParMinute, Window = TimeSpan.FromMinutes(1) })
                : RateLimitPartition.GetNoLimiter(""));
        });
    }

    /// <summary>Folder of the session keys, for the portal only: whoever reads them can write a valid session cookie.</summary>
    private static DirectoryInfo DossierSession(string chemin)
    {
        var dossier = Directory.CreateDirectory(chemin);
        MagasinPortail.ReserverAuPortail(chemin, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return dossier;
    }

    /// <summary>
    ///     Sends the person to the directory; if its published configuration cannot be read (outage, network), to <paramref name="sinon" />
    ///     rather than to an error page.
    /// </summary>
    private static async Task<IResult> VersAnnuaireAsync(ILogger journal, HttpContext http, Func<Task> envoyer, string sinon)
    {
        try
        {
            await envoyer();
            return Results.Empty;
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or OperationCanceledException
                                   && !http.RequestAborted.IsCancellationRequested && !http.Response.HasStarted)
        {
            journal.LogWarning("Annuaire des clients injoignable ({Raison})", ex.Message);
            return Results.Redirect(sinon);
        }
    }

    /// <summary>Plugs in the screens; <paramref name="verifierPorts" /> is true with the real listeners: isolates /sync (link port) from the screens (their port).</summary>
    public static void Utiliser(WebApplication app, ReglagesPortail reglages, int portSync, bool verifierPorts)
    {
        var css = new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            ["/theme.css"] = Ressource("theme.css"),
            ["/portail.css"] = Ressource("portail.css"),
        };

        // Real address behind a trusted proxy only (per-person login limit); any other source keeps its own.
        var (proxys, illisibles) = ProxysPortail.Lire(reglages.ProxysDeConfiance);
        if (illisibles.Count > 0)
            app.Logger.LogWarning("Portail:ProxysDeConfiance : entrées illisibles ignorées ({Entrees})", string.Join(", ", illisibles));
        if (!LimiteConnexion.ProxysRegles(reglages.ProxysDeConfiance))
            app.Logger.LogWarning("Portail:ProxysDeConfiance non réglé : derrière un reverse proxy, la limite des connexions compte l'adresse transmise sans la vérifier, " +
                                  "sous un plafond commun de {Plafond} par minute ; réglez l'adresse du proxy", LimiteConnexion.Commune);
        app.UseForwardedHeaders(proxys);

        app.Use(async (http, suite) =>
        {
            if (verifierPorts && !IsolationPorts.Autorise(http.Connection.LocalPort, http.Request.Path.Value, portSync))
            {
                http.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            var tete = http.Response.Headers;
            // Logout (form) goes back to the directory: only its origin is added to form-action.
            var annuaire = http.RequestServices.GetService<AnnuairePortail>()?.Config is { } config && Uri.TryCreate(config.Autorite, UriKind.Absolute, out var autorite)
                ? " " + autorite.GetLeftPart(UriPartial.Authority)
                : "";
            tete.ContentSecurityPolicy = $"default-src 'none'; style-src 'self'; img-src 'self'; font-src 'self'; form-action 'self'{annuaire}; base-uri 'none'; frame-ancestors 'none'";
            tete.XContentTypeOptions = "nosniff";
            tete.XFrameOptions = "DENY";
            tete["Referrer-Policy"] = "no-referrer";
            tete["Permissions-Policy"] = "camera=(), microphone=(), geolocation=()";
            tete.StrictTransportSecurity = "max-age=31536000";
            if (!css.ContainsKey(http.Request.Path.Value ?? ""))
                tete.CacheControl = "no-store";
            await suite();
        });
        // Refusal without content (unknown address, expired form, too many requests): a browser receives a page that says so, never a blank
        // page. After the port isolation (its 404 stays silent); the status does not change.
        app.UseStatusCodePages(async refus =>
        {
            var http = refus.HttpContext;
            if (!http.Request.Headers.Accept.ToString().Contains("text/html", StringComparison.OrdinalIgnoreCase))
                return;
            http.Response.ContentType = "text/html; charset=utf-8";
            await http.Response.WriteAsync(PagesPortail.Refus(http.Response.StatusCode, http.User.Identity?.IsAuthenticated == true), http.RequestAborted);
        });
        // Directory pushed or changed by the core: the OpenID handler reloads authority, application and secret on the next request.
        var annuairePortail = app.Services.GetRequiredService<AnnuairePortail>();
        var cacheOidc = app.Services.GetRequiredService<IOptionsMonitorCache<OpenIdConnectOptions>>();
        annuairePortail.Change += () => cacheOidc.TryRemove(SchemaAnnuaire);
        // Login limit before the authentication: the return from the directory is handled there, without reaching a route.
        var limite = LimiteConnexion.Limiteur(reglages.ProxysDeConfiance);
        app.Lifetime.ApplicationStopped.Register(limite.Dispose);
        app.Use(async (http, suite) =>
        {
            using var place = limite.AttemptAcquire(http);
            if (place.IsAcquired)
                await suite();
            else
                http.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        });
        app.UseAuthentication();
        app.UseAuthorization();
        app.UseRateLimiter();

        foreach (var (chemin, octets) in css)
            app.MapGet(chemin, (HttpContext http) =>
            {
                http.Response.Headers.CacheControl = "public, max-age=300";
                return Results.Bytes(octets, "text/css; charset=utf-8");
            });

        // Active theme of the core (token stylesheet, logo, loading indicator): served from what the core pushed, empty as long as it has
        // pushed nothing.
        app.MapGet(RegleThemePortail.AdresseCss, (ThemeActifPortail theme) => Results.Bytes(theme.Courant?.Css ?? [], "text/css; charset=utf-8"));
        app.MapGet(RegleThemePortail.AdresseLogo, (ThemeActifPortail theme) =>
            theme.Courant is { Logo: { } octets, TypeLogo: { } type } ? Results.Bytes(octets, type) : Results.NotFound());
        app.MapGet(RegleThemePortail.AdresseSpinner, (ThemeActifPortail theme) =>
            theme.Courant is { Spinner: { } octets, TypeSpinner: { } type } ? Results.Bytes(octets, type) : Results.NotFound());

        // Theme font, by its rank in what the core pushed (never a file name); same cache as the stylesheet.
        app.MapGet(RegleThemePortail.AdressePolice + "{rang:int}", (int rang, HttpContext http, ThemeActifPortail theme) =>
        {
            if (theme.Courant?.Polices is not { } polices || rang < 0 || rang >= polices.Count)
                return Results.NotFound();
            http.Response.Headers.CacheControl = "public, max-age=300";
            return Results.Bytes(polices[rang].Octets, polices[rang].Type);
        });

        // Old addresses (old demo): redirected to the new ones, in English.
        app.MapGet("/connexion", () => Results.Redirect("/signin", permanent: true));
        app.MapPost("/connexion", () => Results.Redirect("/signin", permanent: true, preserveMethod: true)).DisableAntiforgery();
        app.MapPost("/deconnexion", () => Results.Redirect("/signout", permanent: true, preserveMethod: true)).DisableAntiforgery();

        app.MapGet("/signin", async (HttpContext http, IAntiforgery anti, IFournisseurIdentite idp, AnnuairePortail annuaire, string? m) =>
            AnnuairePortail.Mode(annuaire.Config, reglages) switch
            {
                // After a refusal or a logout: never an automatic login again (the directory keeps its session), a button.
                ModeConnexion.Annuaire when Message(m) is { } texte => Page(PagesPortail.ConnexionAnnuaire(texte)),
                ModeConnexion.Annuaire => await VersAnnuaireAsync(app.Logger, http,
                    () => http.ChallengeAsync(SchemaAnnuaire, new AuthenticationProperties { RedirectUri = "/signin/choose" }), "/signin?m=echec"),
                ModeConnexion.Demo => Page(PagesPortail.Connexion(idp.Proposer(), Jeton(http, anti), Message(m))),
                _ => Page(PagesPortail.ConnexionIndisponible(Message(m))),
            });

        app.MapPost("/signin", async (HttpContext http, IAntiforgery anti, IFournisseurIdentite idp, AnnuairePortail annuaire) =>
        {
            if (AnnuairePortail.Mode(annuaire.Config, reglages) != ModeConnexion.Demo)
                return Results.NotFound();
            if (!await JetonValide(http, anti))
                return Results.StatusCode(StatusCodes.Status400BadRequest);
            var form = await http.Request.ReadFormAsync(http.RequestAborted);
            var identites = idp.Proposer();
            if (!int.TryParse(form["compte"], out var index) || index < 0 || index >= identites.Count)
                return Results.Redirect("/signin");
            var id = identites[index];
            await http.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme,
                RevendicationsPortail.Principal(id, CookieAuthenticationDefaults.AuthenticationScheme, http.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow()));
            return Results.Redirect("/");
        }).DisableAntiforgery();

        app.MapGet("/signin/choose", async (HttpContext http, IAntiforgery anti, MagasinPortail magasin) =>
        {
            if (await PersonneChoixAsync(http) is not { } personne)
                return Results.Redirect("/signin");
            switch (personne.Clients)
            {
                case []:
                    await http.SignOutAsync(SchemaChoix);
                    return Page(PagesPortail.SansAcces());
                case [var seul]:
                    return await OuvrirAsync(http, personne, seul);
                default:
                    return Page(PagesPortail.Choisir(personne.Nom,
                        [.. personne.Clients.Select(c => c.Partenaire
                            ? (PrefixeChoixPartenaire + c.Client, (magasin.LireVuesPartenaire(c.Client).Select(v => v.Vue.NomPartenaire).FirstOrDefault(n => n is not null) ?? c.Client) + " (partenaire)")
                            : (c.Client, magasin.LireVue(c.Client)?.Vue.Nom ?? c.Client))], Jeton(http, anti)));
            }
        });

        app.MapPost("/signin/choose", async (HttpContext http, IAntiforgery anti) =>
        {
            if (!await JetonValide(http, anti))
                return Results.StatusCode(StatusCodes.Status400BadRequest);
            if (await PersonneChoixAsync(http) is not { } personne)
                return Results.Redirect("/signin");
            var form = await http.Request.ReadFormAsync(http.RequestAborted);
            // Only a client opened by the directory to THIS person (never a code read from the form without a check).
            var valeur = form["client"].ToString();
            return personne.Clients.FirstOrDefault(c => string.Equals(c.Partenaire ? PrefixeChoixPartenaire + c.Client : c.Client, valeur, StringComparison.Ordinal)) is { } choisi
                ? await OuvrirAsync(http, personne, choisi)
                : Results.Redirect("/signin/choose");
        }).DisableAntiforgery();

        app.MapPost("/signout", async (HttpContext http, IAntiforgery anti, AnnuairePortail annuaire, MagasinPortail magasin, TimeProvider horloge) =>
        {
            if (!await JetonValide(http, anti))
                return Results.StatusCode(StatusCodes.Status400BadRequest);
            if (RevendicationsPortail.SessionDe(http.User) is { } session)
            {
                var maintenant = horloge.GetUtcNow();
                magasin.FermerSession(session, maintenant + TimeSpan.FromMinutes(reglages.SessionMaxMinutes), maintenant);
            }

            await http.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            await http.SignOutAsync(SchemaChoix);
            // Directory: its session is closed too (return through /signout-callback-oidc, then "You are logged out").
            return AnnuairePortail.Mode(annuaire.Config, reglages) == ModeConnexion.Annuaire
                ? await VersAnnuaireAsync(app.Logger, http,
                    () => http.SignOutAsync(SchemaAnnuaire, new AuthenticationProperties { RedirectUri = "/signin?m=sortie" }), "/signin?m=sortie")
                : Results.Redirect("/signin");
        }).RequireRateLimiting(PolitiquePages).DisableAntiforgery();

        app.MapGet("/", (HttpContext http, IAntiforgery anti, MagasinPortail magasin, TimeProvider horloge, string? m) =>
        {
            var (ctx, vues) = Contexte(http, anti, magasin, horloge, reglages);
            var filtre = ctx.Identite.Partenaire is null ? FiltrePortail.Aucun : RegleVues.Lire(http.Request.Query["client"], http.Request.Query["env"], vues);
            return Page(PagesPortail.Accueil(ctx, vues, filtre, [.. vues.SelectMany(v => magasin.LireDemandes(v.Client))], Message(m)));
        }).RequireAuthorization().RequireRateLimiting(PolitiquePages);

        app.MapGet("/serveur/{id}", (HttpContext http, IAntiforgery anti, MagasinPortail magasin, TimeProvider horloge, string id, string? m) =>
        {
            var (ctx, vues) = Contexte(http, anti, magasin, horloge, reglages);
            return RegleVues.Trouver(vues, id) is { } x
                ? Page(PagesPortail.Fiche(ctx, x.Serveur, magasin.LireDemandes(x.Vue.Client), Message(m), x.Vue))
                : Page(PagesPortail.Introuvable(ctx), StatusCodes.Status404NotFound);
        }).RequireAuthorization().RequireRateLimiting(PolitiquePages);

        Restauration(app, reglages);

        app.MapPost("/serveur/{id}/geste", async (HttpContext http, IAntiforgery anti, MagasinPortail magasin, TimeProvider horloge, string id) =>
        {
            if (!await JetonValide(http, anti))
                return Results.StatusCode(StatusCodes.Status400BadRequest);
            var form = await http.Request.ReadFormAsync(http.RequestAborted);
            var identite = Identite(http.User);
            var retour = form["retour"] == "accueil" ? "/" : "/serveur/" + Uri.EscapeDataString(id);
            string Vers(string code) => retour + "?m=" + code;
            if (RegleEcrans.GesteDeNom(form["geste"]) is not { } geste)
                return Results.Redirect(Vers("invalide"));
            // The client of the request is the one the server belongs to, among the allowed views (never read from the request).
            if (RegleVues.Trouver(Vues(identite, magasin), id) is not { Vue: var vue, Serveur: var serveur })
                return Results.NotFound();
            if (!RegleEcrans.GestePermis(geste, vue))
                return Results.Redirect(Vers("interdit"));
            if (!RegleEcrans.GestePossible(geste, serveur.Etat))
                return Results.Redirect(Vers("etat"));
            // A single pending request per server and per action, check and write together (form submitted twice).
            var demande = magasin.DemanderUneFois(vue.Client, id, geste, identite.Personne, horloge.GetUtcNow(), null, out var deja);
            return Results.Redirect(Vers(deja ? "deja" : demande is null ? "invalide" : "demande"));
        }).RequireAuthorization().RequireRateLimiting(PolitiqueGestes).DisableAntiforgery();
    }

    private static void Restauration(WebApplication app, ReglagesPortail reglages)
    {
        app.MapGet("/serveur/{id}/restaurer/{sauvegarde}", (HttpContext http, IAntiforgery anti, MagasinPortail magasin, TimeProvider horloge, string id, string sauvegarde) =>
        {
            var (ctx, vues) = Contexte(http, anti, magasin, horloge, reglages);
            if (RegleVues.Trouver(vues, id) is { } x && RegleEcrans.GestePermis(GestePortail.Restaurer, x.Vue)
                && (x.Serveur.Sauvegardes ?? []).FirstOrDefault(b => b.Id == sauvegarde) is { } choisie)
                return RegleEcrans.GestePossible(GestePortail.Restaurer, x.Serveur.Etat)
                    ? Page(PagesPortail.Restaurer(ctx, x.Serveur, choisie, null, x.Vue.Nom))
                    : Results.Redirect("/serveur/" + Uri.EscapeDataString(id) + "?m=etat");
            return Page(PagesPortail.Introuvable(ctx), StatusCodes.Status404NotFound);
        }).RequireAuthorization().RequireRateLimiting(PolitiquePages);

        app.MapPost("/serveur/{id}/restaurer", async (HttpContext http, IAntiforgery anti, MagasinPortail magasin, TimeProvider horloge, string id) =>
        {
            if (!await JetonValide(http, anti))
                return Results.StatusCode(StatusCodes.Status400BadRequest);
            var form = await http.Request.ReadFormAsync(http.RequestAborted);
            var identite = Identite(http.User);
            var retour = "/serveur/" + Uri.EscapeDataString(id);
            string Vers(string code) => retour + "?m=" + code;
            if (RegleVues.Trouver(Vues(identite, magasin), id) is not { Vue: var vue, Serveur: var serveur })
                return Results.NotFound();
            if (!RegleEcrans.GestePermis(GestePortail.Restaurer, vue))
                return Results.Redirect(Vers("interdit"));
            if (!RegleEcrans.GestePossible(GestePortail.Restaurer, serveur.Etat))
                return Results.Redirect(Vers("etat"));
            ModeRestauration? mode = form["mode"].ToString() switch { "acote" => ModeRestauration.ACote, "surplace" => ModeRestauration.SurPlace, _ => null };
            var choisie = form["sauvegarde"].ToString();
            if (mode is not { } m || (serveur.Sauvegardes ?? []).All(b => b.Id != choisie))
                return Results.Redirect(Vers("invalide"));
            // In place: the server name typed again (the core compares it a second time); alongside: no name, the server is not touched.
            var confirmation = m == ModeRestauration.SurPlace ? form["confirmation"].ToString().Trim() : null;
            if (m == ModeRestauration.SurPlace && !string.Equals(confirmation, serveur.Nom, StringComparison.Ordinal))
                return Results.Redirect(Vers("confirmation"));
            // "demarrer": page opened before the box went away; the core refuses it and says why.
            // A single restore in progress per server, check and write together (double submit: never two copies).
            var demande = magasin.DemanderUneFois(vue.Client, id, GestePortail.Restaurer, identite.Personne, horloge.GetUtcNow(),
                new Restauration(choisie, m, form["demarrer"].ToString() == "1" && m == ModeRestauration.ACote, confirmation), out var deja);
            return Results.Redirect(Vers(deja ? "deja" : demande is null ? "invalide" : "restauration"));
        }).RequireAuthorization().RequireRateLimiting(PolitiqueGestes).DisableAntiforgery();
    }

    private static IdentitePortail Identite(ClaimsPrincipal utilisateur) => RevendicationsPortail.Lire(utilisateur);

    /// <summary>"consultation" role: the view without any action (no button, no request accepted).</summary>
    internal static VueClient? Pour(IdentitePortail identite, VueClient? vue) =>
        vue is null || identite.Role == RolePortail.Exploitation ? vue : vue with { Gestes = [] };

    private static async Task<PersonneAnnuaire?> PersonneChoixAsync(HttpContext http) =>
        await http.AuthenticateAsync(SchemaChoix) is { Succeeded: true, Principal: { } principal } ? RevendicationsPortail.LireChoix(principal) : null;

    private static async Task<IResult> OuvrirAsync(HttpContext http, PersonneAnnuaire personne, ClientOuvert client)
    {
        await http.SignOutAsync(SchemaChoix);
        await http.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, RevendicationsPortail.Principal(
            client.Partenaire
                ? new IdentitePortail(personne.Personne, personne.Nom, "", client.Role, client.Client, client.Liens)
                : new IdentitePortail(personne.Personne, personne.Nom, client.Client, client.Role, Liens: client.Liens), CookieAuthenticationDefaults.AuthenticationScheme,
            http.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow()));
        return Results.Redirect("/");
    }

    private static (ContextePage Ctx, IReadOnlyList<VueClient> Vues) Contexte(HttpContext http, IAntiforgery anti, MagasinPortail magasin, TimeProvider horloge,
        ReglagesPortail reglages)
    {
        var identite = Identite(http.User);
        var maintenant = horloge.GetUtcNow();
        var vues = Vues(identite, magasin);
        var nom = identite.Partenaire is { } p
            ? vues.Select(v => v.NomPartenaire).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n)) ?? p
            : (vues.Count > 0 ? vues[0].Nom : identite.Client);
        // Threshold, data age and support contact: those of the core's Settings as soon as they have arrived (pushed with the views).
        var courants = http.RequestServices.GetRequiredService<ReglagesPoussesPortail>().Sur(reglages);
        return (new ContextePage(identite, nom, magasin.AgeSecondes(maintenant), courants, Jeton(http, anti), maintenant), vues);
    }

    /// <summary>
    ///     Views allowed to the session, role applied (consultation: no action): that of its client, or those of its partner's clients
    ///     (read by the partner code, then rechecked by <see cref="RegleVues.Permises" />).
    /// </summary>
    internal static IReadOnlyList<VueClient> Vues(IdentitePortail identite, MagasinPortail magasin)
    {
        IEnumerable<VueClient> lues = identite.Partenaire is { } p
            ? magasin.LireVuesPartenaire(p).Select(v => v.Vue)
            : magasin.LireVue(identite.Client) is { } recue ? [recue.Vue] : [];
        return [.. RegleVues.Permises(identite, lues).Select(v => Pour(identite, v)!)];
    }

    /// <summary>Value of a partner choice on the "choose" screen (a client code never contains ":").</summary>
    private const string PrefixeChoixPartenaire = "partenaire:";

    private static JetonFormulaire Jeton(HttpContext http, IAntiforgery anti)
    {
        var jetons = anti.GetAndStoreTokens(http);
        return new JetonFormulaire(jetons.FormFieldName, jetons.RequestToken ?? "");
    }

    private static async Task<bool> JetonValide(HttpContext http, IAntiforgery anti)
    {
        try
        {
            await anti.ValidateRequestAsync(http);
            return true;
        }
        catch (AntiforgeryValidationException)
        {
            return false;
        }
    }

    private static string? Message(string? code) => code is not null && _Messages.TryGetValue(code, out var texte) ? texte : null;

    private static IResult Page(string html, int statut = StatusCodes.Status200OK) => Results.Text(html, "text/html; charset=utf-8", null, statut);

    private static byte[] Ressource(string nom)
    {
        using var flux = Assembly.GetExecutingAssembly().GetManifestResourceStream(nom) ?? throw new InvalidOperationException($"Ressource {nom} absente.");
        using var memoire = new MemoryStream();
        flux.CopyTo(memoire);
        return memoire.ToArray();
    }
}
