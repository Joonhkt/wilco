namespace Entities.Models;

/// <summary>Operations launched on clients from the application on a given day: updates, others.</summary>
public sealed record ClientRunDayDto(DateOnly Day, int Update, int Other)
{
    public int Total => Update + Other;
}

/// <summary>Availability of a client day by day (the worst of its services, null without a reading), from the oldest to today.</summary>
public sealed record ClientDaysDto(string Code, string Name, IReadOnlyList<double?> Days);

/// <summary>
///     Support dashboard: operations launched per day (14 days) and daily availability (days kept, Settings) of each client the caller sees
///     in full.
/// </summary>
public sealed record ClientsSupportDto
{
    public IReadOnlyList<ClientRunDayDto> Runs { get; init; } = [];
    public IReadOnlyList<ClientDaysDto> Clients { get; init; } = [];
}
