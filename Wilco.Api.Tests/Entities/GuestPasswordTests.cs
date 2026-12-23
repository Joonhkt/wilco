using Entities.Models;
using Entities.Validation;

namespace Wilco.Api.Tests.Entities;

/// <summary>Password of a VM account through the QEMU agent, validated on both sides, never written in clear.</summary>
[TestFixture]
public sealed class GuestPasswordTests
{
    [TestCase("root", "s3cret!")]
    [TestCase("Administrateur", "Un mot de passe long")]
    [TestCase("DOMAINE\\jdoe", "12345")]
    public void GuestPassword_WhenAccountAndPasswordAreValid_ShouldAccept(string user, string password) =>
        Assert.That(ProxmoxValidator.GuestPassword(new GuestPasswordRequest { Username = user, Password = password }), Is.Null);

    [TestCase("", "s3cret!")]
    [TestCase("ro ot", "s3cret!")]
    [TestCase("root\n", "s3cret!")]
    [TestCase("root:x", "s3cret!")]
    public void GuestPassword_WhenAccountIsInvalid_ShouldRefuse(string user, string password) =>
        Assert.That(ProxmoxValidator.GuestPassword(new GuestPasswordRequest { Username = user, Password = password }), Is.EqualTo("Compte : un nom sans espace, 64 caractères au plus."));

    [TestCase("1234")]
    [TestCase("")]
    [TestCase("abc\u0000def")]
    public void GuestPassword_WhenPasswordIsTooShortOrHasControlCharacters_ShouldRefuse(string password) =>
        Assert.That(ProxmoxValidator.GuestPassword(new GuestPasswordRequest { Username = "root", Password = password }), Is.EqualTo("Mot de passe : de 5 à 1024 caractères."));

    [Test]
    public void ToString_WhenRequestIsLogged_ShouldNeverShowThePassword()
    {
        var text = new GuestPasswordRequest { Username = "root", Password = "TopSecret42" }.ToString();
        Assert.That(text, Does.Not.Contain("TopSecret42"));
        Assert.That(text, Does.Contain("root"));
    }
}
