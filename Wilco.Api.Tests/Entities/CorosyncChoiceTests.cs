using Entities.Services;
using Entities.Validation;

namespace Wilco.Api.Tests.Entities;

/// <summary>"Add the link" dialog: choice sent back to the API and address of each node validated (front and API).</summary>
[TestFixture]
public sealed class CorosyncChoiceTests
{
    private static readonly string[] Link0 = ["172.21.0.11", "172.21.0.12"];

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Parse_WhenMalformed_ShouldReturnNull", Parse_WhenMalformed_ShouldReturnNull),
            ("""CorosyncLinkAddress_WhenRefused_ShouldSayWhy ("10.20.0", "IPv4")""", () => CorosyncLinkAddress_WhenRefused_ShouldSayWhy("10.20.0", "IPv4")),
            ("""CorosyncLinkAddress_WhenRefused_ShouldSayWhy ("fe80::1", "IPv4")""", () => CorosyncLinkAddress_WhenRefused_ShouldSayWhy("fe80::1", "IPv4")),
            ("""CorosyncLinkAddress_WhenRefused_ShouldSayWhy ("10.21.0.11", "10.20.0.0/24")""", () => CorosyncLinkAddress_WhenRefused_ShouldSayWhy("10.21.0.11", "10.20.0.0/24")),
            ("""CorosyncLinkAddress_WhenRefused_ShouldSayWhy ("172.21.0.11", "lien 0")""", () => CorosyncLinkAddress_WhenRefused_ShouldSayWhy("172.21.0.11", "lien 0")),
            ("""CorosyncLinkAddress_WhenRefused_ShouldSayWhy ("10.20.0.12", "autre nœud")""", () => CorosyncLinkAddress_WhenRefused_ShouldSayWhy("10.20.0.12", "autre nœud")),
            ("Format_WhenParsedBack_ShouldGiveSameChoiceInNodeOrder", Format_WhenParsedBack_ShouldGiveSameChoiceInNodeOrder),
            ("CorosyncLinkAddress_WhenInNetworkAndFree_ShouldPass", CorosyncLinkAddress_WhenInNetworkAndFree_ShouldPass));

        void Parse_WhenMalformed_ShouldReturnNull()
        {
            var fautes = new List<string>();
            foreach (var shown in Parse_WhenMalformed_ShouldReturnNullCases)
            {
                try { Check(shown); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({shown}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(string? shown)
            {
                Assert.That(CorosyncChoice.Parse(shown), Is.Null);
            }
        }

        void CorosyncLinkAddress_WhenRefused_ShouldSayWhy(string address, string expected)
        {
            var culture = Thread.CurrentThread.CurrentUICulture;
            Thread.CurrentThread.CurrentUICulture = new System.Globalization.CultureInfo("fr");
            try
            {
                var network = address == "172.21.0.11" ? "172.21.0.0/16" : "10.20.0.0/24";
                Assert.That(ProxmoxValidator.CorosyncLinkAddress(address, network, Link0, ["10.20.0.12"]), Does.Contain(expected));
            }
            finally
            {
                Thread.CurrentThread.CurrentUICulture = culture;
            }
        }

        void Format_WhenParsedBack_ShouldGiveSameChoiceInNodeOrder()
        {
            var shown = CorosyncChoice.Format("10.20.0.0/24", new Dictionary<string, string> { ["pve2"] = "10.20.0.12", ["pve1"] = " 10.20.0.11" });

            var parsed = CorosyncChoice.Parse(shown);

            Assert.Multiple(() =>
            {
                Assert.That(shown, Is.EqualTo("10.20.0.0/24|pve1=10.20.0.11;pve2=10.20.0.12"));
                Assert.That(parsed?.Network, Is.EqualTo("10.20.0.0/24"));
                Assert.That(parsed?.Addresses["pve2"], Is.EqualTo("10.20.0.12"));
            });
        }

        void CorosyncLinkAddress_WhenInNetworkAndFree_ShouldPass() =>
            Assert.That(ProxmoxValidator.CorosyncLinkAddress("10.20.0.11", "10.20.0.0/24", Link0, ["10.20.0.12"]), Is.Null);
    }

    private static readonly string?[] Parse_WhenMalformed_ShouldReturnNullCases =
    [
        null,
        "",
        "10.20.0.5/24|pve1=10.20.0.11",
        "pas-un-reseau|pve1=10.20.0.11",
        "10.20.0.0/24|pve1=10.20.0.11;pve1=10.20.0.12",
        "10.20.0.0/24|=10.20.0.11",
        "10.20.0.0/24|pve1",
    ];
}
