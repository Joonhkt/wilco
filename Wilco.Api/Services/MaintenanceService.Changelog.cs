using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Exceptions;

namespace Wilco.Api.Services;

internal sealed partial class MaintenanceService
{
    public async Task<PackageChangelogDto> ChangelogAsync(string datacenterId, string node, string package, string? version, CancellationToken ct)
    {
        if (!PackageDigestRules.IsPackageName(package) || !PackageDigestRules.IsVersion(version))
            throw ApiException.Validation(Messages.Packages_InvalidName);
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        if ((await inventory.GetNodesAsync(datacenter, ct)).All(n => n.Name != node))
            throw ApiException.NotFound(string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Maintenance_NodeNotFound, node, datacenter.Name));
        var query = $"nodes/{Uri.EscapeDataString(node)}/apt/changelog?name={Uri.EscapeDataString(package)}"
                    + (version is null ? "" : $"&version={Uri.EscapeDataString(version)}");
        var text = await clients.CreateReader(datacenter).GetAsync<string>(query, ct: ct);
        var excerpt = PackageDigestRules.Excerpt(text, (int)settings.GetInteger(MaintenanceSettings.ChangelogLines));
        return new PackageChangelogDto { Package = package, Version = version, Excerpt = excerpt, Cves = PackageDigestRules.Cves(excerpt) };
    }
}
