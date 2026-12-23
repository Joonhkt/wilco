using System.Reflection;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Controllers;

namespace Wilco.Api.Tests.Auth;

/// <summary>
///     "Test without changing anything" (node and cluster) empties the inventory cache and reads the whole datacenter again; a
///     read-only account must not be able to chain it at the "standard" rate.
/// </summary>
[TestFixture]
public sealed class MaintenanceSimulateRateLimitTests
{
    [TestCase(nameof(MaintenanceController.SimulateAsync))]
    [TestCase(nameof(MaintenanceController.SimulateClusterAsync))]
    public void Simulate_WhenCalled_ShouldUseTheBulkPolicyLikeThePreview(string action)
    {
        var method = typeof(MaintenanceController).GetMethod(action)!;

        Assert.That(method.GetCustomAttribute<EnableRateLimitingAttribute>()?.PolicyName, Is.EqualTo("bulk"));
    }
}
