using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Data;

namespace Wilco.Api.Services;

/// <summary>"Open Traefik API" check: one warning per proxy whose API answers without a password, with the steps to follow.</summary>
internal sealed partial class HealthService
{
    /// <summary>A single set of items for the whole application, carried by the first block like Gatus and the interface certificate.</summary>
    private async Task CheckReverseProxyApiAsync(DatacenterRecord dc, List<HealthFindingDto> findings, CancellationToken ct)
    {
        if (reverseProxies is null)
            return;
        if (!HealthResults.IsFirst(await datacenters.GetAllAsync(ct), dc))
            return;
        foreach (var reading in (await reverseProxies.GetSystemReadingsAsync(ct)).Where(r => r.ApiOpen))
        {
            var name = reading.Proxy.Name;
            findings.Add(HealthTexts.InEachLanguage(() => new HealthFindingDto
            {
                Severity = HealthSeverity.Warning, Check = HealthCheckIds.ReverseProxyApiOpen, Subject = reading.Proxy.Id, Category = Messages.Sante_Category_ReverseProxy,
                Title = string.Format(CultureInfo.CurrentCulture, Messages.Health_ReverseProxyApiOpen, name), Detail = Messages.Health_ReverseProxyApiOpen_Detail,
                Link = "/reverse-proxy"
            }));
        }
    }
}
