using System.Text.Json;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Expiry of the API token of a datacenter.</summary>
[TestFixture]
public sealed class TokenExpiryRulesTests
{
    private static readonly DateTimeOffset _Now = new(2026, 11, 1, 12, 0, 0, TimeSpan.Zero);

    private static JsonElement Json(string text)
    {
        using var document = JsonDocument.Parse(text);
        return document.RootElement.Clone();
    }

    [Test]
    public void Parse_WhenFullTokenId_ShouldSplitUserAndName() =>
        Assert.That(TokenExpiryRules.Parse("wilco@pve!wilco"), Is.EqualTo(("wilco@pve", "wilco")));

    [TestCase(null)]
    [TestCase("")]
    [TestCase("wilco@pve")]
    [TestCase("wilco!x")]
    [TestCase("wilco@pve!")]
    public void Parse_WhenNotATokenId_ShouldBeNull(string? tokenId) => Assert.That(TokenExpiryRules.Parse(tokenId), Is.Null);

    [Test]
    public void Expiry_WhenExpireIsSet_ShouldGiveTheDate() =>
        Assert.That(TokenExpiryRules.Expiry(Json($$"""{"expire":{{_Now.AddDays(5).ToUnixTimeSeconds()}},"privsep":1}""")), Is.EqualTo(_Now.AddDays(5)));

    [TestCase("""{"expire":0}""")]
    [TestCase("""{"privsep":1}""")]
    [TestCase("""[]""")]
    public void Expiry_WhenNoExpiration_ShouldBeNull(string json) => Assert.That(TokenExpiryRules.Expiry(Json(json)), Is.Null);

    [Test]
    public void Soon_WhenUnderTheThreshold_ShouldBeTrue()
    {
        Assert.Multiple(() =>
        {
            Assert.That(TokenExpiryRules.Soon(_Now.AddDays(13), _Now, 14), Is.True);
            Assert.That(TokenExpiryRules.Soon(_Now.AddDays(15), _Now, 14), Is.False);
            Assert.That(TokenExpiryRules.Soon(_Now.AddDays(-1), _Now, 14), Is.True);
        });
    }
}
