using Entities.Interfaces;
using Entities.Models;
using Entities.Services;

namespace Wilco.Services;

/// <summary>
///     Position of the person's bulk actions bar, read once per circuit: at the bottom (by default) or at the top, under the page
///     header. My account changes it for all the bars (Inventory, Docker, Vulnerabilities, PBS, scheduler).
/// </summary>
public sealed class BulkBarPlacement(IProxmoxApiClient api)
{
    private Task<MyBulkBarDto?>? _Load;

    /// <summary>True when the bar goes at the top; a failed read leaves it at the bottom.</summary>
    public async Task<bool> IsTopAsync() => (await (_Load ??= LoadAsync()))?.Effective == BulkBarPositions.Top;

    /// <summary>Choice saved in My account: the following bars follow it without reading the API again.</summary>
    public void Remember(MyBulkBarDto placement) => _Load = Task.FromResult<MyBulkBarDto?>(placement);

    private async Task<MyBulkBarDto?> LoadAsync()
    {
        var response = await api.GetMyBulkBarAsync();
        if (response is { Success: true, Data: { } data })
            return data;
        // Failure: read again at the next bar rather than kept at the bottom for the whole circuit.
        _Load = null;
        return null;
    }
}
