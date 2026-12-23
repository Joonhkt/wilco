using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Modules.Journaux;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>Module contributions registered automatically by the application, without a line per module.</summary>
[TestFixture]
public sealed class ModuleContributionsIntegrationTests
{
    [Test]
    public async Task HealthContributions_WhenTheApiStarts_ShouldIncludeEachModuleCheckOnce()
    {
        await using var factory = new ApiFactory();
        var contributions = factory.Services.GetServices<IHealthContribution>().Select(c => c.GetType()).ToList();

        Assert.Multiple(() =>
        {
            Assert.That(contributions, Does.Contain(typeof(LogAlertHealthContribution)));
            Assert.That(contributions, Is.Unique);
        });
    }
}
