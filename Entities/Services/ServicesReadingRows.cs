using Entities.Models;

namespace Entities.Services;

/// <summary>A row of the "Reading" view of Reports › Services: a VM or a container, read or stopped, and what its reading says.</summary>
public sealed record ServicesReadingRow(string DatacenterId, string DatacenterName, int VmId, string Name, GuestType Type, string? OsType, GuestServicesDto? Read,
    GuestReading Reading, string? OsLabel = null);

/// <summary>Rows of the "Reading" view: pure core, tested.</summary>
public static class ServicesReadingRows
{
    /// <summary>
    ///     One row per VM or container: the read ones from the services store (nothing more asked of Proxmox), the reading redone on demand taking
    ///     their place, then the stopped ones.
    /// </summary>
    public static List<ServicesReadingRow> Of(IReadOnlyList<DatacenterServicesDto> shown, IReadOnlyDictionary<(string DatacenterId, int VmId), GuestServicesDto> refreshed)
    {
        var rows = new List<ServicesReadingRow>();
        foreach (var dc in shown)
        {
            foreach (var stored in dc.Guests)
            {
                var read = refreshed.GetValueOrDefault((dc.DatacenterId, stored.VmId)) ?? stored;
                rows.Add(new ServicesReadingRow(dc.DatacenterId, dc.DatacenterName, stored.VmId, stored.Name, stored.Type, stored.OsType, read,
                    ServiceReadingRules.Of(read with { Type = stored.Type }), stored.OsLabel));
            }

            rows.AddRange(dc.Stopped.Select(s => new ServicesReadingRow(dc.DatacenterId, dc.DatacenterName, s.VmId, s.Name, s.Type, s.OsType, null,
                ServiceReadingRules.OfStopped(), s.OsLabel)));
        }

        return rows;
    }
}
