using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Sign-in page with a provider: the local form unfolds after a refusal that concerns it.</summary>
[TestFixture]
public sealed class LoginPageTests
{
    [Test]
    public void FormOpen_WhenErrorIsLockedIp_ShouldOpenLocalForm() =>
        Assert.Multiple(() =>
        {
            Assert.That(LocalLoginRules.FormOpen(1, "locked-ip"), Is.True, "adresse bloquée : comme un compte bloqué");
            Assert.That(LocalLoginRules.FormOpen(1, "locked"), Is.True);
            Assert.That(LocalLoginRules.FormOpen(1, null), Is.False, "fournisseur sans erreur : replié");
            Assert.That(LocalLoginRules.FormOpen(0, null), Is.True, "sans fournisseur : toujours ouvert");
        });
}
