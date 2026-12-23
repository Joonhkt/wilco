using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Entities.Validation;
using Wilco.Api.Auth;
using Wilco.Api.Connectors;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Integrations;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>
///     Integrations page: settings of email, Teams, Odoo and the connectors of the Clients area (Semaphore, Guacamole,
///     Uptime Kuma), without ever returning a secret; tests; notification log.
/// </summary>
public interface IIntegrationService
{
    /// <summary>Settings of the managed types, in page order.</summary>
    Task<IReadOnlyList<IntegrationDto>> GetAllAsync(CancellationToken ct);

    /// <summary>Saves the settings of a type. Empty secret = kept; connection change = last test cleared; audited without the secret.</summary>
    Task<IntegrationDto> SaveAsync(IntegrationType type, IntegrationUpsertRequest request, AppUser user, CancellationToken ct);

    /// <summary>
    ///     Tests the form values (empty secret: the saved one): test email, test Teams message, Odoo connection (and
    ///     test ticket on request), or reading a connector (Semaphore projects, Guacamole connections, Uptime Kuma monitors). The
    ///     result becomes the "last test" if it is about the saved settings (an address alone, never). Audited.
    /// </summary>
    Task<IntegrationTestResult> TestAsync(IntegrationType type, IntegrationTestRequest request, AppUser user, CancellationToken ct);

    Task<NotificationPage> GetNotificationsAsync(NotificationQuery query, CancellationToken ct);

    /// <summary>Summary of the notification log over the last days (setting "notifications.resume.jours"), by channel and by outcome.</summary>
    Task<NotificationSummaryDto> GetNotificationSummaryAsync(CancellationToken ct);
}

internal sealed class IntegrationService(
    IIntegrationStore store,
    INotificationLog journal,
    NotificationDispatcher dispatcher,
    IOdooTicketService odoo,
    IEnumerable<IConnectorProbe> probes,
    ConnectorReadinessService readiness,
    IAuditService audit,
    ISettingsService settings,
    ITestMailboxProbe mailbox,
    Wilco.Api.Services.PublicAddress.IPublicAddress publicAddress,
    TimeProvider time) : IIntegrationService
{
    /// <summary>Link of the test messages: the Integrations page.</summary>
    private const string TestPage = "/integrations";

    /// <summary>
    ///     Last test of settings not yet saved (wizard: test, then "Save and enable"): it becomes the
    ///     "last test" if the connection saved afterwards is the one tested.
    /// </summary>
    private readonly ConcurrentDictionary<IntegrationType, IntegrationSettings> _DraftTests = new();

    public async Task<IReadOnlyList<IntegrationDto>> GetAllAsync(CancellationToken ct)
    {
        var all = await store.GetManyAsync(IntegrationValidator.Managed, ct);
        var shown = new List<IntegrationDto>();
        foreach (var type in IntegrationValidator.Managed)
            shown.Add(await ShownAsync(ToDto(all[type]), ct));
        return shown;
    }

    public async Task<IntegrationDto> SaveAsync(IntegrationType type, IntegrationUpsertRequest request, AppUser user, CancellationToken ct)
    {
        var stopwatch = Stopwatch.StartNew();
        EnsureManaged(type);
        var existing = await store.GetAsync(type, ct);
        if ((IntegrationValidator.Settings(type, request, existing.HasSecret, requireComplete: request.Enabled)
             ?? IntegrationValidator.SecretDestination(type, request, ToDto(existing)) ?? ForbiddenAddress(request)) is { } error)
            throw ApiException.Validation(error);

        var updated = Normalize(type, request, existing) with { UpdatedAt = time.GetUtcNow(), UpdatedBy = user.Email };
        // The last test only counts for the connection tested: the saved one, or the draft tested just before (wizard).
        var tested = updated.SameConnection(existing) ? existing
            : _DraftTests.TryGetValue(type, out var draft) && updated.SameConnection(draft) ? draft
            : null;
        updated = updated with { LastTestAt = tested?.LastTestAt, LastTestSuccess = tested?.LastTestSuccess, LastTestMessage = tested?.LastTestMessage };
        await store.SaveAsync(updated, ct);

        await audit.LogAsync(user, AuditActions.IntegrationSettings, AuditEntityTypes.Integration, type.ToString(),
            new AuditContext { EntityName = Label(type), Duration = stopwatch.Elapsed, Details = Changes(existing, updated) });
        return await ShownAsync(ToDto(updated), ct);
    }

    /// <summary>
    ///     http(s) address of an integration pointing to the loopback, "localhost" or the metadata: refused like a webhook, unless
    ///     the host is allowed (Settings › Vulnerabilities); the call re-checks (<see cref="ConnectorHttp.IsForbiddenTarget" />).
    /// </summary>
    private string? ForbiddenAddress(IntegrationUpsertRequest request) =>
        Uri.TryCreate(request.Url.Trim(), UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
        && ConnectorHttp.IsForbiddenTarget(uri.Host, settings.GetText(FaillesSettings.InternalHosts))
            ? Messages.Validation_Webhook_Forbidden
            : null;

    public async Task<IntegrationTestResult> TestAsync(IntegrationType type, IntegrationTestRequest request, AppUser user, CancellationToken ct)
    {
        var stopwatch = Stopwatch.StartNew();
        EnsureManaged(type);
        var stored = await store.GetAsync(type, ct);
        var error = request.AddressOnly
            ? IntegrationValidator.Address(type, request.Settings, stored.HasSecret)
            : IntegrationValidator.Settings(type, request.Settings, stored.HasSecret, requireComplete: true)
              // A test sends the saved secret: never to another address or another account (the "Address" step does not send it).
              ?? IntegrationValidator.SecretDestination(type, request.Settings, ToDto(stored));
        error ??= ForbiddenAddress(request.Settings);
        if (error is not null)
            throw ApiException.Validation(error);

        var tested = Normalize(type, request.Settings, stored) with { Enabled = true };
        var result = type switch
        {
            IntegrationType.Smtp => await TestMailAsync(tested, request.To, user, ct),
            IntegrationType.Teams => await TestTeamsAsync(tested, user, ct),
            IntegrationType.Odoo => await TestOdooAsync(tested, request.CreateTicket, user, ct),
            _ => await ProbeAsync(tested, request.AddressOnly, ct)
        };

        // An address alone is not a test of the settings: the "last test" remains the previous one.
        if (!request.AddressOnly && stored.UpdatedAt is not null && tested.SameConnection(stored))
            await store.SetLastTestAsync(type, time.GetUtcNow(), result.Success, result.Message, ct);
        else if (!request.AddressOnly)
            _DraftTests[type] = tested with { LastTestAt = time.GetUtcNow(), LastTestSuccess = result.Success, LastTestMessage = result.Message };
        await audit.LogAsync(user, AuditActions.IntegrationTest, AuditEntityTypes.Integration, type.ToString(),
            new AuditContext { EntityName = Label(type), Success = result.Success, Duration = stopwatch.Elapsed, Details = result.Message });
        return result;
    }

    public Task<NotificationPage> GetNotificationsAsync(NotificationQuery query, CancellationToken ct) =>
        // Same rule as the interface: period in order, filters of reasonable size.
        HistoryValidator.Notifications(query) is { } error
            ? throw ApiException.Validation(error)
            : journal.QueryAsync(query with { PageSize = Math.Clamp(query.PageSize, 1, 500) }, ct);

    public async Task<NotificationSummaryDto> GetNotificationSummaryAsync(CancellationToken ct)
    {
        var days = (int)Math.Max(1, settings.GetInteger(NotificationsSettings.SummaryDays));
        var from = NotificationSummary.Start(time.GetUtcNow(), days);
        return NotificationSummary.Build(days, from, await journal.CountAsync(from, ct));
    }

    /// <summary>Public address of the application not set: no link in emails, cards and tickets (never a made-up address).</summary>
    private bool PublicUrlMissing => string.IsNullOrWhiteSpace(publicAddress.Url);

    /// <summary>Settings seen by the front end: the notification channel says whether its messages go out without a link.</summary>
    private async Task<IntegrationDto> ShownAsync(IntegrationDto dto, CancellationToken ct)
    {
        if (dto.Type is not (IntegrationType.Smtp or IntegrationType.Teams or IntegrationType.Odoo))
            return dto;
        dto = dto with { PublicUrlMissing = PublicUrlMissing };
        // Email going to a test mailbox: the tile says so and opens the mailbox (the saved server, even disabled).
        return dto.Type == IntegrationType.Smtp && await mailbox.DetectAsync(dto.Url, ct) is { } box
            ? dto with { TestMailbox = box.Name, TestMailboxUrl = box.Url }
            : dto;
    }

    private async Task<IntegrationTestResult> TestMailAsync(IntegrationSettings smtp, string? to, AppUser user, CancellationToken ct)
    {
        var recipient = string.IsNullOrWhiteSpace(to) ? user.Email : to.Trim();
        if (IntegrationValidator.Email(recipient) is not null)
            throw ApiException.Validation(Messages.Validation_Integration_TestRecipient);

        var body = F(Messages.Integration_Test_MailBody, $"{smtp.Url}:{smtp.SmtpPort}", user.Email);
        // The test email itself says it has no link, so that it shows when reading it.
        if (PublicUrlMissing)
            body += "\n\n" + Messages.Integration_Test_MailNoLink;
        var outcome = await dispatcher.MailAsync(smtp, [recipient], Messages.Integration_Test_MailSubject, body, [], null, TestLink(IntegrationType.Smtp), user);
        // Test mailbox: the message never left, the sentence says so and the link opens the mailbox ("received nothing").
        var box = await mailbox.DetectAsync(smtp.Url, ct);
        var sent = F(box is null ? Messages.Integration_Test_MailSent : Messages.Integration_Test_MailSentToTestMailbox, recipient, box?.Name);
        var result = Outcome(outcome, PublicUrlMissing ? sent + " " + Messages.Integration_Test_NoLinkShort : sent);
        return result.Success && box is not null ? result with { MailboxUrl = box.Url } : result;
    }

    private async Task<IntegrationTestResult> TestTeamsAsync(IntegrationSettings teams, AppUser user, CancellationToken ct)
    {
        // The send itself takes no token (dispatcher): a request already abandoned sends nothing.
        ct.ThrowIfCancellationRequested();
        var text = F(Messages.Integration_Test_TeamsBody, user.Email);
        var outcome = await dispatcher.TeamsAsync(teams, Messages.Integration_Test_TeamsTitle, text, [], [], TestLink(IntegrationType.Teams), user);
        return Outcome(outcome, Messages.Integration_Test_TeamsSent);
    }

    private async Task<IntegrationTestResult> TestOdooAsync(IntegrationSettings settings, bool createTicket, AppUser user, CancellationToken ct)
    {
        OdooCheck check;
        using (var cts = new CancellationTokenSource(dispatcher.Timeout, time))
        {
            // Page left: the Odoo reading stops with the request, not at the end of the timeout.
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cts.Token, ct);
            try
            {
                check = await odoo.CheckAsync(settings, linked.Token);
            }
            catch (Exception ex) when (cts.IsCancellationRequested)
            {
                return new IntegrationTestResult
                {
                    Success = false,
                    Message = F(Messages.Error_Integration_Timeout, (int)dispatcher.Timeout.TotalSeconds),
                    TechnicalDetails = ex.Message
                };
            }
            catch (IntegrationException ex)
            {
                return new IntegrationTestResult { Success = false, Message = ex.Message, TechnicalDetails = ex.TechnicalDetails };
            }
        }

        var model = settings.Options.Model ?? IntegrationValidator.DefaultOdooModel;
        if (!createTicket)
        {
            return new IntegrationTestResult
            {
                Success = true,
                Message = F(Messages.Integration_Test_OdooOk, check.Version, settings.Options.Database, model)
            };
        }

        // Request abandoned during the reading: no test ticket created for nobody.
        ct.ThrowIfCancellationRequested();
        var body = F(Messages.Integration_Test_TicketBody, user.Email);
        var requester = IntegrationValidator.Email(user.Email) is null ? user.Email : null;
        var outcome = await dispatcher.TicketAsync(settings, Messages.Integration_Test_TicketSubject, body, [], requester, TestLink(IntegrationType.Odoo), user);
        return outcome.Ticket is { } ticket
            ? new IntegrationTestResult
            {
                Success = true,
                Message = F(Messages.Integration_Test_TicketCreated, check.Version, ticket.Id),
                Reference = ticket.Id.ToString(CultureInfo.InvariantCulture),
                ReferenceUrl = ticket.Url
            }
            : Outcome(outcome, "");
    }

    /// <summary>
    ///     Reading a connector with the form settings, and what its wizard gets from it (or only: does the service answer at
    ///     the address?): a failure (unreachable, refusal, timeout) becomes a result, not an error.
    /// </summary>
    private async Task<IntegrationTestResult> ProbeAsync(IntegrationSettings tested, bool addressOnly, CancellationToken ct)
    {
        var probe = probes.FirstOrDefault(p => p.Type == tested.Type) ?? throw ApiException.Validation(Messages.Validation_Integration_Unsupported);
        try
        {
            if (addressOnly)
                return await probe.ReachAsync(tested, ct);
            var (result, read) = await probe.ProbeAsync(tested, ct);
            return read is null ? result : result with { Readiness = await readiness.BuildAsync(tested.Type, read, ct) };
        }
        catch (ApiException ex)
        {
            return new IntegrationTestResult { Success = false, Message = ex.Message, TechnicalDetails = ex.TechnicalDetails };
        }
    }

    private static IntegrationTestResult Outcome(DispatchOutcome outcome, string successMessage) =>
        outcome.Result.Status == NotificationStatus.Sent
            ? new IntegrationTestResult { Success = true, Message = successMessage }
            : new IntegrationTestResult { Success = false, Message = outcome.Result.Error ?? "", TechnicalDetails = outcome.TechnicalDetails };

    private static NotificationLink TestLink(IntegrationType type) => new(AuditEntityTypes.Integration, type.ToString(), TestPage);

    private static void EnsureManaged(IntegrationType type)
    {
        if (!IntegrationValidator.IsManaged(type))
            throw ApiException.Validation(Messages.Validation_Integration_Unsupported);
    }

    /// <summary>Own settings (spaces removed, default values); empty secret = the saved one, unless removal is requested.</summary>
    internal static IntegrationSettings Normalize(IntegrationType type, IntegrationUpsertRequest request, IntegrationSettings existing)
    {
        var options = request.Options;
        // A password keeps its spaces (SMTP, Guacamole); a key, a token or a URL does not.
        var secret = !string.IsNullOrWhiteSpace(request.Secret)
            ? type is IntegrationType.Smtp or IntegrationType.Guacamole ? request.Secret : request.Secret.Trim()
            : request.ClearSecret
                ? null
                : existing.Secret;
        return type switch
        {
            IntegrationType.Smtp => new IntegrationSettings
            {
                Type = type,
                Enabled = request.Enabled,
                Url = request.Url.Trim(),
                Port = request.Port,
                Username = request.Username.Trim(),
                // Without a username, no authentication: an old password is no longer of any use.
                Secret = request.Username.Trim().Length == 0 ? null : secret,
                Options = new IntegrationOptions
                {
                    FromAddress = TextRules.NullIfBlank(options.FromAddress),
                    FromName = TextRules.NullIfBlank(options.FromName),
                    Security = options.Security,
                    ItRecipients = options.ItRecipients.Select(r => r.Trim()).Where(r => r.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList()
                }
            },
            IntegrationType.Teams => new IntegrationSettings
            {
                Type = type, Enabled = request.Enabled, Secret = secret, Url = secret is null ? "" : TeamsNotifier.Host(secret)
            },
            IntegrationType.Odoo => new IntegrationSettings
            {
                Type = type,
                Enabled = request.Enabled,
                Url = request.Url.Trim().TrimEnd('/'),
                Username = request.Username.Trim(),
                Secret = secret,
                Options = new IntegrationOptions
                {
                    Database = TextRules.NullIfBlank(options.Database),
                    Model = TextRules.NullIfBlank(options.Model) ?? IntegrationValidator.DefaultOdooModel,
                    TeamId = options.TeamId,
                    RequesterEmailField = TextRules.NullIfBlank(options.RequesterEmailField)
                }
            },
            IntegrationType.Semaphore => new IntegrationSettings
            {
                Type = type,
                Enabled = request.Enabled,
                Url = ServiceUrl(request.Url),
                Secret = secret,
                Options = new IntegrationOptions
                {
                    ProjectId = options.ProjectId, PublicUrl = string.IsNullOrWhiteSpace(options.PublicUrl) ? null : ServiceUrl(options.PublicUrl),
                    SkipTlsVerification = options.SkipTlsVerification
                }
            },
            IntegrationType.Guacamole => new IntegrationSettings
            {
                Type = type,
                Enabled = request.Enabled,
                Url = ServiceUrl(request.Url),
                Username = request.Username.Trim(),
                Secret = secret,
                Options = new IntegrationOptions
                {
                    DataSource = TextRules.NullIfBlank(options.DataSource),
                    PublicUrl = string.IsNullOrWhiteSpace(options.PublicUrl) ? null : ServiceUrl(options.PublicUrl),
                    SkipTlsVerification = options.SkipTlsVerification
                }
            },
            IntegrationType.UptimeKuma => new IntegrationSettings
            {
                Type = type,
                Enabled = request.Enabled,
                Url = ServiceUrl(request.Url),
                Options = new IntegrationOptions
                {
                    StatusPages = IntegrationValidator.StatusPageList(options.StatusPages),
                    PublicUrl = string.IsNullOrWhiteSpace(options.PublicUrl) ? null : ServiceUrl(options.PublicUrl),
                    SkipTlsVerification = options.SkipTlsVerification
                }
            },
            IntegrationType.Gatus => new IntegrationSettings
            {
                Type = type,
                Enabled = request.Enabled,
                Url = ServiceUrl(request.Url),
                Options = new IntegrationOptions
                {
                    PublicUrl = string.IsNullOrWhiteSpace(options.PublicUrl) ? null : ServiceUrl(options.PublicUrl),
                    SkipTlsVerification = options.SkipTlsVerification,
                    GatusDatacenterId = TextRules.NullIfBlank(options.GatusDatacenterId),
                    GatusVmId = options.GatusVmId,
                    GatusConfigPath = TextRules.NullIfBlank(options.GatusConfigPath)
                }
            },
            IntegrationType.Terrakube => new IntegrationSettings
            {
                Type = type, Enabled = request.Enabled, Url = ServiceUrl(request.Url), Secret = secret,
                Options = new IntegrationOptions { SkipTlsVerification = options.SkipTlsVerification }
            },
            _ => throw ApiException.Validation(Messages.Validation_Integration_Unsupported)
        };
    }

    internal static IntegrationDto ToDto(IntegrationSettings settings) => new()
    {
        Type = settings.Type,
        Enabled = settings.Enabled,
        Url = settings.Url,
        Port = settings.Port,
        Username = settings.Username,
        HasSecret = settings.HasSecret,
        SecretUnreadable = settings.SecretUnreadable,
        Options = settings.Options,
        Configured = settings.IsReady,
        UpdatedAt = settings.UpdatedAt,
        UpdatedBy = settings.UpdatedAt is null ? null : settings.UpdatedBy,
        LastTestAt = settings.LastTestAt,
        LastTestSuccess = settings.LastTestSuccess,
        LastTestMessage = settings.LastTestMessage
    };

    internal static string Label(IntegrationType type) => type switch
    {
        IntegrationType.Smtp => Messages.Integration_Label_Smtp,
        IntegrationType.Teams => Messages.Integration_Label_Teams,
        IntegrationType.Odoo => Messages.Integration_Label_Odoo,
        IntegrationType.Semaphore => Messages.Integration_Label_Semaphore,
        IntegrationType.Guacamole => Messages.Integration_Label_Guacamole,
        IntegrationType.UptimeKuma => Messages.Integration_Label_UptimeKuma,
        IntegrationType.Gatus => Messages.Integration_Label_Gatus,
        IntegrationType.Terrakube => Messages.Integration_Label_Terrakube,
        _ => type.ToString()
    };

    /// <summary>Changes for the audit: never the value of a secret, only the fact that it changes.</summary>
    internal static string Changes(IntegrationSettings before, IntegrationSettings after)
    {
        var changes = new List<string>();
        if (before.UpdatedAt is null)
            changes.Add("Premier réglage");
        if (before.Enabled != after.Enabled)
            changes.Add(after.Enabled ? "Activée" : "Désactivée");
        if (before.Url != after.Url)
            changes.Add($"{(after.Type == IntegrationType.Teams ? "Webhook" : "Adresse")} : {Shown(before.Url)} → {Shown(after.Url)}");
        if (before.Port != after.Port)
            changes.Add($"Port : {Shown(before.Port?.ToString(CultureInfo.InvariantCulture))} → {Shown(after.Port?.ToString(CultureInfo.InvariantCulture))}");
        if (before.Username != after.Username)
            changes.Add($"Identifiant : {Shown(before.Username)} → {Shown(after.Username)}");
        if (before.Secret != after.Secret)
            changes.Add(after.Secret is null ? "Secret retiré" : before.Secret is null ? "Secret ajouté" : "Secret remplacé");

        var (o1, o2) = (before.Options, after.Options);
        if (o1.FromAddress != o2.FromAddress || o1.FromName != o2.FromName)
            changes.Add($"Expéditeur : {Shown(o2.FromName)} <{Shown(o2.FromAddress)}>");
        if (after.Type == IntegrationType.Smtp && o1.Security != o2.Security)
            changes.Add($"Chiffrement : {o1.Security} → {o2.Security}");
        if (!o1.ItRecipients.SequenceEqual(o2.ItRecipients, StringComparer.OrdinalIgnoreCase))
            changes.Add($"Destinataires de la messagerie : {Shown(string.Join(", ", o2.ItRecipients))}");
        if (o1.Database != o2.Database)
            changes.Add($"Base : {Shown(o1.Database)} → {Shown(o2.Database)}");
        if (o1.Model != o2.Model && after.Type == IntegrationType.Odoo)
            changes.Add($"Modèle : {Shown(o1.Model)} → {Shown(o2.Model)}");
        if (o1.TeamId != o2.TeamId)
            changes.Add($"Équipe : {Shown(o1.TeamId?.ToString(CultureInfo.InvariantCulture))} → {Shown(o2.TeamId?.ToString(CultureInfo.InvariantCulture))}");
        if (o1.RequesterEmailField != o2.RequesterEmailField && after.Type == IntegrationType.Odoo)
            changes.Add($"Champ e-mail du demandeur : {Shown(o1.RequesterEmailField)} → {Shown(o2.RequesterEmailField)}");
        if (o1.ProjectId != o2.ProjectId)
            changes.Add($"Projet par défaut : {Shown(o1.ProjectId?.ToString(CultureInfo.InvariantCulture))} → {Shown(o2.ProjectId?.ToString(CultureInfo.InvariantCulture))}");
        if (o1.DataSource != o2.DataSource)
            changes.Add($"Source de données : {Shown(o1.DataSource)} → {Shown(o2.DataSource)}");
        if (o1.PublicUrl != o2.PublicUrl)
            changes.Add($"Adresse pour le navigateur : {Shown(o1.PublicUrl)} → {Shown(o2.PublicUrl)}");
        if (!o1.StatusPages.SequenceEqual(o2.StatusPages, StringComparer.Ordinal))
            changes.Add($"Pages de statut : {Shown(string.Join(", ", o1.StatusPages))} → {Shown(string.Join(", ", o2.StatusPages))}");
        // Gatus: the Docker host VM and the file where wilco writes "wilco.yaml" are a write target; their change can be read in the audit.
        if (o1.GatusDatacenterId != o2.GatusDatacenterId || o1.GatusVmId != o2.GatusVmId)
            changes.Add($"Hôte Docker : {Shown(GatusHost(o1))} → {Shown(GatusHost(o2))}");
        if (o1.GatusConfigPath != o2.GatusConfigPath)
            changes.Add($"Fichier : {Shown(o1.GatusConfigPath)} → {Shown(o2.GatusConfigPath)}");
        if (o1.SkipTlsVerification != o2.SkipTlsVerification)
            changes.Add(o2.SkipTlsVerification ? "Certificat non vérifié" : "Certificat vérifié");
        return changes.Count == 0 ? "Aucun changement" : string.Join("; ", changes);
    }

    private static string? GatusHost(IntegrationOptions options) =>
        options.GatusVmId is { } vmId ? $"VM {vmId.ToString(CultureInfo.InvariantCulture)} ({options.GatusDatacenterId})" : null;

    private static string Shown(string? value) => string.IsNullOrEmpty(value) ? "—" : value;

    // Base URL of a connector: without spaces or trailing "/" (the application adds "/api/…" to it).
    private static string ServiceUrl(string value) => value.Trim().TrimEnd('/');
}
