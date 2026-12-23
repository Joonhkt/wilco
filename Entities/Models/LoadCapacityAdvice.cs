namespace Entities.Models;

/// <summary>
///     "Ask the AI" on a capacity tile of the Load report: a cluster (datacenter) and an axis. The server rereads the
///     report, nothing from the client is sent as is to the AI.
/// </summary>
public sealed record AiCapacityAdviceRequest
{
    public string Datacenter { get; init; } = "";
    public string Timeframe { get; init; } = "month";
    public string Cf { get; init; } = "MAX";
    public LoadAxis Axis { get; init; }
}

/// <summary>AI opinion on the capacity of an axis: a few short lines; refusal: <see cref="Refused" /> and no line.</summary>
public sealed record AiCapacityAdviceDto
{
    public DateTimeOffset GeneratedAt { get; init; }
    public bool Refused { get; init; }
    public IReadOnlyList<string> Items { get; init; } = [];
}
