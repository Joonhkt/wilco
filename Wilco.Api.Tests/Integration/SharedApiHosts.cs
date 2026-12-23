namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Test hosts of an integration class, shared between its tests (one ASP.NET host and one database per configuration, instead of one per
///     test): <see cref="GetAsync" /> returns the host of the requested configuration, started once then reset
///     (<see cref="ApiFactory.ResetAsync" />) on each request. To be put in a field of the class (default NUnit life cycle: a single
///     instance), the tests of the class run one after the other (no <c>[Parallelizable]</c> on its tests), and <see cref="DisposeAsync" /> in
///     the <c>[OneTimeTearDown]</c>.
/// </summary>
/// <param name="clock">API clock of each host (<see cref="ApiFactory.Clock" />); null: the real time.</param>
internal sealed class SharedApiHosts(TimeProvider? clock = null) : IAsyncDisposable
{
    private readonly Dictionary<string, ApiFactory> _Hosts = [];

    /// <summary>Host of this configuration (roles of the Dev mode user, added settings), restored to its starting state.</summary>
    public async Task<ApiFactory> GetAsync(string roles = "DevOps", IReadOnlyDictionary<string, string>? settings = null)
    {
        var key = roles + "|" + string.Join(";", (settings ?? new Dictionary<string, string>()).OrderBy(p => p.Key, StringComparer.Ordinal)
            .Select(p => p.Key + "=" + p.Value));
        if (!_Hosts.TryGetValue(key, out var host))
            _Hosts[key] = host = new ApiFactory(roles, settings) { Clock = clock };
        await host.ResetAsync();
        return host;
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var host in _Hosts.Values)
            await host.DisposeAsync();
        _Hosts.Clear();
    }
}
