using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Entities.Validation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>
///     Settings › Notifications: where each event goes (Health, weekly report, immediate send to the systems
///     chosen among those configured) and its own threshold; without a saved row, the default rule of the catalog.
/// </summary>
public interface INotificationRulesService
{
    Task<NotificationRulesDto> GetAsync(CancellationToken ct);

    /// <summary>Saves all rows (validated), audited as a settings change.</summary>
    Task<NotificationRulesDto> SaveAsync(NotificationRulesUpdate update, AppUser user, CancellationToken ct);

    /// <summary>Effective rules of each event (kept a few seconds): engine, Health, report, backup mails.</summary>
    Task<IReadOnlyList<NotificationRuleDto>> RulesAsync(CancellationToken ct);

    /// <summary>Systems configured and ready (mail server, Teams, Odoo).</summary>
    Task<IReadOnlyList<IntegrationType>> ConfiguredAsync(CancellationToken ct);

    /// <summary>Outgoing webhooks ready (enabled, readable address), by identifier.</summary>
    Task<IReadOnlyList<string>> ReadyWebhooksAsync(CancellationToken ct);

    NotificationDefaultsDto Defaults { get; }
}

internal sealed class NotificationRulesService(
    IDbContextFactory<WilcoDbContext> contexts,
    IIntegrationStore integrations,
    IWebhookStore webhooks,
    ISettingsService settings,
    IAuditService audit,
    IMemoryCache cache,
    TimeProvider time) : INotificationRulesService
{
    private const string CacheKey = "notification-rules";

    public NotificationDefaultsDto Defaults => new((int)settings.GetInteger(NotificationsSettings.DefaultDurationMinutes),
        (int)settings.GetInteger(NotificationsSettings.DefaultFillPercent), (int)settings.GetInteger(NotificationsSettings.DefaultDeadlineDays),
        (int)settings.GetInteger(NotificationsSettings.DefaultCount));

    public async Task<NotificationRulesDto> GetAsync(CancellationToken ct)
    {
        var hooks = await webhooks.GetTargetsAsync(ct);
        var known = hooks.Select(h => h.Webhook.Id).ToHashSet(StringComparer.Ordinal);
        return new NotificationRulesDto
        {
            Events = NotificationCatalog.Events,
            // A removed webhook disappears from the rows (its identifier stays in the database until the next save, without effect).
            Rules = [.. (await RulesAsync(ct)).Select(r => r with { Webhooks = [.. r.Webhooks.Where(known.Contains)] })],
            Configured = await ConfiguredAsync(ct),
            Webhooks = [.. hooks.Select(h => new NotificationWebhookRef(h.Webhook.Id, h.Webhook.Name, h.Ready))],
            Defaults = Defaults
        };
    }

    public async Task<IReadOnlyList<string>> ReadyWebhooksAsync(CancellationToken ct) =>
        [.. (await webhooks.GetTargetsAsync(ct)).Where(t => t.Ready).Select(t => t.Webhook.Id)];

    public async Task<IReadOnlyList<NotificationRuleDto>> RulesAsync(CancellationToken ct)
    {
        if (cache.TryGetValue(CacheKey, out IReadOnlyList<NotificationRuleDto>? cached) && cached is not null)
            return cached;
        await using var db = await contexts.CreateDbContextAsync(ct);
        var rows = await db.NotificationRules.AsNoTracking().ToListAsync(ct);
        var rules = NotificationCatalog.Effective(rows.Select(r => new NotificationRuleDto
        {
            EventId = r.EventId, Health = r.Health, Report = r.Report, Immediate = r.Immediate, Systems = ParseSystems(r.Systems),
            Webhooks = r.Webhooks.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries), Threshold = r.Threshold
        }));
        cache.Set(CacheKey, rules, new MemoryCacheEntryOptions { AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(30), Size = 1 });
        return rules;
    }

    public async Task<IReadOnlyList<IntegrationType>> ConfiguredAsync(CancellationToken ct)
    {
        var all = await integrations.GetManyAsync(IntegrationValidator.Managed, ct);
        return [.. new[] { IntegrationType.Smtp, IntegrationType.Teams, IntegrationType.Odoo }.Where(t => all.TryGetValue(t, out var s) && s.IsReady)];
    }

    public async Task<NotificationRulesDto> SaveAsync(NotificationRulesUpdate update, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(update);
        foreach (var rule in update.Rules)
        {
            var def = NotificationCatalog.Find(rule.EventId) ?? throw ApiException.Validation(F(Messages.Notif_UnknownEvent,
                rule.EventId));
            if (NotificationCatalog.ThresholdRefusal(def.Threshold, rule.Threshold) is { } refusal)
                throw ApiException.Validation(Words.Labeled(def.Label, refusal));
        }

        var now = time.GetUtcNow();
        var changed = 0;
        var known = (await webhooks.GetAllAsync(ct)).Select(w => w.Id).ToHashSet(StringComparer.Ordinal);
        await using (var db = await contexts.CreateDbContextAsync(ct))
        {
            var rows = await db.NotificationRules.ToDictionaryAsync(r => r.EventId, StringComparer.Ordinal, ct);
            foreach (var rule in NotificationCatalog.Effective(update.Rules))
            {
                if (!update.Rules.Any(r => r.EventId == rule.EventId))
                    continue;
                var systems = string.Join(',', rule.Systems.Select(s => s.ToString()));
                var hooks = string.Join(',', rule.Webhooks.Where(known.Contains));
                if (!rows.TryGetValue(rule.EventId, out var row))
                {
                    row = new NotificationRuleRow { EventId = rule.EventId };
                    db.NotificationRules.Add(row);
                }
                else if (row.Health == rule.Health && row.Report == rule.Report && row.Immediate == rule.Immediate && row.Systems == systems
                         && row.Webhooks == hooks && row.Threshold == rule.Threshold)
                    continue;

                (row.Health, row.Report, row.Immediate, row.Systems, row.Webhooks, row.Threshold, row.UpdatedAt, row.UpdatedBy) =
                    (rule.Health, rule.Report, rule.Immediate, systems, hooks, rule.Threshold, now, user.Email);
                changed++;
            }

            await db.SaveChangesAsync(ct);
        }

        cache.Remove(CacheKey);
        if (changed > 0)
        {
            await audit.LogAsync(user, AuditActions.SettingUpdate, AuditEntityTypes.Setting, "notifications", new AuditContext
            {
                EntityName = Messages.Notif_AuditName, Detail = AuditDetail.Of(changed == 1 ? nameof(Messages.Notif_AuditDetails_One) : nameof(Messages.Notif_AuditDetails), changed)
            });
        }

        return await GetAsync(ct);
    }

    private static IReadOnlyList<IntegrationType> ParseSystems(string value) =>
        [.. value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(v => Enum.TryParse<IntegrationType>(v, out var t) ? t : (IntegrationType?)null).OfType<IntegrationType>()];
}
