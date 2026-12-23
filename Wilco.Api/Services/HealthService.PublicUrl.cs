using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Data;

namespace Wilco.Api.Services;

/// <summary>"Public address not set" check.</summary>
internal sealed partial class HealthService
{
    /// <summary>
    ///     Without <c>PUBLIC_URL</c>, mails, Teams cards and tickets go without a link or an Open button. A single item for the whole application,
    ///     carried by the first block like Gatus, and only if a notification system is configured (otherwise nothing is sent, nothing to report).
    /// </summary>
    private async Task CheckPublicUrlAsync(DatacenterRecord dc, List<HealthFindingDto> findings, CancellationToken ct)
    {
        if (publicAddress is null || !string.IsNullOrWhiteSpace(publicAddress.Url))
            return;
        if (!HealthResults.IsFirst(await datacenters.GetAllAsync(ct), dc) || (await notificationRules.ConfiguredAsync(ct)).Count == 0)
            return;
        findings.Add(HealthTexts.InEachLanguage(() => new HealthFindingDto
        {
            Severity = HealthSeverity.Warning, Check = HealthCheckIds.PublicUrlMissing, Category = Messages.Sante_Category_Notifications,
            Title = Messages.Health_PublicUrl_Missing, Detail = Messages.Health_PublicUrl_Missing_Detail, Link = PublicAddressRules.SettingsLink
        }));
    }
}
