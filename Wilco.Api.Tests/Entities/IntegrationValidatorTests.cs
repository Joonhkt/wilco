using Entities.Models;
using Entities.Resources;
using Entities.Validation;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class IntegrationValidatorTests
{
    private static IntegrationUpsertRequest Smtp(string host = "smtp.office365.com", string user = "", string? password = null, string from = "wilco@example.com",
        bool enabled = true, params string[] recipients) => new()
    {
        Enabled = enabled, Url = host, Username = user, Secret = password,
        Options = new IntegrationOptions { FromAddress = from, Security = SmtpSecurity.StartTls, ItRecipients = recipients }
    };

    private static IntegrationUpsertRequest Odoo(string url = "https://example.odoo.com", string database = "example", string login = "wilco@example.com",
        string? key = "abc123", string? model = null, int? team = null, string? field = "partner_email") => new()
    {
        Enabled = true, Url = url, Username = login, Secret = key,
        Options = new IntegrationOptions { Database = database, Model = model, TeamId = team, RequesterEmailField = field }
    };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("SecretDestination_WhenTheSecretIsKeptButItsDestinationChanges_ShouldRefuse", SecretDestination_WhenTheSecretIsKeptButItsDestinationChanges_ShouldRefuse),
            ("IsComplete_ShouldRequireWhatEachChannelNeedsToSend", IsComplete_ShouldRequireWhatEachChannelNeedsToSend),
            ("Settings_WhenGuacamole_ShouldRequireServiceAccountAndCheckOptionalFields", Settings_WhenGuacamole_ShouldRequireServiceAccountAndCheckOptionalFields),
            ("Settings_WhenSemaphore_ShouldRequireUrlAndTokenAndAPositiveProject", Settings_WhenSemaphore_ShouldRequireUrlAndTokenAndAPositiveProject),
            ("Settings_WhenUptimeKuma_ShouldRequireAtLeastOneValidStatusPage", Settings_WhenUptimeKuma_ShouldRequireAtLeastOneValidStatusPage),
            ("StatusPageList_WhenEntriesAreBlankNullOrRepeated_ShouldKeepEachPageOnce", StatusPageList_WhenEntriesAreBlankNullOrRepeated_ShouldKeepEachPageOnce),
            ("Settings_WhenOdooFieldsInvalid_ShouldReject", Settings_WhenOdooFieldsInvalid_ShouldReject),
            ("ServiceUrl_ShouldAcceptAHttpBaseWithAnOptionalPathOnly", ServiceUrl_ShouldAcceptAHttpBaseWithAnOptionalPathOnly),
            ("SemaphoreVars_ShouldAcceptAJsonObjectOrNothing", SemaphoreVars_ShouldAcceptAJsonObjectOrNothing),
            ("Address_WhenOnlyTheUrlIsGiven_ShouldAcceptAValidServiceUrlAndRefuseTheRest", Address_WhenOnlyTheUrlIsGiven_ShouldAcceptAValidServiceUrlAndRefuseTheRest),
            ("Settings_WhenDisabled_ShouldAcceptIncompleteButCheckFormats", Settings_WhenDisabled_ShouldAcceptIncompleteButCheckFormats),
            ("Settings_WhenSmtpUserWithoutPassword_ShouldRequireOneUnlessStored", Settings_WhenSmtpUserWithoutPassword_ShouldRequireOneUnlessStored),
            ("Settings_WhenRecipientInvalidOrTooMany_ShouldReject", Settings_WhenRecipientInvalidOrTooMany_ShouldReject),
            ("Settings_WhenTeamsEnabledWithoutWebhook_ShouldRequireOneUnlessStored", Settings_WhenTeamsEnabledWithoutWebhook_ShouldRequireOneUnlessStored),
            ("Managed_ShouldListNotificationChannelsThenConnectors", Managed_ShouldListNotificationChannelsThenConnectors),
            ("""Settings_WhenTeamsWebhook_ShouldAcceptHttpUrlOnly ("https://prod-12.westeurope.logic.azure.com:443/workflows/abc/triggers/manual/paths/invoke?api-version=2016-06-01&sig=xyz", true)""", () => Settings_WhenTeamsWebhook_ShouldAcceptHttpUrlOnly("https://prod-12.westeurope.logic.azure.com:443/workflows/abc/triggers/manual/paths/invoke?api-version=2016-06-01&sig=xyz", true)),
            ("""Settings_WhenTeamsWebhook_ShouldAcceptHttpUrlOnly ("http://fake-services:8090/teams/webhook", true)""", () => Settings_WhenTeamsWebhook_ShouldAcceptHttpUrlOnly("http://fake-services:8090/teams/webhook", true)),
            ("""Settings_WhenTeamsWebhook_ShouldAcceptHttpUrlOnly ("prod-12.westeurope.logic.azure.com/workflows/abc", false)""", () => Settings_WhenTeamsWebhook_ShouldAcceptHttpUrlOnly("prod-12.westeurope.logic.azure.com/workflows/abc", false)),
            ("""Settings_WhenTeamsWebhook_ShouldAcceptHttpUrlOnly ("https://user:pass@example.com/hook", false)""", () => Settings_WhenTeamsWebhook_ShouldAcceptHttpUrlOnly("https://user:pass@example.com/hook", false)),
            ("""Settings_WhenTeamsWebhook_ShouldAcceptHttpUrlOnly ("ftp://example.com/hook", false)""", () => Settings_WhenTeamsWebhook_ShouldAcceptHttpUrlOnly("ftp://example.com/hook", false)),
            ("""Settings_WhenSmtpHostIsANameOrAnAddress_ShouldAccept ("smtp.office365.com")""", () => Settings_WhenSmtpHostIsANameOrAnAddress_ShouldAccept("smtp.office365.com")),
            ("""Settings_WhenSmtpHostIsANameOrAnAddress_ShouldAccept ("fake-services")""", () => Settings_WhenSmtpHostIsANameOrAnAddress_ShouldAccept("fake-services")),
            ("""Settings_WhenSmtpHostIsANameOrAnAddress_ShouldAccept ("172.21.3.10")""", () => Settings_WhenSmtpHostIsANameOrAnAddress_ShouldAccept("172.21.3.10")),
            ("""Settings_WhenSmtpHostIsANameOrAnAddress_ShouldAccept ("localhost")""", () => Settings_WhenSmtpHostIsANameOrAnAddress_ShouldAccept("localhost")),
            ("""Settings_WhenSmtpHostHasSchemePortOrSpaces_ShouldReject ("smtp://smtp.office365.com")""", () => Settings_WhenSmtpHostHasSchemePortOrSpaces_ShouldReject("smtp://smtp.office365.com")),
            ("""Settings_WhenSmtpHostHasSchemePortOrSpaces_ShouldReject ("smtp.office365.com:587")""", () => Settings_WhenSmtpHostHasSchemePortOrSpaces_ShouldReject("smtp.office365.com:587")),
            ("""Settings_WhenSmtpHostHasSchemePortOrSpaces_ShouldReject (" smtp.office365.com")""", () => Settings_WhenSmtpHostHasSchemePortOrSpaces_ShouldReject(" smtp.office365.com")),
            ("""Settings_WhenSmtpHostHasSchemePortOrSpaces_ShouldReject ("")""", () => Settings_WhenSmtpHostHasSchemePortOrSpaces_ShouldReject("")),
            ("Settings_WhenSmtpPasswordWithoutUser_ShouldReject", Settings_WhenSmtpPasswordWithoutUser_ShouldReject),
            ("Settings_WhenSmtpPortOutOfRange_ShouldReject", Settings_WhenSmtpPortOutOfRange_ShouldReject),
            ("Settings_WhenOdooComplete_ShouldAccept", Settings_WhenOdooComplete_ShouldAccept),
            ("""Settings_WhenOdooUrlPointsToWebClientOrHasQuery_ShouldReject ("https://example.odoo.com/web")""", () => Settings_WhenOdooUrlPointsToWebClientOrHasQuery_ShouldReject("https://example.odoo.com/web")),
            ("""Settings_WhenOdooUrlPointsToWebClientOrHasQuery_ShouldReject ("https://example.odoo.com/jsonrpc")""", () => Settings_WhenOdooUrlPointsToWebClientOrHasQuery_ShouldReject("https://example.odoo.com/jsonrpc")),
            ("""Settings_WhenOdooUrlPointsToWebClientOrHasQuery_ShouldReject ("https://example.odoo.com/?db=x")""", () => Settings_WhenOdooUrlPointsToWebClientOrHasQuery_ShouldReject("https://example.odoo.com/?db=x")),
            ("""Settings_WhenOdooUrlPointsToWebClientOrHasQuery_ShouldReject ("example.odoo.com")""", () => Settings_WhenOdooUrlPointsToWebClientOrHasQuery_ShouldReject("example.odoo.com")),
            ("Settings_WhenOdooBehindAPathPrefix_ShouldAccept", Settings_WhenOdooBehindAPathPrefix_ShouldAccept),
            ("SemaphoreTaskLimit_ShouldStayWithinWhatSemaphoreReturns (1, true)", () => SemaphoreTaskLimit_ShouldStayWithinWhatSemaphoreReturns(1, true)),
            ("SemaphoreTaskLimit_ShouldStayWithinWhatSemaphoreReturns (200, true)", () => SemaphoreTaskLimit_ShouldStayWithinWhatSemaphoreReturns(200, true)),
            ("SemaphoreTaskLimit_ShouldStayWithinWhatSemaphoreReturns (0, false)", () => SemaphoreTaskLimit_ShouldStayWithinWhatSemaphoreReturns(0, false)),
            ("SemaphoreTaskLimit_ShouldStayWithinWhatSemaphoreReturns (201, false)", () => SemaphoreTaskLimit_ShouldStayWithinWhatSemaphoreReturns(201, false)),
            ("""Email_ShouldAcceptAsciiAddressesWithADomainOnly ("it@example.com", true)""", () => Email_ShouldAcceptAsciiAddressesWithADomainOnly("it@example.com", true)),
            ("""Email_ShouldAcceptAsciiAddressesWithADomainOnly ("prenom.nom+labo@sous.domaine.example", true)""", () => Email_ShouldAcceptAsciiAddressesWithADomainOnly("prenom.nom+labo@sous.domaine.example", true)),
            ("""Email_ShouldAcceptAsciiAddressesWithADomainOnly ("demo@local", false)""", () => Email_ShouldAcceptAsciiAddressesWithADomainOnly("demo@local", false)),
            ("""Email_ShouldAcceptAsciiAddressesWithADomainOnly ("julie@example.com\r\nBcc: x@y.example", false)""", () => Email_ShouldAcceptAsciiAddressesWithADomainOnly("julie@example.com\r\nBcc: x@y.example", false)),
            ("""Email_ShouldAcceptAsciiAddressesWithADomainOnly ("éric@example.com", false)""", () => Email_ShouldAcceptAsciiAddressesWithADomainOnly("éric@example.com", false)),
            ("""Email_ShouldAcceptAsciiAddressesWithADomainOnly ("it@example.com\n", false)""", () => Email_ShouldAcceptAsciiAddressesWithADomainOnly("it@example.com\n", false)),
            ("DefaultSmtpPort_ShouldFollowTheEncryption (SmtpSecurity.None, 25)", () => DefaultSmtpPort_ShouldFollowTheEncryption(SmtpSecurity.None, 25)),
            ("DefaultSmtpPort_ShouldFollowTheEncryption (SmtpSecurity.StartTls, 587)", () => DefaultSmtpPort_ShouldFollowTheEncryption(SmtpSecurity.StartTls, 587)),
            ("DefaultSmtpPort_ShouldFollowTheEncryption (SmtpSecurity.Ssl, 465)", () => DefaultSmtpPort_ShouldFollowTheEncryption(SmtpSecurity.Ssl, 465)));

        void SecretDestination_WhenTheSecretIsKeptButItsDestinationChanges_ShouldRefuse()
        {
            var smtp = new IntegrationDto
            {
                Type = IntegrationType.Smtp, Url = "smtp.office365.com", Port = 587, Username = "wilco", HasSecret = true,
                Options = new IntegrationOptions { Security = SmtpSecurity.StartTls }
            };
            var kept = Smtp(user: "wilco") with { Port = 587 };
            var guacamole = new IntegrationDto { Type = IntegrationType.Guacamole, Url = "https://outils.test/guacamole", Username = "svc", HasSecret = true };
            var guacamoleForm = new IntegrationUpsertRequest { Enabled = true, Url = "https://outils.test/guacamole/", Username = "svc" };
            string? Check(IntegrationType type, IntegrationUpsertRequest request, IntegrationDto saved) => IntegrationValidator.SecretDestination(type, request, saved);

            Assert.Multiple(() =>
            {
                Assert.That(Check(IntegrationType.Smtp, kept, smtp), Is.Null, "même destination");
                Assert.That(Check(IntegrationType.Smtp, kept with { Url = "smtp.ailleurs.test" }, smtp), Is.EqualTo(Messages.Validation_Network_SecretNewDestination));
                Assert.That(Check(IntegrationType.Smtp, kept with { Port = 25 }, smtp), Is.Not.Null, "autre port");
                Assert.That(Check(IntegrationType.Smtp, kept with { Username = "autre" }, smtp), Is.Not.Null, "autre compte");
                Assert.That(Check(IntegrationType.Smtp, kept with { Options = kept.Options with { Security = SmtpSecurity.None } }, smtp), Is.Not.Null, "sans chiffrement");
                Assert.That(Check(IntegrationType.Smtp, kept with { Url = "smtp.ailleurs.test", Secret = "nouveau" }, smtp), Is.Null, "secret retapé");
                Assert.That(Check(IntegrationType.Smtp, kept with { Url = "smtp.ailleurs.test", ClearSecret = true }, smtp), Is.Null, "secret retiré");
                Assert.That(Check(IntegrationType.Smtp, kept with { Url = "smtp.ailleurs.test" }, smtp with { HasSecret = false }), Is.Null, "aucun secret enregistré");
                Assert.That(Check(IntegrationType.Guacamole, guacamoleForm, guacamole), Is.Null, "« / » final ignoré");
                Assert.That(Check(IntegrationType.Guacamole, guacamoleForm with { Options = new IntegrationOptions { SkipTlsVerification = true } }, guacamole), Is.Not.Null,
                    "certificat plus vérifié");
                Assert.That(Check(IntegrationType.Odoo, Odoo(key: null, url: "https://contoso.odoo.com"),
                    new IntegrationDto { Type = IntegrationType.Odoo, Url = "https://example.odoo.com", Username = "wilco@example.com", HasSecret = true }), Is.Not.Null);
            });
        }

        void IsComplete_ShouldRequireWhatEachChannelNeedsToSend()
        {
            var smtp = new IntegrationOptions { FromAddress = "wilco@example.com" };
            var odoo = new IntegrationOptions { Database = "example" };

            Assert.Multiple(() =>
            {
                Assert.That(IntegrationValidator.IsComplete(IntegrationType.Smtp, "smtp.local", "", false, smtp), Is.True, "relais sans authentification");
                Assert.That(IntegrationValidator.IsComplete(IntegrationType.Smtp, "smtp.local", "compte", false, smtp), Is.False, "compte sans mot de passe");
                Assert.That(IntegrationValidator.IsComplete(IntegrationType.Smtp, "smtp.local", "", false, new IntegrationOptions()), Is.False, "sans expéditeur");
                Assert.That(IntegrationValidator.IsComplete(IntegrationType.Teams, "", "", true, new IntegrationOptions()), Is.True);
                Assert.That(IntegrationValidator.IsComplete(IntegrationType.Odoo, "https://contoso.odoo.com", "wilco", true, odoo), Is.True);
                Assert.That(IntegrationValidator.IsComplete(IntegrationType.Odoo, "https://contoso.odoo.com", "wilco", false, odoo), Is.False, "sans clé");
                Assert.That(IntegrationValidator.IsComplete(IntegrationType.Semaphore, "https://semaphore.local", "", true, new IntegrationOptions()), Is.True);
                Assert.That(IntegrationValidator.IsComplete(IntegrationType.Semaphore, "https://semaphore.local", "", false, new IntegrationOptions()), Is.False,
                    "sans jeton");
                Assert.That(IntegrationValidator.IsComplete(IntegrationType.Guacamole, "https://x.local/guacamole", "wilco", true, new IntegrationOptions()), Is.True);
                Assert.That(IntegrationValidator.IsComplete(IntegrationType.Guacamole, "https://x.local/guacamole", "", true, new IntegrationOptions()), Is.False,
                    "sans compte");
                Assert.That(IntegrationValidator.IsComplete(IntegrationType.UptimeKuma, "https://status.local", "", false,
                    new IntegrationOptions { StatusPages = ["clients"] }), Is.True);
                Assert.That(IntegrationValidator.IsComplete(IntegrationType.UptimeKuma, "https://status.local", "", false, new IntegrationOptions()), Is.False,
                    "sans page de statut");
            });
        }

        void Settings_WhenGuacamole_ShouldRequireServiceAccountAndCheckOptionalFields()
        {
            static IntegrationUpsertRequest Guacamole(string user = "wilco", string? password = "mot de passe", string? dataSource = null,
                string? publicUrl = null) => new()
            {
                Enabled = true, Url = "https://outils.example.com/guacamole", Username = user, Secret = password,
                Options = new IntegrationOptions { DataSource = dataSource, PublicUrl = publicUrl }
            };

            Assert.Multiple(() =>
            {
                Assert.That(IntegrationValidator.Settings(IntegrationType.Guacamole, Guacamole(), false, true), Is.Null, "un mot de passe peut contenir des espaces");
                Assert.That(IntegrationValidator.Settings(IntegrationType.Guacamole, Guacamole(dataSource: "mysql-shared"), false, true), Is.Null);
                Assert.That(IntegrationValidator.Settings(IntegrationType.Guacamole, Guacamole(publicUrl: "https://guacamole.example.com/guacamole"), false, true),
                    Is.Null);
                Assert.That(IntegrationValidator.Settings(IntegrationType.Guacamole, Guacamole(user: ""), false, true), Is.Not.Null, "compte obligatoire");
                Assert.That(IntegrationValidator.Settings(IntegrationType.Guacamole, Guacamole(password: null), false, true), Is.Not.Null, "mot de passe obligatoire");
                Assert.That(IntegrationValidator.Settings(IntegrationType.Guacamole, Guacamole(password: "a\u000Ab"), false, true), Is.Not.Null, "sur une ligne");
                Assert.That(IntegrationValidator.Settings(IntegrationType.Guacamole, Guacamole(dataSource: "my sql"), false, true), Is.Not.Null, "source");
                Assert.That(IntegrationValidator.Settings(IntegrationType.Guacamole, Guacamole(publicUrl: "guacamole"), false, true), Is.Not.Null, "adresse publique");
            });
        }

        void Settings_WhenSemaphore_ShouldRequireUrlAndTokenAndAPositiveProject()
        {
            static IntegrationUpsertRequest Semaphore(string url = "https://semaphore.example.com", string? token = "abcdef123456=", int? project = 1) => new()
            {
                Enabled = true, Url = url, Secret = token, Options = new IntegrationOptions { ProjectId = project }
            };

            Assert.Multiple(() =>
            {
                Assert.That(IntegrationValidator.Settings(IntegrationType.Semaphore, Semaphore(), false, true), Is.Null);
                Assert.That(IntegrationValidator.Settings(IntegrationType.Semaphore, Semaphore(project: null), false, true), Is.Null, "projet facultatif");
                Assert.That(IntegrationValidator.Settings(IntegrationType.Semaphore, Semaphore(token: null), true, true), Is.Null, "jeton enregistré conservé");
                Assert.That(IntegrationValidator.Settings(IntegrationType.Semaphore, Semaphore(token: null), false, true), Is.Not.Null, "jeton obligatoire");
                Assert.That(IntegrationValidator.Settings(IntegrationType.Semaphore, Semaphore(token: "a b"), false, true), Is.Not.Null, "jeton sans espace");
                Assert.That(IntegrationValidator.Settings(IntegrationType.Semaphore, Semaphore(project: 0), false, true), Is.Not.Null, "projet positif");
                Assert.That(IntegrationValidator.Settings(IntegrationType.Semaphore, Semaphore(url: "https://semaphore.example.com/api"), false, true), Is.Not.Null);
                Assert.That(IntegrationValidator.Settings(IntegrationType.Semaphore, new IntegrationUpsertRequest(), false, false), Is.Null,
                    "désactivé et vide : enregistrable");
            });
        }

        void Settings_WhenUptimeKuma_ShouldRequireAtLeastOneValidStatusPage()
        {
            static IntegrationUpsertRequest Kuma(string url = "https://status.example.com", params string[] pages) => new()
            {
                Enabled = true, Url = url, Options = new IntegrationOptions { StatusPages = pages }
            };

            Assert.Multiple(() =>
            {
                Assert.That(IntegrationValidator.Settings(IntegrationType.UptimeKuma, Kuma(pages: ["clients", "infra-2"]), false, true), Is.Null);
                Assert.That(IntegrationValidator.Settings(IntegrationType.UptimeKuma, Kuma(pages: [" clients "]), false, true), Is.Null, "espaces retirés");
                Assert.That(IntegrationValidator.Settings(IntegrationType.UptimeKuma, Kuma(), false, true), Is.Not.Null, "au moins une page");
                Assert.That(IntegrationValidator.Settings(IntegrationType.UptimeKuma, Kuma(pages: ["clients metz"]), false, true), Is.Not.Null, "identifiant");
                Assert.That(IntegrationValidator.Settings(IntegrationType.UptimeKuma, Kuma(pages: [.. Enumerable.Range(1, 11).Select(i => $"p{i}")]), false, true),
                    Is.Not.Null, "10 pages au plus");
                Assert.That(IntegrationValidator.Settings(IntegrationType.UptimeKuma, Kuma(url: "https://status.example.com/status/clients", pages: ["clients"]), false,
                    true), Is.Not.Null, "l'adresse d'une page n'est pas l'URL du service");
            });
        }

        void StatusPageList_WhenEntriesAreBlankNullOrRepeated_ShouldKeepEachPageOnce()
        {
            var withNulls = new IntegrationUpsertRequest
            {
                Enabled = true, Url = "https://status.example.com", Options = new IntegrationOptions { StatusPages = ["clients", null!, " clients ", "  "] }
            };
            var withoutList = withNulls with { Options = new IntegrationOptions { StatusPages = null! } };

            Assert.Multiple(() =>
            {
                Assert.That(IntegrationValidator.StatusPageList([" clients ", null, "", "infra", "clients"]), Is.EqualTo(new[] { "clients", "infra" }));
                Assert.That(IntegrationValidator.StatusPageList(null), Is.Empty);
                Assert.That(IntegrationValidator.Settings(IntegrationType.UptimeKuma, withNulls, false, true), Is.Null, "entrées vides ignorées");
                Assert.That(IntegrationValidator.Settings(IntegrationType.UptimeKuma, withoutList, false, true), Is.Not.Null, "liste absente : au moins une page");
            });
        }

        void Settings_WhenOdooFieldsInvalid_ShouldReject()
        {
            Assert.Multiple(() =>
            {
                Assert.That(IntegrationValidator.Settings(IntegrationType.Odoo, Odoo(database: "ma base"), false, true), Is.Not.Null, "base");
                Assert.That(IntegrationValidator.Settings(IntegrationType.Odoo, Odoo(login: ""), false, true), Is.Not.Null, "identifiant");
                Assert.That(IntegrationValidator.Settings(IntegrationType.Odoo, Odoo(key: null), false, true), Is.Not.Null, "clé");
                Assert.That(IntegrationValidator.Settings(IntegrationType.Odoo, Odoo(key: "a b"), false, true), Is.Not.Null, "clé avec espace");
                Assert.That(IntegrationValidator.Settings(IntegrationType.Odoo, Odoo(model: "Helpdesk Ticket"), false, true), Is.Not.Null, "modèle");
                Assert.That(IntegrationValidator.Settings(IntegrationType.Odoo, Odoo(team: 0), false, true), Is.Not.Null, "équipe");
                Assert.That(IntegrationValidator.Settings(IntegrationType.Odoo, Odoo(field: "Partner-Email"), false, true), Is.Not.Null, "champ");
                Assert.That(IntegrationValidator.Settings(IntegrationType.Odoo, Odoo(field: ""), false, true), Is.Null, "champ vide : aucun");
            });
        }

        void ServiceUrl_ShouldAcceptAHttpBaseWithAnOptionalPathOnly()
        {
            var fautes = new List<string>();
            foreach (var (url, valid) in ServiceUrl_ShouldAcceptAHttpBaseWithAnOptionalPathOnlyCases)
            {
                try { Check(url, valid); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({url}, {valid}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(string url, bool valid)
            {
                Assert.That(IntegrationValidator.ServiceUrl(url), Is.EqualTo(valid));
            }
        }

        void SemaphoreVars_ShouldAcceptAJsonObjectOrNothing()
        {
            var fautes = new List<string>();
            foreach (var (json, valid) in SemaphoreVars_ShouldAcceptAJsonObjectOrNothingCases)
            {
                try { Check(json, valid); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({json}, {valid}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(string? json, bool valid)
            {
                Assert.That(IntegrationValidator.SemaphoreVars(json), valid ? Is.Null : Is.Not.Null);
            }
        }

        void Address_WhenOnlyTheUrlIsGiven_ShouldAcceptAValidServiceUrlAndRefuseTheRest()
        {
            static IntegrationUpsertRequest Url(string url) => new() { Url = url };

            Assert.Multiple(() =>
            {
                Assert.That(IntegrationValidator.Address(IntegrationType.Semaphore, Url("https://semaphore.example.com"), false), Is.Null, "jeton pas encore saisi");
                Assert.That(IntegrationValidator.Address(IntegrationType.Guacamole, Url("https://outils.example.com/guacamole"), false), Is.Null);
                Assert.That(IntegrationValidator.Address(IntegrationType.UptimeKuma, Url("https://status.example.com"), false), Is.Null, "page pas encore saisie");
                Assert.That(IntegrationValidator.Address(IntegrationType.Semaphore, Url(""), false), Is.Not.Null, "adresse vide");
                Assert.That(IntegrationValidator.Address(IntegrationType.UptimeKuma, Url("https://status.example.com/status/clients"), false), Is.Not.Null);
                Assert.That(IntegrationValidator.Address(IntegrationType.Smtp, Url("smtp.office365.com"), false), Is.Not.Null, "pas un connecteur");
            });
        }

        void Settings_WhenDisabled_ShouldAcceptIncompleteButCheckFormats()
        {
            var empty = new IntegrationUpsertRequest { Enabled = false };

            Assert.Multiple(() =>
            {
                Assert.That(IntegrationValidator.Settings(IntegrationType.Smtp, empty, false, requireComplete: false), Is.Null);
                Assert.That(IntegrationValidator.Settings(IntegrationType.Odoo, empty, false, requireComplete: false), Is.Null);
                Assert.That(IntegrationValidator.Settings(IntegrationType.Teams, empty, false, requireComplete: false), Is.Null);
                Assert.That(IntegrationValidator.Settings(IntegrationType.Smtp, empty with { Url = "smtp://x" }, false, requireComplete: false), Is.Not.Null);
            });
        }

        void Settings_WhenSmtpUserWithoutPassword_ShouldRequireOneUnlessStored()
        {
            var request = Smtp(user: "wilco@example.com");

            Assert.Multiple(() =>
            {
                Assert.That(IntegrationValidator.Settings(IntegrationType.Smtp, request, hasStoredSecret: false, requireComplete: true), Is.Not.Null);
                Assert.That(IntegrationValidator.Settings(IntegrationType.Smtp, request, hasStoredSecret: true, requireComplete: true), Is.Null);
                Assert.That(IntegrationValidator.Settings(IntegrationType.Smtp, request with { ClearSecret = true }, hasStoredSecret: true, requireComplete: true),
                    Is.Not.Null, "secret retiré : il en faut un nouveau");
            });
        }

        void Settings_WhenRecipientInvalidOrTooMany_ShouldReject()
        {
            var tooMany = Enumerable.Range(0, IntegrationValidator.MaxItRecipients + 1).Select(i => $"it{i}@example.com").ToArray();

            Assert.Multiple(() =>
            {
                Assert.That(IntegrationValidator.Settings(IntegrationType.Smtp, Smtp(recipients: ["it@example.com", "pas-une-adresse"]), false, true), Is.Not.Null);
                Assert.That(IntegrationValidator.Settings(IntegrationType.Smtp, Smtp(recipients: tooMany), false, true), Is.Not.Null);
                Assert.That(IntegrationValidator.Settings(IntegrationType.Smtp, Smtp(recipients: ["it@example.com", "infra@example.com"]), false, true), Is.Null);
            });
        }

        void Settings_WhenTeamsEnabledWithoutWebhook_ShouldRequireOneUnlessStored()
        {
            var request = new IntegrationUpsertRequest { Enabled = true };

            Assert.Multiple(() =>
            {
                Assert.That(IntegrationValidator.Settings(IntegrationType.Teams, request, hasStoredSecret: false, requireComplete: true), Is.Not.Null);
                Assert.That(IntegrationValidator.Settings(IntegrationType.Teams, request, hasStoredSecret: true, requireComplete: true), Is.Null);
            });
        }

        void Managed_ShouldListNotificationChannelsThenConnectors() =>
            Assert.That(IntegrationValidator.Managed, Is.EqualTo(new[]
            {
                IntegrationType.Smtp, IntegrationType.Teams, IntegrationType.Odoo, IntegrationType.Semaphore, IntegrationType.Guacamole, IntegrationType.UptimeKuma,
                IntegrationType.Gatus, IntegrationType.Terrakube
            }));

        void Settings_WhenTeamsWebhook_ShouldAcceptHttpUrlOnly(string url, bool valid) =>
            Assert.That(IntegrationValidator.Settings(IntegrationType.Teams, new IntegrationUpsertRequest { Enabled = true, Secret = url }, false, true),
                valid ? Is.Null : Is.Not.Null);

        void Settings_WhenSmtpHostIsANameOrAnAddress_ShouldAccept(string host) =>
            Assert.That(IntegrationValidator.Settings(IntegrationType.Smtp, Smtp(host), false, true), Is.Null);

        void Settings_WhenSmtpHostHasSchemePortOrSpaces_ShouldReject(string host) =>
            Assert.That(IntegrationValidator.Settings(IntegrationType.Smtp, Smtp(host), false, true), Does.StartWith("Serveur SMTP : un nom d'hôte ou une adresse IP, sans « smtp:/"));

        void Settings_WhenSmtpPasswordWithoutUser_ShouldReject() =>
            Assert.That(IntegrationValidator.Settings(IntegrationType.Smtp, Smtp(password: "secret"), false, true), Does.StartWith("Indiquez l'identifiant SMTP, ou videz le mot de passe (relais"));

        void Settings_WhenSmtpPortOutOfRange_ShouldReject() =>
            Assert.That(IntegrationValidator.Settings(IntegrationType.Smtp, Smtp() with { Port = 70000 }, false, true), Is.EqualTo("Port : de 1 à 65535, ou vide pour le port par défaut."));

        void Settings_WhenOdooComplete_ShouldAccept() =>
            Assert.That(IntegrationValidator.Settings(IntegrationType.Odoo, Odoo(model: "helpdesk.ticket", team: 3), false, true), Is.Null);

        void Settings_WhenOdooUrlPointsToWebClientOrHasQuery_ShouldReject(string url) =>
            Assert.That(IntegrationValidator.Settings(IntegrationType.Odoo, Odoo(url), false, true), Does.StartWith("URL d'Odoo invalide : attendu https://hôte (sans /web, /jsonr"));

        void Settings_WhenOdooBehindAPathPrefix_ShouldAccept() =>
            Assert.That(IntegrationValidator.Settings(IntegrationType.Odoo, Odoo("http://fake-services:8090/odoo"), false, true), Is.Null);

        void SemaphoreTaskLimit_ShouldStayWithinWhatSemaphoreReturns(int limit, bool valid) =>
            Assert.That(IntegrationValidator.SemaphoreTaskLimit(limit), valid ? Is.Null : Is.Not.Null);

        void Email_ShouldAcceptAsciiAddressesWithADomainOnly(string value, bool valid) =>
            Assert.That(IntegrationValidator.Email(value), valid ? Is.Null : Is.Not.Null);

        void DefaultSmtpPort_ShouldFollowTheEncryption(SmtpSecurity security, int port) =>
            Assert.That(IntegrationValidator.DefaultSmtpPort(security), Is.EqualTo(port));
    }

    private static readonly (string url, bool valid)[] ServiceUrl_ShouldAcceptAHttpBaseWithAnOptionalPathOnlyCases =
    [
        ("https://semaphore.example.com", true),
        ("http://fake-services:8090/semaphore", true),
        ("https://outils.example.com/guacamole/", true),
        ("https://semaphore.example.com/api", false),
        ("https://semaphore.example.com/api/projects", false),
        ("https://guacamole.example.com/#/client/MQBjAG15c3Fs", false),
        ("https://semaphore.example.com/?token=abc", false),
        ("https://admin:secret@semaphore.example.com", false),
        ("ftp://semaphore.example.com", false),
        ("semaphore.example.com", false),
        ("", false),
    ];

    private static readonly (string? json, bool valid)[] SemaphoreVars_ShouldAcceptAJsonObjectOrNothingCases =
    [
        (null, true),
        ("", true),
        ("{\"client_code\": \"acme\"}", true),
        ("[1, 2]", false),
        ("{client_code: acme}", false),
        ("\"acme\"", false),
    ];
}
