using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Services.Connexion;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>Admin to notify: identifier ("user:…", "ldap:…", "oidc:…"), name, e-mail address if there is one.</summary>
internal sealed record AdminContact(string PrincipalId, string Name, string? Email);

/// <summary>
///     Application admins (manage rights on "all", not blocked): active accounts of the Permissions page and people who came through OpenID
///     or the directory, never a break-glass account; and an e-mail to each one through the configured mail system.
///     Without configured mail, nothing is sent (the audit is enough). Never fails: an e-mail that does not leave is noted in the notification log.
/// </summary>
internal sealed class AdminAlertService(
    IDbContextFactory<WilcoDbContext> contexts,
    IAccessResolver access,
    INotificationService notifications,
    IIntegrationStore integrations,
    ILogger<AdminAlertService> logger)
{
    public async Task<IReadOnlyList<AdminContact>> AdminsAsync(CancellationToken ct) =>
        [.. (await PeopleAsync(ct)).Where(p => AccessRules.Allows(p.Access.Grants, Capabilities.RightsManage, ScopeType.All, null)).Select(p => p.Person)];

    /// <summary>
    ///     All active people (accounts of the Permissions page and people who came through OpenID or the directory), with their computed rights; never
    ///     a blocked or break-glass account. Also used for the e-mails chosen in My account.
    /// </summary>
    public async Task<IReadOnlyList<(AdminContact Person, EffectiveAccessDto Access)>> PeopleAsync(CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var people = (await db.Users.AsNoTracking().Where(u => u.Enabled && !u.BreakGlass).Select(u => new { u.Id, u.DisplayName, u.Email }).ToListAsync(ct))
            .Select(u => new AdminContact(AccountRules.LocalPrefix + u.Id, u.DisplayName, u.Email))
            .Concat((await ExternalPeopleService.OfActiveSources(db).Select(p => new { p.Id, p.DisplayName, p.Email }).ToListAsync(ct))
                .Select(p => new AdminContact(p.Id, p.DisplayName, p.Email)))
            .ToList();
        var seen = new List<(AdminContact, EffectiveAccessDto)>();
        foreach (var person in people)
        {
            var effective = await access.PreviewAsync(person.PrincipalId, ct);
            if (effective is { Active: true, Blocked: false, BreakGlass: false })
                seen.Add((person, effective));
        }

        return seen;
    }

    /// <summary>
    ///     Mail address of a local account changed, whoever did it: the previous one is told, once the change is saved. The verified address
    ///     receives the temporary password of an admin, it never moves without its owner knowing.
    /// </summary>
    public Task TellPreviousAddressAsync(UserRow account, string? previous, AppUser author) =>
        string.IsNullOrWhiteSpace(previous) || string.Equals(previous, account.Email, StringComparison.OrdinalIgnoreCase)
            ? Task.CompletedTask
            : MailAsync([new AdminContact(AccountRules.LocalPrefix + account.Id, account.DisplayName, previous)],
                _ => new NotificationText(Messages.Account_EmailChanged_Mail_Subject, F(Messages.Account_EmailChanged_Mail_Body, account.Login, author.Email)),
                _ => null, author, CancellationToken.None);

    /// <summary>Is the mail system configured and active?</summary>
    public async Task<bool> MailReadyAsync(CancellationToken ct) => (await integrations.GetAsync(IntegrationType.Smtp, ct)).IsReady;

    /// <summary>
    ///     E-mail to each admin who has an address, in their language (<paramref name="compose" /> is called in it); <paramref name="hidden" />:
    ///     secret of the message (personal link), masked in the log. Number of e-mails sent.
    /// </summary>
    public async Task<int> MailAsync(IEnumerable<AdminContact> admins, Func<AdminContact, NotificationText> compose, Func<AdminContact, NotificationLink?> link,
        AppUser author, CancellationToken ct, Func<AdminContact, string?>? hidden = null)
    {
        try
        {
            if (!await MailReadyAsync(ct))
                return 0;
            var sent = 0;
            foreach (var admin in admins.Where(a => !string.IsNullOrWhiteSpace(a.Email)))
            {
                var result = await notifications.SendToUserAsync(admin.Email, () => compose(admin), link(admin), author, hidden?.Invoke(admin));
                if (result.Status == NotificationStatus.Sent)
                    sent++;
            }

            return sent;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Mail aux admins impossible");
            return 0;
        }
    }
}
