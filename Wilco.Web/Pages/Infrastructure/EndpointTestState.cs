using Entities.Models;

namespace Wilco.Pages.Infrastructure;

/// <summary>
///     Connection test started from the Infrastructure page (Test button of a card or of the diagram panel): running while
///     <see cref="Result" /> is null, then its result and its time. Kept by the page, it follows the switch from the cards to the diagram.
/// </summary>
public sealed record EndpointTestState(ConnectionTestResult? Result, DateTimeOffset? At)
{
    public static EndpointTestState Running { get; } = new(null, null);

    public bool IsRunning => Result is null;
}
