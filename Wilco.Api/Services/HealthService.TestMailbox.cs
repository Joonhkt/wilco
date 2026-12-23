using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Data;

namespace Wilco.Api.Services;

/// <summary>"Mail: test box" information (Mailpit, MailHog).</summary>
internal sealed partial class HealthService
{
    /// <summary>
    ///     The active mail setup points to a test box (Mailpit, MailHog): the mails stay there, nothing leaves. An information, not a
    ///     warning (it is intentional on a test installation); a single item for the whole application, carried by the first block like Gatus.
    /// </summary>
    private async Task CheckTestMailboxAsync(DatacenterRecord dc, List<HealthFindingDto> findings, CancellationToken ct)
    {
        if (testMailbox is null)
            return;
        if (!HealthResults.IsFirst(await datacenters.GetAllAsync(ct), dc) || await testMailbox.ForConfiguredMailAsync(ct) is not { } box)
            return;
        findings.Add(HealthTexts.InEachLanguage(() => new HealthFindingDto
        {
            Severity = HealthSeverity.Info, Check = HealthCheckIds.TestMailbox, Category = Messages.Sante_Category_Notifications,
            Title = Messages.Health_TestMailbox, Detail = string.Format(CultureInfo.CurrentCulture, Messages.Health_TestMailbox_Detail, box.Url, box.Name)
        }));
    }
}
