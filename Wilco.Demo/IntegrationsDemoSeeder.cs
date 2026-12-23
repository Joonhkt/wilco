using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Validation;
using Microsoft.Extensions.Options;
using Wilco.Api.Auth;
using Wilco.Api.Configuration;
using Wilco.Api.Data;

using Wilco.Api.Services;

namespace Wilco.Demo;

/// <summary>
///     Demo (demo/appsettings.Demo.json): configures mail, Teams, Odoo, Semaphore, Guacamole and Uptime Kuma towards the fake
///     services if their variables are set. A type already configured (in the application or at a previous startup) is never
///     overwritten; invalid values are ignored with a warning. Inactive in production (empty variables). On a new demo,
///     each configured type gets a successful test and the notification log a month of sends.
/// </summary>
internal sealed class IntegrationsDemoSeeder(
    IIntegrationStore store,
    INotificationLog journal,
    IOptions<DemoIntegrationOptions> options,
    IOptions<AuthenticationModeOptions> authentication,
    TimeProvider time,
    ILogger<IntegrationsDemoSeeder> logger) : IHostedService
{
    /// <summary>Author of the settings of the old demos.</summary>
    private const string LegacyAuthor = "demo";

    /// <summary>Age of the settings of a new demo, in days (demo installation); the successful test follows a day later.</summary>
    private const int SetUpDaysAgo = 8;

    /// <summary>Types configured by this startup (new demo): they get a successful test.</summary>
    private readonly List<IntegrationType> _Seeded = [];

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        // Demo written in French whatever the server language, like DemoSeeder.
        using var french = new Entities.Localization.LanguageScope(Entities.Localization.Languages.French);
        await SeedSettingsAsync(cancellationToken);
        await SeedLastTestsAsync(cancellationToken);
        await SeedJournalAsync(cancellationToken);
    }

    private async Task SeedSettingsAsync(CancellationToken cancellationToken)
    {
        var demo = options.Value;
        if (Filled(demo.SmtpHost, demo.SmtpFrom))
        {
            await SeedAsync(IntegrationType.Smtp, new IntegrationUpsertRequest
            {
                Enabled = true,
                Url = demo.SmtpHost.Trim(),
                Port = int.TryParse(demo.SmtpPort, NumberStyles.None, CultureInfo.InvariantCulture, out var port) ? port : null,
                Options = new IntegrationOptions
                {
                    FromAddress = demo.SmtpFrom.Trim(),
                    // Empty: the application name, which follows a renaming (Settings › Interface).
                    FromName = null,
                    Security = SmtpSecurity.None,
                    ItRecipients = demo.ItRecipients.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                }
            }, cancellationToken);
        }

        if (Filled(demo.TeamsWebhook))
            await SeedAsync(IntegrationType.Teams, new IntegrationUpsertRequest { Enabled = true, Secret = demo.TeamsWebhook.Trim() }, cancellationToken);

        if (Filled(demo.OdooUrl, demo.OdooDatabase, demo.OdooLogin, demo.OdooKey))
        {
            await SeedAsync(IntegrationType.Odoo, new IntegrationUpsertRequest
            {
                Enabled = true,
                Url = demo.OdooUrl.Trim(),
                Username = demo.OdooLogin.Trim(),
                Secret = demo.OdooKey.Trim(),
                Options = new IntegrationOptions
                {
                    Database = demo.OdooDatabase.Trim(),
                    Model = IntegrationValidator.DefaultOdooModel,
                    TeamId = 1,
                    RequesterEmailField = IntegrationValidator.DefaultRequesterEmailField
                }
            }, cancellationToken);
        }

        if (Filled(demo.SemaphoreUrl, demo.SemaphoreToken))
        {
            await SeedAsync(IntegrationType.Semaphore, new IntegrationUpsertRequest
            {
                Enabled = true,
                Url = demo.SemaphoreUrl.Trim(),
                Secret = demo.SemaphoreToken.Trim(),
                Options = new IntegrationOptions
                {
                    ProjectId = int.TryParse(demo.SemaphoreProjectId, NumberStyles.None, CultureInfo.InvariantCulture, out var project) ? project : null,
                    PublicUrl = Filled(demo.SemaphorePublicUrl) ? demo.SemaphorePublicUrl.Trim() : null
                }
            }, cancellationToken);
        }

        if (Filled(demo.GuacamoleUrl, demo.GuacamoleUser, demo.GuacamolePassword))
        {
            await SeedAsync(IntegrationType.Guacamole, new IntegrationUpsertRequest
            {
                Enabled = true,
                Url = demo.GuacamoleUrl.Trim(),
                Username = demo.GuacamoleUser.Trim(),
                Secret = demo.GuacamolePassword,
                Options = new IntegrationOptions { PublicUrl = Filled(demo.GuacamolePublicUrl) ? demo.GuacamolePublicUrl.Trim() : null }
            }, cancellationToken);
        }

        if (Filled(demo.UptimeKumaUrl, demo.UptimeKumaSlugs))
        {
            await SeedAsync(IntegrationType.UptimeKuma, new IntegrationUpsertRequest
            {
                Enabled = true,
                Url = demo.UptimeKumaUrl.Trim(),
                Options = new IntegrationOptions
                {
                    StatusPages = demo.UptimeKumaSlugs.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
                    PublicUrl = Filled(demo.UptimeKumaPublicUrl) ? demo.UptimeKumaPublicUrl.Trim() : null
                }
            }, cancellationToken);
        }

        if (Filled(demo.GatusUrl))
            await SeedAsync(IntegrationType.Gatus, new IntegrationUpsertRequest { Enabled = true, Url = demo.GatusUrl.Trim() }, cancellationToken);
        if (Filled(demo.TerrakubeUrl, demo.TerrakubeToken))
            await SeedAsync(IntegrationType.Terrakube, new IntegrationUpsertRequest { Enabled = true, Url = demo.TerrakubeUrl.Trim(), Secret = demo.TerrakubeToken.Trim() },
                cancellationToken);

        await FillPublicUrlAsync(IntegrationType.Semaphore, demo.SemaphorePublicUrl, cancellationToken);
        await FillPublicUrlAsync(IntegrationType.Guacamole, demo.GuacamolePublicUrl, cancellationToken);
        await FillPublicUrlAsync(IntegrationType.UptimeKuma, demo.UptimeKumaPublicUrl, cancellationToken);
    }

    /// <summary>
    ///     Demo already configured before the browser address: completes it, only if the connector still comes from the demo (never
    ///     touched up in the application) and has none.
    /// </summary>
    private async Task FillPublicUrlAsync(IntegrationType type, string publicUrl, CancellationToken ct)
    {
        if (!Filled(publicUrl) || !await store.ExistsAsync(type, ct))
            return;
        var current = await store.GetAsync(type, ct);
        if (current.UpdatedBy is not (LegacyAuthor or DemoDatacenterOptions.ItAdminLogin) || !string.IsNullOrWhiteSpace(current.Options.PublicUrl))
            return;
        await store.SaveAsync(current with { Options = current.Options with { PublicUrl = publicUrl.Trim().TrimEnd('/') } }, ct);
        logger.LogWarning("Intégration de démonstration {Type} : adresse pour le navigateur réglée ({Url})", type, publicUrl.Trim());
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    private async Task SeedAsync(IntegrationType type, IntegrationUpsertRequest request, CancellationToken ct)
    {
        if (await store.ExistsAsync(type, ct))
            return;
        if (IntegrationValidator.Settings(type, request, hasStoredSecret: false, requireComplete: true) is { } error)
        {
            logger.LogWarning("Intégration de démonstration {Type} ignorée : {Error}", type, error);
            return;
        }

        // Configured by Bruno, of the IT team, when the demo was installed (a week before its first test).
        var settings = IntegrationService.Normalize(type, request, IntegrationSettings.Default(type)) with
        {
            UpdatedAt = time.GetUtcNow().AddDays(-SetUpDaysAgo), UpdatedBy = DemoDatacenterOptions.ItAdminLogin
        };
        await store.SaveAsync(settings, ct);
        _Seeded.Add(type);
        logger.LogWarning("Intégration de démonstration enregistrée : {Type} ({Url})", type, settings.Url);
    }

    /// <summary>New demo: each type just configured has a successful test, the day after its configuration (as at installation).</summary>
    private async Task SeedLastTestsAsync(CancellationToken ct)
    {
        var now = time.GetUtcNow();
        foreach (var type in _Seeded)
            await store.SetLastTestAsync(type, now.AddDays(1 - SetUpDaysAgo).AddMinutes(-11 * (int)type), true, TestMessage(type, options.Value), ct);
    }

    /// <summary>Message of a successful test, the one the real test of the type would give.</summary>
    internal static string TestMessage(IntegrationType type, DemoIntegrationOptions demo) => type switch
    {
        IntegrationType.Smtp => string.Format(CultureInfo.CurrentCulture, Messages.Integration_Test_MailSent, demo.ItRecipients.Trim()),
        IntegrationType.Teams => Messages.Integration_Test_TeamsSent,
        IntegrationType.Odoo => string.Format(CultureInfo.CurrentCulture, Messages.Integration_Test_OdooOk, "17.0", demo.OdooDatabase.Trim(),
            IntegrationValidator.DefaultOdooModel),
        IntegrationType.Semaphore => string.Format(CultureInfo.CurrentCulture, Messages.Connector_Test_Reachable, "Semaphore"),
        IntegrationType.Guacamole => string.Format(CultureInfo.CurrentCulture, Messages.Connector_Test_Reachable, "Guacamole"),
        IntegrationType.UptimeKuma => string.Format(CultureInfo.CurrentCulture, Messages.Connector_Test_Reachable, "Uptime Kuma"),
        IntegrationType.Gatus => string.Format(CultureInfo.CurrentCulture, Messages.Connector_Test_Reachable, "Gatus"),
        IntegrationType.Terrakube => string.Format(CultureInfo.CurrentCulture, Messages.Connector_Test_Reachable, "Terrakube"),
        _ => ""
    };

    /// <summary>
    ///     New demo (empty log, mail, Teams and Odoo configured): a month of sends, written before those of the other startups so that
    ///     the log stays in order.
    /// </summary>
    private async Task SeedJournalAsync(CancellationToken ct)
    {
        var demo = options.Value;
        if (!Filled(demo.SmtpHost, demo.ItRecipients, demo.TeamsWebhook, demo.OdooUrl)
            || (await journal.QueryAsync(new NotificationQuery { PageSize = 1 }, ct)).Items.Count > 0)
            return;

        var history = NotificationHistory(time.GetUtcNow(), demo.ItRecipients.Trim(), Wilco.Api.Integrations.TeamsNotifier.Host(demo.TeamsWebhook.Trim()),
            demo.OdooUrl.Trim().TrimEnd('/'), authentication.Value.DevUser);
        foreach (var entry in history)
            await journal.AddAsync(entry);
        logger.LogWarning("Journal des notifications de démonstration : {Count} envois sur un mois", history.Count);
    }

    /// <summary>
    ///     A month of demo sends, from oldest to newest: health alerts (mail to administrators and Teams, including a message refused by Teams
    ///     then sent again), lab reminders and extension requests (mail and Odoo ticket), administrator decisions, expected manual actions.
    /// </summary>
    /// <param name="now">Instant of the new demo: all sends precede it.</param>
    /// <param name="it">Mail recipients (Integrations:Demo:ItRecipients).</param>
    /// <param name="teams">Host of the Teams webhook.</param>
    /// <param name="odoo">Odoo address.</param>
    /// <param name="presenter">Identifier of the Dev mode user.</param>
    internal static IReadOnlyList<NotificationDto> NotificationHistory(DateTimeOffset now, string it, string teams, string odoo, string presenter)
    {
        var today = new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero);
        const string Auto = IntegrationOverview.SystemAuthor;
        const string Health = "/health";
        const string Labo = "/lab";
        const string Requests = "/lab/requests";
        const string Clients = "/clients";
        var lines = new (int Day, int Hour, int Minute, NotificationChannel Channel, string To, string Subject, string Body, string Author, string Link,
            string? Ticket, string? Error)[]
            {
                (29, 8, 12, NotificationChannel.Teams, teams, Critical(1), "Nœud pve-node-02 : RAM à 92 %.", Auto, Health, null, null),
                (29, 8, 12, NotificationChannel.Email, it, Critical(1), "Nœud pve-node-02 : RAM à 92 %.", Auto, Health, null, null),
                (27, 9, 30, NotificationChannel.Email, Mail("julie.martin"), Expires("build-2025", 24), "Prolongez-le depuis le labo si besoin.", Auto, Labo,
                    null, null),
                (26, 14, 5, NotificationChannel.Email, it, Request("recette-2026", "Thomas Leroy"), "Recette client en cours, deux semaines de plus.",
                    "thomas.leroy", Requests, null, null),
                (26, 14, 5, NotificationChannel.Odoo, odoo, Request("recette-2026", "Thomas Leroy"), "Recette client en cours, deux semaines de plus.",
                    "thomas.leroy", Requests, "1017", null),
                (25, 10, 0, NotificationChannel.Email, Mail("thomas.leroy"), Granted("recette-2026"), "Prolongation de 30 jours.", presenter, Labo, null, null),
                (24, 8, 3, NotificationChannel.Teams, teams, Critical(1), "Sauvegarde nocturne : 2 VM en échec sur Metz.", Auto, Health, null, null),
                (22, 8, 2, NotificationChannel.Teams, teams, Critical(2), "Ceph : 1 OSD sorti sur Paris DC1. Stockage ceph-vm à 87 %.", Auto, Health, null,
                    null),
                (22, 8, 2, NotificationChannel.Email, it, Critical(2), "Ceph : 1 OSD sorti sur Paris DC1. Stockage ceph-vm à 87 %.", Auto, Health, null, null),
                (20, 16, 40, NotificationChannel.Email, Mail("karim.benali"), Manual("vérifier la base de Citadelle Assurances"),
                    "La relance de MariaDB attend votre accord.", Auto, Clients, null, null),
                (19, 11, 20, NotificationChannel.Email, it, Request("poste-support", "Karim Benali"), "Formation d'un nouvel arrivant.", "karim.benali",
                    Requests, null, null),
                (19, 11, 20, NotificationChannel.Odoo, odoo, Request("poste-support", "Karim Benali"), "Formation d'un nouvel arrivant.", "karim.benali",
                    Requests, "1018", null),
                (18, 9, 0, NotificationChannel.Email, Mail("karim.benali"), Refused("poste-support"), "Un poste support neuf est disponible.", DemoDatacenterOptions.ItAdminLogin,
                    Labo, null, null),
                (16, 8, 5, NotificationChannel.Teams, teams, Critical(1), "MAJ Proxmox disponible sur Metz (3 nœuds).", Auto, Health, null, null),
                (15, 13, 30, NotificationChannel.Email, Mail("sophie.laurent"), Expires("demo-acme", 12), "Prolongez-le depuis le labo si besoin.", Auto, Labo,
                    null, null),
                (13, 7, 58, NotificationChannel.Email, it, Critical(3), "Nœud metz-pve-03 injoignable. 2 VM sans HA.", Auto, Health, null, null),
                (13, 7, 58, NotificationChannel.Teams, teams, Critical(3), "Nœud metz-pve-03 injoignable. 2 VM sans HA.", Auto, Health, null,
                    "Teams a refusé le message (HTTP 429 : trop de requêtes)."),
                (13, 8, 3, NotificationChannel.Teams, teams, Critical(3), "Nœud metz-pve-03 injoignable. 2 VM sans HA.", Auto, Health, null, null),
                (11, 10, 10, NotificationChannel.Email, Mail("julie.martin"), Deleted("ancien-build"), "Exportez ce qui doit être gardé.", Auto, Labo, null,
                    null),
                (10, 15, 25, NotificationChannel.Email, it, Request("maquette-sso", "Julie Martin"), "Démo SSO chez Boréal la semaine prochaine.",
                    "julie.martin", Requests, null, null),
                (10, 15, 25, NotificationChannel.Odoo, odoo, Request("maquette-sso", "Julie Martin"), "Démo SSO chez Boréal la semaine prochaine.",
                    "julie.martin", Requests, "1019", null),
                (9, 9, 15, NotificationChannel.Email, Mail("julie.martin"), Granted("maquette-sso"), "Prolongation de 30 jours.", presenter, Labo, null, null),
                (7, 8, 1, NotificationChannel.Teams, teams, Critical(1), "Nœud pve-node-02 : RAM à 91 %.", Auto, Health, null, null),
                (6, 14, 50, NotificationChannel.Email, Mail("marc.dupuis"), Manual("redémarrer delta-app-01"), "La MAJ de Delta Santé attend un redémarrage.",
                    Auto, Clients, null, null),
                (5, 8, 4, NotificationChannel.Teams, teams, Critical(2), "Sauvegarde nocturne : 1 VM en échec. Certificat de Lyon Lab à renouveler.", Auto,
                    Health, null, null),
                (5, 8, 4, NotificationChannel.Email, it, Critical(2), "Sauvegarde nocturne : 1 VM en échec. Certificat de Lyon Lab à renouveler.", Auto,
                    Health, null, null),
                (4, 11, 35, NotificationChannel.Email, it, Request("poc-entra", "Sophie Laurent"), "Atelier Entra ID avec ACME jeudi.", "sophie.laurent",
                    Requests, null, null),
                (4, 11, 35, NotificationChannel.Odoo, odoo, Request("poc-entra", "Sophie Laurent"), "Atelier Entra ID avec ACME jeudi.", "sophie.laurent",
                    Requests, "1020", null),
                (3, 9, 20, NotificationChannel.Email, Mail("sophie.laurent"), Granted("poc-entra"), "Prolongation de 30 jours.", DemoDatacenterOptions.ItAdminLogin, Labo, null,
                    null),
                (2, 8, 6, NotificationChannel.Teams, teams, Critical(1), "Stockage ceph-vm à 88 % sur Paris DC1.", Auto, Health, null, null),
                (1, 13, 10, NotificationChannel.Email, Mail("thomas.leroy"), Expires("recette-2026", -4), "Prolongez-le depuis le labo si besoin.", Auto, Labo,
                    null, null)
            };

        return
        [
            .. lines.Select(l => new NotificationDto
            {
                CreatedAt = today.AddDays(-l.Day).AddHours(l.Hour).AddMinutes(l.Minute),
                Channel = l.Channel,
                Recipient = l.To,
                Subject = l.Subject,
                Body = l.Body,
                Status = l.Error is null ? NotificationStatus.Sent : NotificationStatus.Failed,
                Error = l.Error,
                Reference = l.Ticket,
                Link = l.Link,
                AuthorId = l.Author == Auto ? Auto : l.Author == presenter ? DevAuthenticationHandler.PrincipalId(presenter) : RightsService.UserPrincipalPrefix + l.Author,
                AuthorName = l.Author,
                DurationMs = l.Channel == NotificationChannel.Odoo ? 840 : 310
            }).Where(n => n.CreatedAt < now)
        ];

        static string Critical(int count) => string.Format(CultureInfo.CurrentCulture, Messages.Sante_Notify_Subject, count);
        static string Request(string name, string who) => string.Format(CultureInfo.CurrentCulture, Messages.Labo_Mail_Request_Subject, name, who);
        static string Granted(string name) => string.Format(CultureInfo.CurrentCulture, Messages.Labo_Mail_Granted_Subject, name);
        static string Refused(string name) => string.Format(CultureInfo.CurrentCulture, Messages.Labo_Mail_Refused_Subject, name);
        static string Deleted(string name) => string.Format(CultureInfo.CurrentCulture, Messages.Labo_Mail_BeforeDeletion_Subject, name);
        static string Manual(string step) => string.Format(CultureInfo.CurrentCulture, Messages.SousTaches_Notify_ManualSubject, step);
        static string Mail(string login) => DemoPeople.Email(login);
        string Expires(string name, int daysAgo) =>
            string.Format(CultureInfo.CurrentCulture, Messages.Labo_Mail_BeforeExpiry_Subject, name, today.AddDays(-daysAgo).UtcDateTime);
    }

    private static bool Filled(params string[] values) => values.All(v => !string.IsNullOrWhiteSpace(v));
}
