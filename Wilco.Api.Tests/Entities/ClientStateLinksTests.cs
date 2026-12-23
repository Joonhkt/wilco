using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Filtered links to the clients home and clients involved in a day of Incidents.</summary>
[TestFixture]
public sealed class ClientStateLinksTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Culprits_WhenSomeClientsFellUnderTheThreshold_ShouldListThemWorstFirst", Culprits_WhenSomeClientsFellUnderTheThreshold_ShouldListThemWorstFirst),
            ("Parse_WhenWrittenThenRead_ShouldGiveTheSameStateAndNothingForAnUnknownValue", Parse_WhenWrittenThenRead_ShouldGiveTheSameStateAndNothingForAnUnknownValue),
            ("""Link_WhenAState_ShouldGiveItsFilteredAddress (ClientCheckLevel.Critical, "/clients?state=incident")""", () => Link_WhenAState_ShouldGiveItsFilteredAddress(ClientCheckLevel.Critical, "/clients?state=incident")),
            ("""Link_WhenAState_ShouldGiveItsFilteredAddress (ClientCheckLevel.Warning, "/clients?state=watch")""", () => Link_WhenAState_ShouldGiveItsFilteredAddress(ClientCheckLevel.Warning, "/clients?state=watch")),
            ("""Link_WhenAState_ShouldGiveItsFilteredAddress (ClientCheckLevel.Ok, "/clients?state=ok")""", () => Link_WhenAState_ShouldGiveItsFilteredAddress(ClientCheckLevel.Ok, "/clients?state=ok")),
            ("""Label_WhenAState_ShouldSayItInPlainWords (ClientCheckLevel.Critical, "en incident")""", () => Label_WhenAState_ShouldSayItInPlainWords(ClientCheckLevel.Critical, "en incident")),
            ("""Label_WhenAState_ShouldSayItInPlainWords (ClientCheckLevel.Warning, "à surveiller")""", () => Label_WhenAState_ShouldSayItInPlainWords(ClientCheckLevel.Warning, "à surveiller")),
            ("""Label_WhenAState_ShouldSayItInPlainWords (ClientCheckLevel.Ok, "sans souci")""", () => Label_WhenAState_ShouldSayItInPlainWords(ClientCheckLevel.Ok, "sans souci")));

        void Culprits_WhenSomeClientsFellUnderTheThreshold_ShouldListThemWorstFirst()
        {
            var clients = new ClientDaysDto[]
            {
                new("boreal", "Boréal Distribution", [1.0, 0.985]),
                new("citadel", "Citadelle Assurances", [1.0, 0.962]),
                new("acme", "ACME Industrie", [1.0, 1.0]),
                new("short", "Court", [0.9])
            };

            Assert.Multiple(() =>
            {
                Assert.That(ClientStateLinks.Culprits(clients, 1, 0.99).Select(c => c.Name), Is.EqualTo(new[] { "Citadelle Assurances", "Boréal Distribution" }));
                Assert.That(ClientStateLinks.Culprits(clients, 0, 0.99).Select(c => c.Name), Is.EqualTo(new[] { "Court" }));
                Assert.That(ClientStateLinks.Culprits(clients, 5, 0.99), Is.Empty);
            });
        }

        void Parse_WhenWrittenThenRead_ShouldGiveTheSameStateAndNothingForAnUnknownValue()
        {
            Assert.Multiple(() =>
            {
                foreach (var level in new[] { ClientCheckLevel.Ok, ClientCheckLevel.Warning, ClientCheckLevel.Critical })
                    Assert.That(ClientStateLinks.Parse(ClientStateLinks.Query(level)), Is.EqualTo(level));
                Assert.That(ClientStateLinks.Parse(" Incident "), Is.EqualTo(ClientCheckLevel.Critical));
                Assert.That(ClientStateLinks.Parse("rouge"), Is.Null);
                Assert.That(ClientStateLinks.Parse(null), Is.Null);
            });
        }

        void Link_WhenAState_ShouldGiveItsFilteredAddress(ClientCheckLevel level, string expected) =>
            Assert.That(ClientStateLinks.Link(level), Is.EqualTo(expected));

        void Label_WhenAState_ShouldSayItInPlainWords(ClientCheckLevel level, string expected) =>
            Assert.That(ClientStateLinks.Label(level), Is.EqualTo(expected));
    }
}
