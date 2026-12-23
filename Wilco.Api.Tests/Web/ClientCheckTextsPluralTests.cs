extern alias WilcoWeb;

using Entities.Models;
using ClientCheckTexts = WilcoWeb::Wilco.Pages.Clients.ClientCheckTexts;

namespace Wilco.Api.Tests.Web;

/// <summary>Sentence of a client's VPN check: the plural follows the language (zero is plural in English, singular in French).</summary>
[TestFixture]
public sealed class ClientCheckTextsPluralTests
{
    private static ClientVpnDto Vpn(int received) => new() { State = ClientVpnState.PingFailed, PingTarget = "192.0.2.10", PingSent = 4, PingReceived = received };

    [TestCase(0, "0 answers out of 4")]
    [TestCase(1, "1 answer out of 4")]
    [TestCase(3, "3 answers out of 4")]
    public void VpnText_WhenEnglish_ShouldAgreeAnswers(int received, string expected)
    {
        using var _ = new CultureScope("en-GB");

        Assert.That(ClientCheckTexts.VpnText(Vpn(received)), Does.Contain(expected));
    }

    [TestCase(0, "0 réponse sur 4")]
    [TestCase(1, "1 réponse sur 4")]
    [TestCase(3, "3 réponses sur 4")]
    public void VpnText_WhenFrench_ShouldKeepZeroAndOneSingular(int received, string expected)
    {
        using var _ = new CultureScope("fr-FR");

        Assert.That(ClientCheckTexts.VpnText(Vpn(received)), Does.Contain(expected));
    }
}
