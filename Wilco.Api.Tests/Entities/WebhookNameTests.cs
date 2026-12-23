using Entities.Models;
using Entities.Resources;
using Entities.Validation;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class WebhookNameTests
{
    private static WebhookRequest Request(string name) => new() { Name = name, Format = WebhookFormat.Json, Url = "https://hooks.example.net/a" };

    [TestCase("a‮b")]
    [TestCase("a​b")]
    [TestCase("a⁦b")]
    [TestCase("a\u0007b")]
    public void Validate_WhenTheNameHidesCharacters_ShouldRefuse(string name) =>
        Assert.That(WebhookValidator.Validate(Request(name), null), Is.EqualTo(Messages.Validation_Webhook_NameHidden));

    [Test]
    public void Validate_WhenTheNameIsPlain_ShouldAccept() =>
        Assert.That(WebhookValidator.Validate(Request("Équipe astreinte 24/7 👨‍👩‍👧"), null), Is.Null);

    [Test]
    public void NameTaken_WhenAnotherWebhookHasTheNameIgnoringCase_ShouldBeTrueButNotForItself()
    {
        var all = new[] { new WebhookDto { Id = "1", Name = "Astreinte" }, new WebhookDto { Id = "2", Name = "Autre" } };
        Assert.Multiple(() =>
        {
            Assert.That(WebhookValidator.NameTaken(all, null, " astreinte "), Is.True);
            Assert.That(WebhookValidator.NameTaken(all, "2", "ASTREINTE"), Is.True);
            Assert.That(WebhookValidator.NameTaken(all, "1", "Astreinte"), Is.False);
            Assert.That(WebhookValidator.NameTaken(all, null, "Nouveau"), Is.False);
        });
    }
}
