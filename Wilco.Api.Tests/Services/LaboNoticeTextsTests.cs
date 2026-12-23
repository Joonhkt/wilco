using Entities.Resources;

namespace Wilco.Api.Tests.Services;

[TestFixture]
public sealed class LaboNoticeTextsTests
{
    /// <summary>The "clean state without the RAM" notice also applies to a Linux VM: it does not name a system.</summary>
    [TestCase("fr-FR")]
    [TestCase("en-GB")]
    public void AgentSilentNotice_WhenRead_ShouldNotNameAnOperatingSystem(string culture)
    {
        using var _ = new CultureScope(culture);

        Assert.That(Messages.Labo_Notice_AgentSilent, Does.Not.Contain("Windows"));
    }
}
