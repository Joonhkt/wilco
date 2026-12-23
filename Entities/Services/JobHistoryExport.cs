using Entities.Models;

namespace Entities.Services;

/// <summary>Reading of all the pages of a job history for the CSV export: a failed page never gives a truncated file.</summary>
public static class JobHistoryExport
{
    /// <summary>
    ///     Pages read one after another up to the last one. A failed page stops everything: no lines (null) and the error, never only
    ///     the pages already read presented as "all the lines".
    /// </summary>
    public static async Task<(IReadOnlyList<JobSummaryDto>? Rows, ErrorDetail? Error)> AllAsync(Func<int, Task<ApiResponse<JobPage>>> readPage)
    {
        ArgumentNullException.ThrowIfNull(readPage);
        var all = new List<JobSummaryDto>();
        for (var page = 1; ; page++)
        {
            var response = await readPage(page);
            if (response.Data is not { } data)
                return (null, response.Error ?? new ErrorDetail { Code = ApiErrorCodes.InternalError, Message = "" });
            all.AddRange(data.Items);
            if (data.Items.Count == 0 || page >= data.PageCount)
                return (all, null);
        }
    }
}
