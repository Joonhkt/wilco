using Entities.Interfaces;
using Entities.Models;
using Entities.Services;

namespace Wilco.Services;

/// <summary>
///     What the person hides from the "in progress" lists (home widget, Operations menu, My tasks), read once per circuit and kept up to
///     date on each choice: all the components filter with the same <see cref="Hiding" />, and redraw on <see cref="Changed" />.
/// </summary>
internal sealed class HiddenOperationsState(IProxmoxApiClient api)
{
    private Task<MyHiddenOperationsDto?>? _Read;

    /// <summary>The person's choices; the kinds hidden by default as long as the read has not answered.</summary>
    public OperationHiding Hiding { get; private set; } = OperationHiding.Default;

    public event Action? Changed;

    /// <summary>Reads the choices once (the following calls wait for the same read); returns what the page has read.</summary>
    public async Task<MyHiddenOperationsDto?> EnsureAsync()
    {
        var read = _Read ??= ReadAsync();
        var dto = await read;
        // Read without an answer (API unavailable, refusal): the next one reads again instead of keeping the kinds hidden by default.
        if (dto is null && ReferenceEquals(_Read, read))
            _Read = null;
        return dto;
    }

    private async Task<MyHiddenOperationsDto?> ReadAsync()
    {
        var dto = (await api.GetMyHiddenOperationsAsync()).Data;
        Apply(dto);
        return dto;
    }

    /// <summary>Hides (or shows again) a kind (<paramref name="kind" />) or an operation (<paramref name="operation" />); false if the API refuses.</summary>
    public async Task<bool> SetAsync(string? kind, string? operation, bool hidden)
    {
        var response = await api.SetMyHiddenOperationAsync(kind, operation, hidden);
        if (response.Data is not { } dto)
            return false;
        _Read = Task.FromResult<MyHiddenOperationsDto?>(dto);
        Apply(dto);
        return true;
    }

    private void Apply(MyHiddenOperationsDto? dto)
    {
        if (dto is null)
            return;
        var rows = dto.Kinds.Select(k => new HiddenOperationRow(OperationHiding.KindKey(k), true))
            .Concat(dto.DefaultKinds.Where(k => !dto.Kinds.Contains(k)).Select(k => new HiddenOperationRow(OperationHiding.KindKey(k), false)))
            .Concat(dto.Operations.Select(o => new HiddenOperationRow(OperationHiding.OneKey(o), true)));
        Hiding = OperationHiding.From(rows);
        Changed?.Invoke();
    }
}
