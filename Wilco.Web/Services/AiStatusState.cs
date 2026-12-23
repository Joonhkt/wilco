using Entities.Interfaces;

namespace Wilco.Services;

/// <summary>
///     AI available (enabled and key found): read once per circuit, when the first log is opened, so that each "Explain" (logs,
///     failed tasks) does not read the state again. An unreadable answer is not kept (new attempt at the next need).
/// </summary>
internal sealed class AiStatusState(IProxmoxApiClient api)
{
    private bool? _Available;

    public async Task<bool> IsAvailableAsync()
    {
        if (_Available is { } known)
            return known;
        var response = await api.GetAiStatusAsync();
        if (!response.Success)
            return false;
        _Available = response.Data?.Available == true;
        return _Available.Value;
    }
}
