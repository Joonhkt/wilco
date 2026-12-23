using System.Globalization;
using System.Text.Json;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Entities.Validation;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Integrations;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>
///     Report email: layout and keywords (one row in the database), figures read again in the background then just
///     before sending, AI recommendation (facts without names) otherwise the rule, preview, test to oneself, scheduled send only once per slot.
/// </summary>
public interface IReportMailService
{
    /// <summary>Saved layout (otherwise the default one), keyword values on the latest figures, locations, last send.</summary>
    Task<ReportMailConfigDto> GetAsync(CancellationToken ct);

    /// <summary>Saves the layout and the keywords (checked), audited like a parameter change.</summary>
    Task<ReportMailConfigDto> SaveAsync(ReportLayoutDto layout, AppUser user, CancellationToken ct);

    /// <summary>Preview of the given (unsaved) layout, on the latest figures, inline images.</summary>
    Task<ReportPreviewDto> PreviewAsync(ReportLayoutDto layout, bool? shortVersion, CancellationToken ct);

    /// <summary>Keyword values of the given (unsaved) layout on the latest figures; empty if they are not read yet.</summary>
    IReadOnlyList<ReportKeywordValueDto> Values(ReportLayoutDto layout);

    /// <summary>Sends the given layout to the person alone (their address), on the latest figures.</summary>
    Task<ReportTestResultDto> TestAsync(ReportLayoutDto layout, bool? shortVersion, string? recipient, AppUser user, CancellationToken ct);

    /// <summary>Reads the figures again (and the AI recommendation), kept for previews and sending.</summary>
    Task RefreshAsync(CancellationToken ct);

    /// <summary>Sends the report if its slot is due and not yet served; the figures are read again just before.</summary>
    Task<bool> SendDueAsync(CancellationToken ct);

    /// <summary>Sends the report right away to its recipients (scheduler), figures read again just before; throws if it did not go out.</summary>
    Task<string> SendNowAsync(AppUser user, CancellationToken ct);

    /// <summary>Instant of the last read of the figures (null: never read).</summary>
    DateTimeOffset? ReadAt { get; }
}

internal sealed class ReportMailService(
    ReportDataCollector collector,
    IAiExplainService ai,
    INotificationService notifications,
    IAuditService audit,
    IDbContextFactory<WilcoDbContext> contexts,
    IDatacenterRepository datacenters,
    ISettingsService settings,
    IIntegrationStore integrations,
    Wilco.Api.Services.PublicAddress.IPublicAddress publicAddress,
    TimeProvider time,
    ILogger<ReportMailService> logger) : IReportMailService, IDisposable
{
    private const int LayoutRowId = 1;

    /// <summary>Two scheduled sends are separated by at least this delay (time or day changed after a send: no second email).</summary>
    private static readonly TimeSpan _MinGap = TimeSpan.FromDays(6);

    private static readonly JsonSerializerOptions _Json = new(JsonSerializerDefaults.Web);
    private readonly SemaphoreSlim _Refresh = new(1, 1);
    private volatile ReportDataDto? _Data;

    /// <summary>VM periods read and AI recommendation requested at the last read.</summary>
    private volatile IReadOnlySet<ReportPeriod> _Periods = new HashSet<ReportPeriod>();

    private volatile bool _AiDone;
    private volatile bool _CapacityShown;

    /// <summary>Public address of wilco (base of the email links), null if not set.</summary>
    private string? PublicUrl => publicAddress.Url;

    public DateTimeOffset? ReadAt => _Data?.ReadAt;

    public void Dispose() => _Refresh.Dispose();

    public async Task<ReportMailConfigDto> GetAsync(CancellationToken ct)
    {
        var layout = await LayoutAsync(ct);
        var data = _Data;
        ReportMailSendRow? sent;
        await using (var db = await contexts.CreateDbContextAsync(ct))
            sent = await db.ReportMailSends.AsNoTracking().OrderByDescending(s => s.SentAt).FirstOrDefaultAsync(ct);
        var last = sent is null
            ? null
            : TimeZoneInfo.ConvertTime(sent.SentAt, time.LocalTimeZone).ToString("dd/MM HH:mm", CultureInfo.InvariantCulture) + " · " + ReportMailOutcome.Display(sent.Outcome);

        return new ReportMailConfigDto
        {
            Layout = layout, ReadAt = data?.ReadAt, LastSend = last, HasPublicUrl = PublicUrl is not null,
            Values = data is null ? [] : ReportKeywordRules.Evaluate(View(data), layout.Keywords, ReportMailRender.Threshold(layout)),
            Places = data is null ? [] : [.. data.Datacenters, .. data.PbsServers]
        };
    }

    public async Task<ReportMailConfigDto> SaveAsync(ReportLayoutDto layout, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(layout);
        await RefuseAsync(layout, ct);
        var json = JsonSerializer.Serialize(layout, _Json);
        await using (var db = await contexts.CreateDbContextAsync(ct))
        {
            var row = await db.ReportLayouts.FirstOrDefaultAsync(r => r.Id == LayoutRowId, ct);
            if (row is null)
                db.ReportLayouts.Add(new ReportLayoutRow { Id = LayoutRowId, Json = json, UpdatedAt = time.GetUtcNow(), UpdatedBy = user.Email });
            else
                (row.Json, row.UpdatedAt, row.UpdatedBy) = (json, time.GetUtcNow(), user.Email);
            await db.SaveChangesAsync(ct);
        }

        await audit.LogAsync(user, AuditActions.SettingUpdate, AuditEntityTypes.Setting, "rapport.mail.mise-en-page", new AuditContext
        {
            EntityName = Messages.Rapport_AuditName,
            Detail = AuditDetail.Of(nameof(Messages.Rapport_AuditDetails), layout.Blocks.Count, layout.Keywords.Count)
        });
        return await GetAsync(ct);
    }

    /// <summary>Layout refused in plain words: empty, out of bounds, or with a datacenter that does not exist.</summary>
    private async Task RefuseAsync(ReportLayoutDto layout, CancellationToken ct)
    {
        if (ReportMailRender.Refusal(layout) is { } refusal)
            throw ApiException.Validation(refusal);
        if (ReportMailRender.UnknownDatacenter(layout, (await datacenters.GetAllAsync(ct)).Select(d => d.Id)) is { } unknown)
            throw ApiException.Validation(ReportMailRender.UnknownDatacenterText(unknown));
    }

    public IReadOnlyList<ReportKeywordValueDto> Values(ReportLayoutDto layout)
    {
        ArgumentNullException.ThrowIfNull(layout);
        if (_Data is not { } data)
            return [];
        // A refused keyword (name, location) does not prevent seeing the others.
        var keywords = ReportKeywordRules.ValidKeywords(layout.Keywords);
        return ReportKeywordRules.Evaluate(View(data), keywords, ReportMailRender.Threshold(layout));
    }

    public async Task<ReportPreviewDto> PreviewAsync(ReportLayoutDto layout, bool? shortVersion, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(layout);
        await RefuseAsync(layout, ct);
        var data = await DataForAsync(layout, ct);
        // Preview in the browser: relative links (same site), images as data rather than attachments.
        var mail = ReportMailRender.Render(View(data), layout, shortVersion ?? settings.GetBoolean(RapportMailSettings.Short), PublicUrl ?? "/",
            await PreviousAsync(ct));
        var html = mail.Images.Aggregate(mail.Html, (current, image) =>
            current.Replace($"cid:{image.Id}\"", $"data:image/png;base64,{Convert.ToBase64String(image.Png)}\"", StringComparison.Ordinal));
        return new ReportPreviewDto { Subject = mail.Subject, Html = html };
    }

    public async Task<ReportTestResultDto> TestAsync(ReportLayoutDto layout, bool? shortVersion, string? recipient, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(layout);
        await RefuseAsync(layout, ct);
        // Without an address on the account, the dialog asks for a test recipient.
        var address = string.IsNullOrWhiteSpace(recipient) ? user.Email : recipient.Trim();
        if (IntegrationValidator.Email(address) is { } invalid)
            return new ReportTestResultDto { NeedsRecipient = true, Message = string.IsNullOrWhiteSpace(recipient) ? Messages.Rapport_Essai_SansAdresse : invalid };
        var data = await DataForAsync(layout, ct);
        var previous = await PreviousAsync(ct);
        var isShort = shortVersion ?? settings.GetBoolean(RapportMailSettings.Short);
        // Written in the language of the person doing the test.
        var result = await notifications.SendReportAsync([address], () =>
        {
            var mail = Content(ReportMailRender.Render(View(data), layout, isShort, PublicUrl, previous));
            return mail with { Subject = F(Messages.Rapport_Essai_Objet, mail.Subject) };
        }, new NotificationLink("report-mail", null, "/"), user);
        var smtp = await integrations.GetAsync(IntegrationType.Smtp, ct);
        var mailbox = smtp.Url.Length > 0 ? $"{smtp.Url}:{smtp.SmtpPort}" : null;
        var error = result.Error ?? result.Status.ToString();
        return result.Status == NotificationStatus.Sent
            ? new ReportTestResultDto
            {
                Sent = true,
                Message = F(mailbox is null ? Messages.Rapport_Essai_Envoye : Messages.Rapport_Essai_EnvoyeVia, address, mailbox)
            }
            : new ReportTestResultDto { Message = mailbox is null ? error : F(Messages.Rapport_Essai_Echec, mailbox, error) };
    }

    public async Task RefreshAsync(CancellationToken ct) => await RefreshNowAsync(null, ct);

    public async Task<bool> SendDueAsync(CancellationToken ct)
    {
        if (!settings.GetBoolean(RapportMailSettings.Enabled))
            return false;
        var now = time.GetUtcNow();
        var nowLocal = TimeZoneInfo.ConvertTime(now, time.LocalTimeZone).DateTime;
        var day = (DayOfWeek)Math.Clamp(int.TryParse(settings.GetText(RapportMailSettings.Day), out var d) ? d : 1, 0, 6);
        var catchUp = TimeSpan.FromHours(Math.Max(1, settings.GetInteger(RapportMailSettings.CatchUpHours)));
        if (ReportMailRules.DueSlot(nowLocal, day, (int)settings.GetInteger(RapportMailSettings.Hour), catchUp) is not { } slot)
            return false;
        var slotKey = ReportMailRules.SlotKey(slot);
        string key;
        bool first;
        await using (var db = await contexts.CreateDbContextAsync(ct))
        {
            // Send done or in progress for another slot less than 6 days ago (time or day changed): no second email.
            var since = now - _MinGap;
            var recent = await db.ReportMailSends.AsNoTracking().Where(s => s.SentAt > since).Select(s => new { s.Slot, s.Outcome, s.SentAt }).ToListAsync(ct);
            if (recent.Any(s => !ReportMailRules.IsAttemptOf(s.Slot, slotKey) && !ReportMailOutcome.IsRetryable(s.Outcome)))
                return false;
            var attempts = await db.ReportMailSends.AsNoTracking().Where(s => s.Slot == slotKey || s.Slot.StartsWith(slotKey + "#"))
                .Select(s => new { s.Outcome, s.SentAt }).ToListAsync(ct);
            // Failure or skipped send: retried in the same slot, at most the set number of attempts, after the set pause.
            if (ReportMailRules.NextAttempt(slotKey, [.. attempts.Select(a => (a.Outcome, a.SentAt))], ReportMailOutcome.IsRetryable,
                    (int)settings.GetInteger(RapportMailSettings.Attempts), TimeSpan.FromMinutes(settings.GetInteger(RapportMailSettings.AttemptPauseMinutes)), now) is not { } next)
                return false;
            key = next;
            first = !await db.ReportMailSends.AnyAsync(ct);
        }

        // Very first startup (commissioning): the slot already past is not caught up, the report goes on the next one.
        if (first && nowLocal - slot > TimeSpan.FromMinutes(5))
        {
            if (await ReserveAsync(key, ct) is { } skipped)
                await MarkAsync(skipped, ReportMailOutcome.FirstStart, "{}");
            return false;
        }

        // Figures read again before reserving the slot: an API shutdown during this read (several minutes) does not lose the report.
        var data = await RefreshNowAsync(null, ct);
        if (await ReserveAsync(key, ct) is not { } row)
            return true;
        // Slot reserved: the send goes to the end without listening to the API shutdown, and any error becomes a "failed" outcome.
        var (outcome, figures) = await ReportMailOutcome.OfAsync(async () =>
        {
            var layout = await LayoutAsync(CancellationToken.None);
            var previous = await PreviousAsync(CancellationToken.None);
            var view = View(data);
            var isShort = settings.GetBoolean(RapportMailSettings.Short);
            // One email per recipient language.
            var result = await notifications.SendReportAsync(BackupMailRules.Recipients(settings.GetText(RapportMailSettings.Recipients)),
                () => Content(ReportMailRender.Render(view, layout, isShort, PublicUrl, previous)), new NotificationLink("report-mail", key, "/"), AppUser.System);
            var sent = result.Status switch
            {
                NotificationStatus.Sent => ReportMailOutcome.Sent,
                NotificationStatus.Disabled => ReportMailOutcome.Skipped(result.Error ?? ""),
                _ => ReportMailOutcome.Failed(result.Error ?? "")
            };
            return (sent, JsonSerializer.Serialize(ReportKeywordRules.Evaluate(view, layout.Keywords, ReportMailRender.Threshold(layout)).Where(v => v.Number is not null)
                .ToDictionary(v => v.Name, v => v.Number!.Value), _Json));
        }, ex => logger.LogWarning(ex, "Mail de rapport : créneau {Slot} non envoyé", key));

        // Outcome written even if the API stops at this instant: the row does not stay "running".
        await MarkAsync(row, outcome, figures);
        logger.LogInformation("Mail de rapport : créneau {Slot} {Outcome}", key, outcome);
        return true;
    }

    public async Task<string> SendNowAsync(AppUser user, CancellationToken ct)
    {
        var data = await RefreshNowAsync(null, ct);
        var layout = await LayoutAsync(ct);
        var previous = await PreviousAsync(ct);
        var view = View(data);
        var isShort = settings.GetBoolean(RapportMailSettings.Short);
        var key = "now-" + time.GetUtcNow().ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        var result = await notifications.SendReportAsync(BackupMailRules.Recipients(settings.GetText(RapportMailSettings.Recipients)),
            () => Content(ReportMailRender.Render(view, layout, isShort, PublicUrl, previous)), new NotificationLink("report-mail", key, "/"), user);
        return result.Status switch
        {
            NotificationStatus.Sent => Messages.Rapport_Envoi_Envoye,
            NotificationStatus.Disabled => throw new InvalidOperationException(F(Messages.Rapport_Envoi_NonEnvoye, result.Error)),
            _ => throw new InvalidOperationException(F(Messages.Rapport_Envoi_Echec, result.Error))
        };
    }

    /// <summary>
    ///     Latest figures if they cover the given layout (VM periods, recommendation), otherwise read again for it: the preview of an
    ///     added object does not wait for the next reread.
    /// </summary>
    private async Task<ReportDataDto> DataForAsync(ReportLayoutDto layout, CancellationToken ct) =>
        _Data is { } data && ReportMailRender.GuestPeriods(layout).IsSubsetOf(_Periods) && (_AiDone || !ReportMailRender.UsesRecommendation(layout))
        && (_CapacityShown || !ReportMailRender.UsesCapacity(layout))
            ? data
            : await RefreshNowAsync(layout, ct);

    /// <summary>
    ///     Reads the figures again (only one at a time) for the saved layout and <paramref name="extra" />; the AI recommendation follows if
    ///     one of them shows it.
    /// </summary>
    private async Task<ReportDataDto> RefreshNowAsync(ReportLayoutDto? extra, CancellationToken ct)
    {
        await _Refresh.WaitAsync(ct);
        try
        {
            var layout = await LayoutAsync(ct);
            var periods = ReportMailRender.GuestPeriods(layout).Union(extra is null ? [] : ReportMailRender.GuestPeriods(extra)).ToHashSet();
            var withCapacity = ReportMailRender.UsesCapacity(layout) || (extra is not null && ReportMailRender.UsesCapacity(extra));
            var data = await collector.ReadAsync(periods, withCapacity, ct);
            var withAi = ReportMailRender.UsesRecommendation(layout) || (extra is not null && ReportMailRender.UsesRecommendation(extra));
            if (withAi)
                data = data with { AiRecommendation = await RecommendAsync(data, ReportMailRender.Threshold(extra ?? layout), ct) };
            (_Data, _Periods, _AiDone, _CapacityShown) = (data, periods, withAi, ReportMailRender.CapacityPreviewable(withCapacity, data));
            return data;
        }
        finally
        {
            _Refresh.Release();
        }
    }

    /// <summary>AI recommendation on facts without names, names put back in the answer; null: without AI, the rule.</summary>
    private async Task<string?> RecommendAsync(ReportDataDto data, int threshold, CancellationToken ct)
    {
        var (prompt, tokens) = ReportAiRules.Prompt(View(data), threshold);
        var demo = tokens.ContainsKey("[S1]") ? Messages.Rapport_Ia_Demo : Messages.Rapport_Reco_RienAFaire;
        var answer = await ai.CompleteAsync(ReportAiRules.SystemPrompt, prompt, (int)settings.GetInteger(RapportMailSettings.AiMaxTokens), demo, ct);
        return ReportAiRules.Restore(answer, tokens);
    }

    private ReportView View(ReportDataDto data) => new()
    {
        Data = ReportMailRules.Filter(data, Datacenters()), Now = time.GetUtcNow(), Zone = time.LocalTimeZone,
        NoBackupHours = (int)settings.GetInteger(RapportMailSettings.NoBackupHours), FullSoonDays = (int)settings.GetInteger(RapportMailSettings.FullSoonDays),
        AiRecommendation = data.AiRecommendation
    };

    private IReadOnlyList<string> Datacenters() =>
        [.. settings.GetText(RapportMailSettings.Datacenters).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];

    private async Task<ReportLayoutDto> LayoutAsync(CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var json = await db.ReportLayouts.AsNoTracking().Where(r => r.Id == LayoutRowId).Select(r => r.Json).FirstOrDefaultAsync(ct);
        if (json is null)
            return ReportMailRender.DefaultLayout;
        try
        {
            return JsonSerializer.Deserialize<ReportLayoutDto>(json, _Json) ?? ReportMailRender.DefaultLayout;
        }
        catch (JsonException ex)
        {
            logger.LogWarning(ex, "Mail de rapport : mise en page illisible, celle par défaut à la place");
            return ReportMailRender.DefaultLayout;
        }
    }

    /// <summary>Figures of the last report sent (keyword → value), null if there is none.</summary>
    private async Task<IReadOnlyDictionary<string, double>?> PreviousAsync(CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var json = await db.ReportMailSends.AsNoTracking().Where(s => ReportMailOutcome.SentValues.Contains(s.Outcome)).OrderByDescending(s => s.SentAt).Select(s => s.Figures)
            .FirstOrDefaultAsync(ct);
        try
        {
            return json is null ? null : JsonSerializer.Deserialize<Dictionary<string, double>>(json, _Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private async Task MarkAsync(long row, string outcome, string figures)
    {
        await using var db = await contexts.CreateDbContextAsync(CancellationToken.None);
        await db.ReportMailSends.Where(s => s.Id == row).ExecuteUpdateAsync(s => s
            .SetProperty(r => r.Outcome, outcome.Length <= 500 ? outcome : outcome[..500]).SetProperty(r => r.Figures, figures), CancellationToken.None);
    }

    /// <summary>Reserves the slot (unique index) before sending: never two emails, even if it means sending none; null: already taken.</summary>
    private async Task<long?> ReserveAsync(string slot, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = new ReportMailSendRow { Slot = slot, SentAt = time.GetUtcNow(), Outcome = ReportMailOutcome.Running };
        db.ReportMailSends.Add(row);
        try
        {
            await db.SaveChangesAsync(ct);
            return row.Id;
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation })
        {
            return null;
        }
    }

    /// <summary>The report rendered, ready to go (charts as attachments).</summary>
    private static ReportMailContent Content(ReportMail mail) =>
        new(mail.Subject, mail.Html, mail.Text, [.. mail.Images.Select(i => new MailImage(i.Id, i.Png))]);
}

/// <summary>
///     Report email in the background: figures read shortly after startup then at the set interval, and every minute, the scheduled send if due.
/// </summary>
internal sealed class ReportMailScheduler(
    IReportMailService reports,
    ISettingsService settings,
    IHostApplicationLifetime lifetime,
    TimeProvider time,
    ILogger<ReportMailScheduler> logger) : BackgroundService
{
    /// <summary>Delay before the first read: the inventory and Health go first.</summary>
    private static readonly TimeSpan _StartupDelay = TimeSpan.FromMinutes(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            await using (lifetime.ApplicationStarted.Register(() => started.TrySetResult()))
            await using (stoppingToken.Register(() => started.TrySetCanceled(stoppingToken)))
                await started.Task;
            await Task.Delay(_StartupDelay, time, stoppingToken);
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    // The due send reads the figures again itself: no second read (nor AI call) just before.
                    var age = TimeSpan.FromHours(Math.Max(1, settings.GetInteger(RapportMailSettings.RefreshHours)));
                    if (!await reports.SendDueAsync(stoppingToken) && (reports.ReadAt is not { } read || time.GetUtcNow() - read >= age))
                        await reports.RefreshAsync(stoppingToken);
                }
                // Any error (database, unreachable datacenter): an exception escaping from here would stop the API; new attempt in a minute.
                catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                {
                    logger.LogError(ex, "Mail de rapport : tour en échec, nouvel essai dans une minute");
                }

                await Task.Delay(TimeSpan.FromMinutes(1), time, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // API shutdown.
        }
    }
}
