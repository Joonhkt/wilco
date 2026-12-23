using Entities.Settings;

namespace Wilco.Api.Tests.Entities;

/// <summary>Settings of the VM services: those a non-administrator screen reads are public.</summary>
[TestFixture]
public sealed class ServicesSettingsTests
{
    [Test]
    public void Refresh_ShouldBePublic() =>
        Assert.Multiple(() =>
        {
            Assert.That(ServicesSettings.RefreshHours.Public, Is.True, "la page Services affiche l'intervalle de relecture à tous");
            Assert.That(ServicesSettings.IdlePollSeconds.Public, Is.True, "la page Services relit l'avancement à cet intervalle chez tous");
        });
}
