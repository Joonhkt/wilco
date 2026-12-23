using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Wilco.Api.Data;

namespace Wilco.Api.Services;

/// <summary>Reports in the database: a run of a report not written to the database is shown by Health until the next successful write.</summary>
internal sealed partial class HealthService
{
    /// <summary>A single item for the whole application, carried by the first block (like the stopped schedules).</summary>
    private async Task CheckReportHistoryAsync(DatacenterRecord dc, AddFinding add, CancellationToken ct)
    {
        if (reportHistory?.LastFailure is not { } failure)
            return;
        if (!HealthResults.IsFirst(await datacenters.GetAllAsync(ct), dc))
            return;
        add(new(HealthCheckIds.ReportHistoryFailed), HealthSeverity.Warning, () => Messages.Sante_Category_WilcoState,
            () => string.Format(CultureInfo.CurrentCulture, Messages.Health_ReportHistoryFailed, Entities.Services.DisplayFormat.DateTimeMinutes(failure.At)),
            () => string.Format(CultureInfo.CurrentCulture, Messages.Health_ReportHistoryFailed_Detail, failure.Error), "/reports");
    }
}
