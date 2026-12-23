using System.Security.Claims;
using Microsoft.Extensions.Configuration;
using Wilco.Contrats;

namespace Wilco.Portail.Tests;

/// <summary>Client directory (Entra External ID) on the portal side: access by group, role, login mode, push from the core.</summary>
[TestFixture]
public sealed class AnnuairePortailTests
{
    private const string GroupeAlpha = "aaaaaaaa-0000-0000-0000-000000000001";
    private const string GroupeAlphaExploit = "aaaaaaaa-0000-0000-0000-000000000002";
    private const string GroupePartenaire = "bbbbbbbb-0000-0000-0000-000000000003";

    private static readonly AccesAnnuaire[] _Acces =
    [
        new(GroupeAlpha, "alpha", RolePortail.Consultation),
        new(GroupeAlphaExploit, "alpha", RolePortail.Exploitation),
        new(GroupePartenaire, "beta", RolePortail.Exploitation, "infogerant"),
        new(GroupePartenaire, "gamma", RolePortail.Exploitation, "infogerant"),
    ];

    private static readonly ConfigAnnuaire _Config = new("https://contoso.ciamlogin.com/11111111-1111-1111-1111-111111111111/v2.0",
        "22222222-2222-2222-2222-222222222222", "secret-de-test", _Acces);

    private static Claim[] Jeton(params string[] groupes) =>
        [new("sub", "Zx-9_abc"), new("name", "Marie Laurent"), .. groupes.Select(g => new Claim("groups", g))];

    [Test]
    public void DepuisAnnuaire_WhenNoMappedGroup_ShouldGiveNoClient()
    {
        var personne = RevendicationsPortail.DepuisAnnuaire(Jeton("cccccccc-0000-0000-0000-000000000009"), new OptionsRevendications(), _Acces);

        Assert.That(personne?.Clients, Is.Empty);
        Assert.That(personne?.Nom, Is.EqualTo("Marie Laurent"));
    }

    [Test]
    public void DepuisAnnuaire_WhenTwoGroupsOpenSameClient_ShouldKeepStrongestRole()
    {
        var personne = RevendicationsPortail.DepuisAnnuaire(Jeton(GroupeAlpha, GroupeAlphaExploit), new OptionsRevendications(), _Acces);

        Assert.That(personne?.Clients, Is.EqualTo(new[] { new ClientOuvert("alpha", RolePortail.Exploitation) }));
    }

    [Test]
    public void DepuisAnnuaire_WhenPartnerGroup_ShouldOpenThePartnerNotEachClient()
    {
        var personne = RevendicationsPortail.DepuisAnnuaire(Jeton(GroupePartenaire), new OptionsRevendications(), _Acces);

        Assert.That(personne?.Clients, Is.EqualTo(new[] { new ClientOuvert("infogerant", RolePortail.Exploitation, true) }));
    }

    [TestCase("roles")]
    [TestCase("wids")]
    [TestCase(ClaimTypes.Role)]
    public void DepuisAnnuaire_WhenStaffRoleClaim_ShouldRefuse(string type)
    {
        var personne = RevendicationsPortail.DepuisAnnuaire([.. Jeton(GroupeAlphaExploit), new Claim(type, "DevOps")], new OptionsRevendications(), _Acces);

        Assert.That(personne, Is.Null);
    }

    [Test]
    public void PrincipalChoix_WhenRead_ShouldKeepClientsButNeverGroups()
    {
        var personne = RevendicationsPortail.DepuisAnnuaire(Jeton(GroupePartenaire), new OptionsRevendications(), _Acces)!;

        var principal = RevendicationsPortail.PrincipalChoix(personne, EcransPortail.SchemaChoix);

        Assert.That(principal.Claims.Any(c => c.Type == "groups" || c.Value.Contains(GroupePartenaire, StringComparison.Ordinal)), Is.False);
        Assert.That(RevendicationsPortail.LireChoix(principal)?.Clients, Is.EqualTo(personne.Clients));
    }

    // The session follows the pushed links on every request (role lowered, link removed, mode changed) and has an absolute lifetime.
    [Test]
    public void Revalider_WhenLinksChangeOrLifetimeEnds_ShouldDowngradeOrSignOut()
    {
        var maintenant = new DateTimeOffset(2026, 11, 4, 12, 0, 0, TimeSpan.Zero);
        var personne = RevendicationsPortail.DepuisAnnuaire(Jeton(GroupeAlpha, GroupeAlphaExploit), new OptionsRevendications(), _Acces)!;
        var choix = RevendicationsPortail.LireChoix(RevendicationsPortail.PrincipalChoix(personne, EcransPortail.SchemaChoix))!.Clients.Single();
        var session = RevendicationsPortail.Principal(new IdentitePortail(personne.Personne, personne.Nom, choix.Client, choix.Role, Liens: choix.Liens), "Cookies", maintenant);
        var huitHeures = TimeSpan.FromHours(8);
        (bool, RolePortail?) Juger(ModeConnexion mode, IReadOnlyList<AccesAnnuaire> acces, TimeSpan apres)
        {
            var (valable, remplacant) = RevendicationsPortail.Revalider(session, mode, acces, maintenant + apres, huitHeures);
            return (valable, remplacant is null ? null : RevendicationsPortail.Lire(remplacant).Role);
        }

        Assert.Multiple(() =>
        {
            Assert.That(session.Claims.Any(c => c.Value.Contains(GroupeAlpha, StringComparison.Ordinal)), Is.False, "jamais un groupe dans la session");
            Assert.That(Juger(ModeConnexion.Annuaire, _Acces, TimeSpan.FromHours(1)), Is.EqualTo((true, (RolePortail?)null)));
            Assert.That(Juger(ModeConnexion.Annuaire, [.. _Acces.Where(a => a.Groupe != GroupeAlphaExploit)], TimeSpan.Zero), Is.EqualTo((true, (RolePortail?)RolePortail.Consultation)));
            Assert.That(Juger(ModeConnexion.Annuaire, [.. _Acces.Where(a => a.Client != "alpha")], TimeSpan.Zero).Item1, Is.False, "lien retiré");
            Assert.That(Juger(ModeConnexion.Indisponible, _Acces, TimeSpan.Zero).Item1, Is.False, "annuaire plus poussé");
            Assert.That(Juger(ModeConnexion.Annuaire, _Acces, huitHeures + TimeSpan.FromMinutes(1)).Item1, Is.False, "durée absolue");
            Assert.That(RevendicationsPortail.Revalider(RevendicationsPortail.Principal(new IdentitePortail("p", "P", "alpha"), "Cookies", maintenant),
                ModeConnexion.Annuaire, _Acces, maintenant, huitHeures).Valable, Is.False, "session de démo quand l'annuaire est actif");
        });
    }

    [Test]
    public void Pour_WhenConsultationRole_ShouldRemoveEveryGesture()
    {
        var vue = new VueClient("alpha", "Alpha SA", [], [GestePortail.Demarrer, GestePortail.Restaurer]);

        Assert.That(EcransPortail.Pour(new IdentitePortail("p", "P", "alpha", RolePortail.Consultation), vue)?.Gestes, Is.Empty);
        Assert.That(EcransPortail.Pour(new IdentitePortail("p", "P", "alpha", RolePortail.Exploitation), vue)?.Gestes, Has.Count.EqualTo(2));
    }

    [TestCase("demo", "true", false, ModeConnexion.Demo)]
    [TestCase("demo", "false", false, ModeConnexion.Indisponible)]
    [TestCase("externalid", "true", false, ModeConnexion.Indisponible)]
    [TestCase("demo", "true", true, ModeConnexion.Annuaire)]
    [TestCase("externalid", "false", true, ModeConnexion.Annuaire)]
    public void Mode_WhenConfigPushedOrNot_ShouldSwitch(string mode, string demo, bool pousse, ModeConnexion attendu)
    {
        var reglages = ReglagesPortail.Lire(new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["Identite:Mode"] = mode, ["Identite:DemoAutorisee"] = demo }).Build());

        Assert.That(AnnuairePortail.Mode(pousse ? _Config : null, reglages), Is.EqualTo(attendu));
    }

    [Test]
    public void Recevoir_WhenPushCarriesDirectory_ShouldSwitchThenCloseWhenRemoved()
    {
        var dossier = Path.Combine(Path.GetTempPath(), "portail-annuaire-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dossier);
        try
        {
            var annuaire = new AnnuairePortail();
            var changements = 0;
            annuaire.Change += () => changements++;
            var serveur = new ServeurSync(new MagasinPortail(Path.Combine(dossier, "p.db")), TimeProvider.System, annuaire: annuaire);

            serveur.Recevoir(new PousseeVues(RegleSync.Version, DateTimeOffset.UtcNow, [], _Config));
            var apres = annuaire.Config;
            serveur.Recevoir(new PousseeVues(RegleSync.Version, DateTimeOffset.UtcNow, []));

            Assert.That(apres, Is.EqualTo(_Config));
            Assert.That(annuaire.Config, Is.Null);
            Assert.That(changements, Is.EqualTo(2));
            Assert.That(serveur.Recevoir(new PousseeVues(RegleSync.Version, DateTimeOffset.UtcNow, [], _Config with { Autorite = "https://evil.example/v2.0" })), Is.Null);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            Directory.Delete(dossier, true);
        }
    }

    [Test]
    public void ToString_WhenConfigLogged_ShouldNeverShowSecret()
    {
        Assert.That(_Config.ToString(), Does.Not.Contain("secret-de-test"));
        Assert.That(new PousseeVues(1, default, [], _Config).ToString(), Does.Not.Contain("secret-de-test"));
    }

    // Portal account of a client: the group "client-<nom>" held by wilco opens its single client; removing or replacing the account
    // recreates the group (different id), the session opened with the old one is refused on its next request.
    private const string GroupeClientAcme = "dddddddd-0000-4000-8000-000000000001";
    private const string GroupeClientAcmeRecree = "dddddddd-0000-4000-8000-000000000002";

    [Test]
    public void DepuisAnnuaire_WhenClientAccountGroup_ShouldOpenExactlyItsClientAndKeepPartnerGroupsAsTheyAre()
    {
        AccesAnnuaire[] acces = [.. _Acces, new(GroupeClientAcme, "acme", RolePortail.Exploitation)];
        Assert.Multiple(() =>
        {
            Assert.That(RevendicationsPortail.DepuisAnnuaire(Jeton(GroupeClientAcme), new OptionsRevendications(), acces)?.Clients,
                Is.EqualTo(new[] { new ClientOuvert("acme", RolePortail.Exploitation) }), "one");
            Assert.That(RevendicationsPortail.DepuisAnnuaire(Jeton(GroupeClientAcmeRecree), new OptionsRevendications(), acces)?.Clients, Is.Empty, "none");
            Assert.That(RevendicationsPortail.DepuisAnnuaire(Jeton(GroupeClientAcme, GroupePartenaire), new OptionsRevendications(), acces)?.Clients.Select(c => c.Client),
                Is.EqualTo(new[] { "infogerant", "acme" }), "partner kept");
            Assert.That(RevendicationsPortail.DepuisAnnuaire(Jeton(GroupeClientAcme, GroupeAlpha), new OptionsRevendications(), acces)?.Clients.Select(c => c.Client),
                Is.EqualTo(new[] { "acme", "alpha" }), "two: one choice per client, never merged");
        });
    }

    [Test]
    public void Revalider_WhenTheRoleChanges_ShouldKeepTheSessionIdSoSignOutStillClosesIt()
    {
        var maintenant = new DateTimeOffset(2026, 11, 4, 12, 0, 0, TimeSpan.Zero);
        var personne = RevendicationsPortail.DepuisAnnuaire(Jeton(GroupeAlpha, GroupeAlphaExploit), new OptionsRevendications(), _Acces)!;
        var choix = RevendicationsPortail.LireChoix(RevendicationsPortail.PrincipalChoix(personne, EcransPortail.SchemaChoix))!.Clients.Single();
        var session = RevendicationsPortail.Principal(new IdentitePortail(personne.Personne, personne.Nom, choix.Client, choix.Role, Liens: choix.Liens), "Cookies", maintenant);

        var (_, remplacant) = RevendicationsPortail.Revalider(session, ModeConnexion.Annuaire, [.. _Acces.Where(a => a.Groupe != GroupeAlphaExploit)], maintenant,
            TimeSpan.FromHours(8));

        Assert.That(RevendicationsPortail.SessionDe(session), Is.Not.Null);
        Assert.That(RevendicationsPortail.SessionDe(remplacant!), Is.EqualTo(RevendicationsPortail.SessionDe(session)));
    }

    [Test]
    public void Revalider_WhenClientAccountGroupRecreated_ShouldRefuseTheOpenSession()
    {
        var maintenant = new DateTimeOffset(2026, 11, 13, 12, 0, 0, TimeSpan.Zero);
        AccesAnnuaire[] avant = [new(GroupeClientAcme, "acme", RolePortail.Exploitation)];
        AccesAnnuaire[] apres = [new(GroupeClientAcmeRecree, "acme", RolePortail.Exploitation)];
        var personne = RevendicationsPortail.DepuisAnnuaire(Jeton(GroupeClientAcme), new OptionsRevendications(), avant)!;
        var choix = RevendicationsPortail.LireChoix(RevendicationsPortail.PrincipalChoix(personne, EcransPortail.SchemaChoix))!.Clients.Single();
        var session = RevendicationsPortail.Principal(new IdentitePortail(personne.Personne, personne.Nom, choix.Client, choix.Role, Liens: choix.Liens), "Cookies", maintenant);

        Assert.That(RevendicationsPortail.Revalider(session, ModeConnexion.Annuaire, avant, maintenant, TimeSpan.FromHours(8)).Valable, Is.True);
        Assert.That(RevendicationsPortail.Revalider(session, ModeConnexion.Annuaire, apres, maintenant, TimeSpan.FromHours(8)).Valable, Is.False);
    }
}
