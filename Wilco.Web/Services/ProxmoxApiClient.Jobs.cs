using System.Globalization;
using Entities.Models;

namespace Wilco.Services;

public sealed partial class ProxmoxApiClient
{
    // --- Job history (in the database) ---

    public Task<ApiResponse<JobPage>> GetJobHistoryAsync(JobQuery query, CancellationToken ct = default) =>
        GetAsync<JobPage>("/jobs/history" + JobQueryString(query), ct);

    private static string JobQueryString(JobQuery query)
    {
        var parts = new List<string>();

        void Add(string key, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value))
                parts.Add($"{key}={E(value)}");
        }

        Add("tool", query.Tool);
        Add("state", query.State?.ToString());
        Add("requestedBy", query.RequestedBy);
        Add("datacenterId", query.DatacenterId);
        // Multiple-choice filters: one repeated parameter per checked value.
        foreach (var tool in query.Tools ?? [])
            Add("tools", tool);
        foreach (var state in query.States ?? [])
            Add("states", state.ToString());
        foreach (var datacenter in query.DatacenterIds ?? [])
            Add("datacenterIds", datacenter);
        Add("from", query.From?.ToString("O", CultureInfo.InvariantCulture));
        Add("to", query.To?.ToString("O", CultureInfo.InvariantCulture));
        Add("search", query.Search);
        if (query.IncludeReads)
            Add("includeReads", "true");
        Add("page", query.Page.ToString(CultureInfo.InvariantCulture));
        Add("pageSize", query.PageSize.ToString(CultureInfo.InvariantCulture));
        return "?" + string.Join("&", parts);
    }
}
