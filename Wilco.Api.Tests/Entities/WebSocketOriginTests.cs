using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class WebSocketOriginTests
{
    [Test]
    public void Allows_WhenTheOriginIsAnotherSite_ShouldRefuse()
    {
        (string? origin, string host, bool allowed)[] table =
        [
            ("http://172.21.3.2:8080", "172.21.3.2:8080", true),
            ("https://wilco.example.com", "wilco.example.com", true),
            ("https://Wilco.Example.com", "wilco.example.com", true),
            (null, "wilco.example.com", true),
            ("https://attaquant.example", "wilco.example.com", false),
            ("http://172.21.3.2:8081", "172.21.3.2:8080", false),
            ("https://wilco.example.com.attaquant.example", "wilco.example.com", false),
            ("null", "wilco.example.com", false),
        ];
        var fautes = new List<string>();
        foreach (var (origin, host, allowed) in table)
            try { Allows_WhenTheOriginIsAnotherSite_ShouldRefuseCas(origin, host, allowed); }
            catch (Exception ecart) when (Scenarios.EstUneFaute(ecart)) { fautes.Add($"({origin}, {host}, {allowed}) : {ecart.Message}"); }
        Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
    }

    private static void Allows_WhenTheOriginIsAnotherSite_ShouldRefuseCas(string? origin, string host, bool allowed) =>
        Assert.That(WebSocketOrigin.Allows(origin, host), Is.EqualTo(allowed));
}
