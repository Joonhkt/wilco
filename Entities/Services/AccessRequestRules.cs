using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Access request: a person
///     coming through OpenID or the directory who lands in a linked group that would make them admin (sign-in, Entra groups read again) does not
///     silently become one. The group is held back and a request waits for another admin, like an admin given in the Rights page (same admin rule:
///     "Permissions and accounts" on everything). The other groups go through right away, as before.
/// </summary>
public static class AccessRequestRules
{
    /// <summary>
    ///     Groups that arrive (in <paramref name="newKeys" />, not in <paramref name="oldKeys" />) and that would each make admin a person
    ///     who is not one: they are held back. Nothing is held back if the person is already admin, or if there is no other admin to accept
    ///     (first launch: the admin arrives right away, recorded as "New administrator" as before).
    /// </summary>
    public static IReadOnlyList<string> HeldKeys(AdminSnapshot before, string personId, string personName, IReadOnlyCollection<string> oldKeys,
        IReadOnlyCollection<string> newKeys)
    {
        ArgumentNullException.ThrowIfNull(before);
        var was = before.WithGroupKeys(personId, personName, oldKeys);
        if (AdminLossRules.IsAdmin(was, personId) || !AdminLossRules.Admins(was).Any(a => !string.Equals(a.Id, personId, StringComparison.Ordinal)))
            return [];
        return
        [
            .. newKeys.Where(k => !oldKeys.Contains(k, StringComparer.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase)
                .Where(k => AdminLossRules.IsAdmin(was.WithGroupKeys(personId, personName, [.. oldKeys, k]), personId))
        ];
    }

    /// <summary>
    ///     Is a new request needed for this held-back group? <paramref name="previous" />: the requests already made for this person and this
    ///     group, and whether they have left the group since. No if a request is pending; no after a refusal as long as they stay in the group (otherwise
    ///     each sign-in or new read would request it again); after an expiry, only a new sign-in of the person or an admin's "Refresh"
    ///     requests again (the background read does not remind the admins every day).
    /// </summary>
    public static bool ShouldRequest(IEnumerable<(AdminRevocationStatus Status, bool Left)> previous, bool signIn)
    {
        ArgumentNullException.ThrowIfNull(previous);
        return !previous.Any(p => p.Status == AdminRevocationStatus.Pending
                                  || (!p.Left && (p.Status is AdminRevocationStatus.Refused or AdminRevocationStatus.Cancelled
                                                  || (p.Status == AdminRevocationStatus.Expired && !signIn))));
    }

    /// <summary>
    ///     Expired mail link of an access request: the request
    ///     is still waiting in the bell and in Rights, where a new code is given; only the one-click link of the mail is refused after <paramref name="linkEnd" />.
    /// </summary>
    public static bool LinkExpired(bool accessRequest, bool pending, DateTimeOffset linkEnd, DateTimeOffset now) => accessRequest && pending && linkEnd <= now;

    /// <summary>
    ///     Answer carried by the address: it opens the window that asks to confirm; accepting an access request has none (its code entry may accept
    ///     at once), so the address only highlights the request and the person clicks "Accept" on it.
    /// </summary>
    public static bool AnswersFromAddress(AdminGesture gesture, string? answer) => answer switch
    {
        "accept" => gesture != AdminGesture.GroupArrival,
        "refuse" => true,
        _ => false
    };

    /// <summary>Rights page opened on the request, with the answer chosen from the notification (sign-in required, another admin).</summary>
    public static string LinkPath(string requestId, bool? accept = null) =>
        "/rights?request=" + Uri.EscapeDataString(requestId) + (accept is null ? "" : accept.Value ? "&answer=accept" : "&answer=refuse");
}
