using System.Globalization;
using Entities.Constants;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     Mandate of an API/MCP key (limited duration): pure core, tested. Actions × object group ×
///     N days, given with the code by the key's owner, whose arming covers the group. A mandate is valid for an action on a VM of the group
///     (or the whole datacenter for an action without a VM); it lapses as soon as the key or the person no longer covers the whole group.
/// </summary>
public static class ApiTokenMandateRules
{
    /// <summary>Target of the audit lines for uses and lapses of a key's mandates ("api-token:12"): read by the card and its link to the audit.</summary>
    public static string AuditTarget(long tokenId) => "api-token:" + tokenId.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Mark of a mandate that lapsed for lack of arming (and not of an action).</summary>
    public const string ArmingLost = "arming";

    /// <summary>Duration given: the requested one, brought within 1 day and the maximum from Settings; the suggested duration if none is requested.</summary>
    public static int Days(int? requested, long defaultDays, long maxDays) =>
        Math.Clamp(requested ?? (int)Math.Clamp(defaultDays, 1, 3650), 1, MaxDays(maxDays));

    /// <summary>Longest duration of a mandate: the maximum from Settings, between 1 and 3650 days.</summary>
    public static int MaxDays(long maxDays) => (int)Math.Clamp(maxDays, 1, 3650);

    /// <summary>
    ///     Requested duration allowed: none (the suggested duration), or from 1 day to the maximum; the API refuses the rest instead of
    ///     adjusting it.
    /// </summary>
    public static bool DaysAllowed(int? requested, long maxDays) => requested is not { } days || (days >= 1 && days <= MaxDays(maxDays));

    /// <summary>
    ///     Exact request stated in the code mail (key, arming request, actions, group, datacenters, duration), values sorted: the code
    ///     gives only that mandate.
    /// </summary>
    public static string Purpose(long tokenId, long? requestId, IEnumerable<string> gestures, string groupId, IEnumerable<string> datacenterIds, int days) =>
        string.Join('|', "mandate", tokenId.ToString(System.Globalization.CultureInfo.InvariantCulture),
            requestId?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "",
            string.Join(',', gestures.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)), groupId,
            string.Join(',', datacenterIds.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)),
            days.ToString(System.Globalization.CultureInfo.InvariantCulture));

    /// <summary>State at this moment: withdrawn, lapsed, ended, ending soon (reminder), or in progress.</summary>
    public static ApiTokenMandateState State(DateTimeOffset endsAt, DateTimeOffset? revokedAt, ApiTokenMandateFall? fall, DateTimeOffset now, int reminderDays) =>
        fall is not null ? ApiTokenMandateState.Fallen
        : revokedAt is not null ? ApiTokenMandateState.Withdrawn
        : now >= endsAt ? ApiTokenMandateState.Ended
        : endsAt - now <= TimeSpan.FromDays(Math.Max(0, reminderDays)) ? ApiTokenMandateState.EndingSoon
        : ApiTokenMandateState.Active;

    /// <summary>Days left, rounded up ("in 30 days"); 0 once the end has passed.</summary>
    public static int DaysLeft(DateTimeOffset endsAt, DateTimeOffset now) => endsAt <= now ? 0 : (int)Math.Ceiling((endsAt - now).TotalDays);

    /// <summary>
    ///     What the group contains, as rights: all functions on each of its objects where they apply (subgroups included); empty for
    ///     an unknown group.
    /// </summary>
    public static IReadOnlyList<AccessGrant> GroupGrants(IReadOnlyDictionary<string, ObjectGroupDto> groups, string groupId) =>
        groups.ContainsKey(groupId)
            ? AccessRules.Grants([new AssignmentDto { PrincipalId = "mandate", Profile = Profiles.AdminInfra, ScopeType = ScopeType.Group, ScopeId = groupId }],
                FunctionCatalog.DefaultRoleFunctions, groups)
            : [];

    /// <summary>Datacenters touched by the group (code to type in for each production one).</summary>
    public static IReadOnlyList<string> Datacenters(IEnumerable<AccessGrant> groupGrants) =>
        [.. groupGrants.Select(g => AccessRules.DatacenterOf(g.ScopeType, g.ScopeId)).OfType<string>().Distinct(StringComparer.Ordinal)];

    /// <summary>
    ///     Do these rights (the person's, or the key's) cover the function on everything the group opens for it? False if the group does not open
    ///     this function (a node group does not open starting a VM).
    /// </summary>
    public static bool CoversGroup(IReadOnlyCollection<AccessGrant> grants, string capability, IReadOnlyList<AccessGrant> groupGrants)
    {
        var inside = groupGrants.Where(g => g.Capability == capability).ToList();
        return inside.Count > 0
               && inside.All(g => AccessRules.Allows(grants, capability, g.ScopeType, g.ScopeId, AccessRules.DatacenterOf(g.ScopeType, g.ScopeId)));
    }

    /// <summary>First action that these rights do not cover on the whole group; null if they cover them all.</summary>
    public static string? FirstUncovered(IReadOnlyCollection<AccessGrant> grants, IEnumerable<string> gestures, IReadOnlyList<AccessGrant> groupGrants) =>
        gestures.FirstOrDefault(g => TokenArmingRules.Capability(g) is not { } capability || !CoversGroup(grants, capability, groupGrants));

    /// <summary>
    ///     Why the mandate lapses now (null: it holds). Inactive key; group gone; the person who gave it lacks one of the actions or lacks
    ///     arming on the whole group; the key (its limit today) lacks one of the actions on the whole group. <paramref name="what" />: the missing
    ///     action, or <see cref="ArmingLost" />.
    /// </summary>
    public static ApiTokenMandateFall? Fall(bool keyActive, IReadOnlyList<AccessGrant> groupGrants, IReadOnlyCollection<AccessGrant> giver,
        IReadOnlyCollection<AccessGrant> key, IReadOnlyList<string> gestures, out string? what)
    {
        what = null;
        if (!keyActive)
            return ApiTokenMandateFall.KeyRevoked;
        if (groupGrants.Count == 0)
            return ApiTokenMandateFall.GroupGone;
        if (FirstUncovered(giver, gestures, groupGrants) is { } lost)
        {
            what = lost;
            return ApiTokenMandateFall.GiverLost;
        }

        if (!CoversArming(giver, groupGrants))
        {
            what = ArmingLost;
            return ApiTokenMandateFall.GiverLost;
        }

        if (FirstUncovered(key, gestures, groupGrants) is { } narrowed)
        {
            what = narrowed;
            return ApiTokenMandateFall.KeyNarrowed;
        }

        return null;
    }

    /// <summary>
    ///     Groups to offer in the mandate window: those the person's arming covers in full, the rule that step 2 checks again
    ///     (without it, a group would be offered then refused).
    /// </summary>
    public static IEnumerable<string> OfferedGroups(IReadOnlyCollection<AccessGrant> person, IReadOnlyDictionary<string, ObjectGroupDto> groups,
        IEnumerable<string> candidates) =>
        candidates.Where(id => Offerable(person, groups, id));

    /// <summary>Can the group be the subject of a mandate from this person? Their arming covers the whole group.</summary>
    public static bool Offerable(IReadOnlyCollection<AccessGrant> person, IReadOnlyDictionary<string, ObjectGroupDto> groups, string groupId) =>
        CoversArming(person, GroupGrants(groups, groupId));

    /// <summary>The person's arming covers each datacenter, pool and VM of the group (the rule of "Allow").</summary>
    public static bool CoversArming(IReadOnlyCollection<AccessGrant> person, IReadOnlyList<AccessGrant> groupGrants) =>
        CoversGroup(person, Capabilities.Arming, groupGrants);

    /// <summary>
    ///     Does the mandate cover this action on this target? One of its actions; a VM of the group (its pool included); an action without a VM
    ///     (create, receive): the whole datacenter in the group.
    /// </summary>
    public static bool Covers(IReadOnlyCollection<string> gestures, IReadOnlyList<AccessGrant> groupGrants, string gesture, string datacenterId, int? vmId,
        string? pool) =>
        gestures.Contains(gesture, StringComparer.Ordinal)
        && TokenArmingRules.Capability(gesture) is { } capability
        && (vmId is { } id
            ? AccessRules.AllowsGuest(groupGrants, capability, datacenterId, id, pool)
            : AccessScope.Of(groupGrants, capability).CoversDatacenter(datacenterId));

    /// <summary>Actions offered: all those a key can request, except those that open root (<see cref="TokenArmingRules.OpensRoot" />), with those whose function the key has nowhere grayed out.</summary>
    public static IReadOnlyList<ApiTokenMandateGestureDto> Offered(IReadOnlyCollection<AccessGrant> key) =>
    [
        .. TokenArmingRules.Gestures.DistinctBy(g => g.Id).Where(g => !TokenArmingRules.OpensRoot(g.Id)).Select(g => new ApiTokenMandateGestureDto(g.Id, Title(g.Label),
            TokenArmingRules.Capability(g.Id) is { } capability && key.Any(k => k.Capability == capability)))
    ];

    /// <summary>Labels of the saved actions, in the current language (an action removed from the catalog keeps its identifier).</summary>
    public static IReadOnlyList<string> Labels(IEnumerable<string> gestures) => [.. gestures.Select(g => TokenArmingRules.FindGesture(g)?.Label is { } label ? Title(label) : g)];

    // Label endings written for "… of <VM>" (French and English): removed so that the action reads on its own.
    private static readonly HashSet<string> _TrailingWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "de", "du", "des", "à", "au", "aux", "sur", "dans", "vers", "la", "le", "les", "un", "une", "l'", "d'",
        "of", "to", "on", "in", "for", "from", "over", "the", "a", "an"
    };

    /// <summary>
    ///     Short and complete name of an action, for a mandate: the action label ("take a snapshot of") without its ending written to precede
    ///     the object, capitalized ("Take a snapshot").
    /// </summary>
    public static string Title(string label)
    {
        var text = Phrase(label);
        return text.Length == 0 ? text : char.ToUpper(text[0], CultureInfo.CurrentCulture) + text[1..];
    }

    /// <summary>The same action within a sentence ("may take a snapshot on dev"): without the ending written to precede the object, not capitalized.</summary>
    public static string Phrase(string label)
    {
        var words = label.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        while (words.Count > 1 && _TrailingWords.Contains(words[^1]))
            words.RemoveAt(words.Count - 1);
        return string.Join(' ', words);
    }

    /// <summary>"ci-deploy may do on its own: Start, Stop, on dev, until 14/12/2026, without asking for approval again. Each use is logged."</summary>
    public static string Sentence(string token, IEnumerable<string> gestures, string group, DateTimeOffset endsAt) =>
        string.Format(CultureInfo.CurrentCulture, Messages.Mandate_Sentence, token,
            string.Join(", ", gestures.Select(g => TokenArmingRules.FindGesture(g)?.Label is { } label ? Phrase(label) : g)), group,
            endsAt.ToLocalTime().ToString("d", CultureInfo.CurrentCulture));

    /// <summary>Reason a mandate lapsed, in one sentence ("You no longer have "clone" on dev: the mandate has lapsed.").</summary>
    public static string FallText(ApiTokenMandateFall fall, string? what, string group) => FallDetail(fall, what, group).Render();

    /// <summary>Same reason for the audit, later read in each person's language.</summary>
    public static AuditDetail FallDetail(ApiTokenMandateFall fall, string? what, string group)
    {
        var gesture = what == ArmingLost ? Messages.Mandate_Arming : TokenArmingRules.FindGesture(what)?.Label ?? what ?? "";
        return fall switch
        {
            ApiTokenMandateFall.KeyRevoked => AuditDetail.Of(nameof(Messages.Mandate_Fall_KeyRevoked)),
            ApiTokenMandateFall.Unsigned => AuditDetail.Of(nameof(Messages.Mandate_Fall_Unsigned)),
            ApiTokenMandateFall.GroupGone => AuditDetail.Of(nameof(Messages.Mandate_Fall_GroupGone)),
            ApiTokenMandateFall.KeyNarrowed => AuditDetail.Of(nameof(Messages.Mandate_Fall_KeyNarrowed), gesture, group),
            _ => AuditDetail.Of(nameof(Messages.Mandate_Fall_GiverLost), gesture, group)
        };
    }
}
