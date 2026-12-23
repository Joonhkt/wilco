using Entities.Interfaces;

namespace Wilco.Pages.Reports;

/// <summary>What the capacity inputs (target CPU, reference) need: the datacenter, the period read and the new reading of the report.</summary>
public sealed record LoadCapacityEdit(string DatacenterId, string Timeframe, string Cf, IProxmoxApiClient Api, Func<Task> ReloadAsync);
