using System.Globalization;
using Entities.Models;
using Entities.Resources;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>Number of log events over the period ("2,016" + "events over 7 days"), and the recent denied accesses if there are any.</summary>
public sealed record AuditBannerText(string Count, string Label, string? Denied)
{
    /// <summary>"2,016 events over 7 days".</summary>
    public string Events => $"{Count} {Label}";
}

/// <summary>
///     Pure core of the Administration page: modified settings, audit log banner, entries shown in "Latest changes"
///     and the person's role badge. The page reads the data (each block only if the person can open its page) and passes it here.
/// </summary>
public static class AdministrationOverview
{
    private static CultureInfo _Culture => CultureInfo.CurrentCulture;

    /// <summary>
    ///     Log actions shown in "Latest changes": settings, integrations, rights (except changes people make to their
    ///     own account, and except "view as", which changes nothing).
    /// </summary>
    public static IReadOnlyList<string> ChangeActions { get; } =
    [
        AuditActions.SettingUpdate, AuditActions.IntegrationSettings,
        AuditActions.UserCreate, AuditActions.UserUpdate, AuditActions.UserDelete, AuditActions.PasswordSet, AuditActions.PasswordReset,
        AuditActions.GroupCreate, AuditActions.GroupUpdate, AuditActions.GroupDelete, AuditActions.GroupMembers,
        AuditActions.RightGrant, AuditActions.RightRevoke, AuditActions.RoleCreate, AuditActions.RoleUpdate, AuditActions.RoleDelete
    ];

    /// <summary>Generic actions (add, edit, delete) shown only on a datacenter or a PBS server.</summary>
    public static IReadOnlyList<string> DatacenterActions { get; } = [AuditActions.Create, AuditActions.Update, AuditActions.Delete];

    /// <summary>Entity types of the <see cref="DatacenterActions" /> shown.</summary>
    public static IReadOnlyList<string> DatacenterEntityTypes { get; } = [AuditEntityTypes.Datacenter, AuditEntityTypes.PbsServer];

    /// <summary>Log entry shown in "Latest changes" (same rule as the API query).</summary>
    public static bool IsChange(string action, string entityType) =>
        ChangeActions.Contains(action) || (DatacenterActions.Contains(action) && DatacenterEntityTypes.Contains(entityType));

    // ------------------------------------------------------------------------------------------------------------- Tuiles

    /// <summary>Settings whose value in use is no longer the default one.</summary>
    public static int ModifiedSettings(IEnumerable<SettingDto> settings) => settings.Count(IsModified);

    /// <summary>
    ///     Author of the settings applied by the demo at startup (addresses of the fake services, etc.): never a login identifier (accent).
    /// </summary>
    public const string DemoAuthor = "démo";

    /// <summary>
    ///     Modified setting: saved with a value other than the default (a value back to the default does not count),
    ///     by someone: a setting applied by the demo counts as a default value. Same rule for the Administration page and the Settings page.
    /// </summary>
    public static bool IsModified(SettingDto setting) =>
        setting.Source != SettingSource.Default && !string.Equals(setting.Value, setting.Default, StringComparison.Ordinal)
        && !string.Equals(setting.UpdatedBy, DemoAuthor, StringComparison.Ordinal);

    /// <summary>
    ///     Text of the "Audit log" banner on the Administration page and of the Reports card: the number of events over the
    ///     last few days ("2,016" and "events over 7 days") and, if there are any, "including 4 denied accesses over 24 h" (null otherwise). The
    ///     only number on the Administration page; the log remains the only page that gives details.
    /// </summary>
    public static AuditBannerText AuditBanner(AuditSummaryDto summary)
    {
        ArgumentNullException.ThrowIfNull(summary);
        var denied = summary.AccessDenied == 0
            ? null
            : F(Plural(summary.AccessDenied, Messages.Admin_Audit_BannerDenied_One, Messages.Admin_Audit_BannerDenied_Many), summary.AccessDenied,
                F(Messages.Admin_Todo_Hours, summary.Hours));
        return new AuditBannerText(Number(summary.Entries), F(Plural(summary.Entries, Messages.Admin_Audit_Banner_One, Messages.Admin_Audit_Banner_Many), Days(summary.Days)), denied);
    }

    /// <summary>
    ///     Link of the denial count: the log filtered on denials AND on the same period as the count ("?days=", in whole days,
    ///     at least 1), otherwise it lists every denial since the beginning.
    /// </summary>
    public static string DeniedHref(AuditSummaryDto summary)
    {
        ArgumentNullException.ThrowIfNull(summary);
        var days = Math.Max(1, (summary.Hours + 23) / 24);
        return $"/audit?action={Uri.EscapeDataString(AuditActions.AccessDenied)}&days={days.ToString(CultureInfo.InvariantCulture)}";
    }

    // ------------------------------------------------------------------------------------------------------------- Derniers changements

    /// <summary>
    ///     "Latest changes" without repetition: a run of identical entries (same person, same action, same target), from most recent
    ///     to oldest, keeps only the most recent one.
    /// </summary>
    public static IReadOnlyList<AuditEntryDto> MergeChanges(IEnumerable<AuditEntryDto> newestFirst)
    {
        var merged = new List<AuditEntryDto>();
        foreach (var entry in newestFirst)
        {
            if (merged.Count > 0 && merged[^1] is var last && string.Equals(last.UserEmail, entry.UserEmail, StringComparison.OrdinalIgnoreCase)
                && last.Action == entry.Action && last.EntityType == entry.EntityType && last.EntityId == entry.EntityId)
                continue;
            merged.Add(entry);
        }

        return merged;
    }

    // ------------------------------------------------------------------------------------------------------------- Header, shortcuts

    /// <summary>
    ///     Role badge: the names of the person's roles (two at most, then "+N") and their scope ("everything" as soon as one function
    ///     applies to everything, otherwise the number of scopes). Null without a known role.
    /// </summary>
    public static string? RoleBadge(EffectiveAccessDto? access)
    {
        if (access is null || access.Profiles.Count == 0)
            return null;
        var names = access.Profiles.Select(p => access.RoleNames.TryGetValue(p, out var name) ? FunctionCatalog.RoleName(p, name) : FunctionCatalog.BuiltIn(p)?.Name ?? p).Distinct().ToList();
        var roles = string.Join(", ", names.Take(2)) + (names.Count > 2 ? $" +{names.Count - 2}" : "");
        if (access.Grants.Any(g => g.ScopeType == ScopeType.All))
            return $"{roles} · {Messages.Admin_Scope_All}";
        var scopes = access.Grants.Select(g => (g.ScopeType, g.ScopeId)).Distinct().Count();
        return scopes == 0 ? roles : $"{roles} · {Counted(scopes, Messages.Admin_Scope_One, Messages.Admin_Scope_Many)}";
    }

    // ------------------------------------------------------------------------------------------------------------- Textes

    /// <summary>French number format ("1 248", narrow no-break space).</summary>
    public static string Number(long value) => value.ToString("N0", _Culture);

    private static string Days(int days) => Counted(days, Messages.Admin_Days_One, Messages.Admin_Days_Many);

    private static string Plural(long count, string one, string many) => Words.Of(count, one, many);

    private static string Counted(long count, string one, string many) => F(Plural(count, one, many), count);
}
