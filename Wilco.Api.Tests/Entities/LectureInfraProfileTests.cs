using Entities.Constants;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     The Lab's permanent "Infra read-only" account is only useful for testing rights if it stays read-only; this test keeps the built-in profile
///     (no write function, not even by implication) so that the account does not become an operator without anyone seeing it.
/// </summary>
[TestFixture]
public sealed class LectureInfraProfileTests
{
    [Test]
    public void BuiltIn_WhenLectureInfraIsExpanded_ShouldReadInfrastructureAndPbsButNeverWrite()
    {
        var expanded = FunctionCatalog.Expand(FunctionCatalog.DefaultFunctions(Profiles.LectureInfra));
        var forbidden = new[]
        {
            Capabilities.VmPower, Capabilities.VmConsole, Capabilities.VmSnapshots, Capabilities.VmBackups, Capabilities.ClientsOperate,
            Capabilities.ClientsDeploy, Capabilities.ClientsDestroy, Capabilities.LaboUse
        };

        Assert.Multiple(() =>
        {
            Assert.That(expanded, Does.Contain(Capabilities.Infrastructure).And.Contain(Capabilities.Pbs));
            foreach (var capability in forbidden)
                Assert.That(expanded, Does.Not.Contain(capability), capability);
            Assert.That(FunctionCatalog.BuiltIn(Profiles.LectureInfra)?.Locked, Is.Not.True, "profil réglable, mais ce test dit son défaut");
        });
    }
}
