using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Contacts of a client read from the free text of their page: name, role, phone, email, initials.</summary>
[TestFixture]
public sealed class ClientContactsTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Parse_WhenSemaphoreStyleLine_ShouldKeepTheNameAndFindTheRest", Parse_WhenSemaphoreStyleLine_ShouldKeepTheNameAndFindTheRest),
            ("Parse_WhenSemicolonsAndDashes_ShouldSplitContactsAndRoles", Parse_WhenSemicolonsAndDashes_ShouldSplitContactsAndRoles),
            ("Parse_WhenOneContactPerLine_ShouldRecogniseEachPart", Parse_WhenOneContactPerLine_ShouldRecogniseEachPart),
            ("Parse_WhenEmpty_ShouldGiveNoContact (null)", () => Parse_WhenEmpty_ShouldGiveNoContact(null)),
            ("""Parse_WhenEmpty_ShouldGiveNoContact ("   \n ")""", () => Parse_WhenEmpty_ShouldGiveNoContact("   \n ")),
            ("TelLink_ShouldKeepDigitsAndPlus", TelLink_ShouldKeepDigitsAndPlus));

        void Parse_WhenSemaphoreStyleLine_ShouldKeepTheNameAndFindTheRest()
        {
            var contact = ClientContacts.Parse("Service informatique de ACME Industrie · 01 99 00 61 11 · it@acme.example").Single();

            Assert.Multiple(() =>
            {
                Assert.That(contact.Name, Is.EqualTo("Service informatique de ACME Industrie"));
                Assert.That(contact.Role, Is.Null);
                Assert.That(contact.Phone, Is.EqualTo("01 99 00 61 11"));
                Assert.That(contact.Email, Is.EqualTo("it@acme.example"));
            });
        }

        void Parse_WhenSemicolonsAndDashes_ShouldSplitContactsAndRoles()
        {
            var contacts = ClientContacts.Parse("Jean-Pierre Durand - DAF - +33 6 39 98 33 44; support@client.example");

            Assert.Multiple(() =>
            {
                Assert.That(contacts.Select(c => c.Name), Is.EqualTo(new[] { "Jean-Pierre Durand", "support" }));
                Assert.That(contacts[0].Role, Is.EqualTo("DAF"));
                Assert.That(contacts[0].Phone, Is.EqualTo("+33 6 39 98 33 44"));
                Assert.That(contacts[1].Email, Is.EqualTo("support@client.example"));
            });
        }

        void Parse_WhenOneContactPerLine_ShouldRecogniseEachPart()
        {
            var contacts = ClientContacts.Parse("Julie Martin (DSI) 06 39 98 56 78 julie.martin@bmartin.example\nPaul Lenoir · astreinte · 06 39 98 54 32");

            Assert.Multiple(() =>
            {
                Assert.That(contacts, Has.Count.EqualTo(2));
                Assert.That(contacts[0], Is.EqualTo(new ClientContactDto("Julie Martin", "JM", "DSI", "06 39 98 56 78", "julie.martin@bmartin.example")));
                Assert.That(contacts[1], Is.EqualTo(new ClientContactDto("Paul Lenoir", "PL", "astreinte", "06 39 98 54 32", null)));
            });
        }

        void Parse_WhenEmpty_ShouldGiveNoContact(string? text) => Assert.That(ClientContacts.Parse(text), Is.Empty);

        void TelLink_ShouldKeepDigitsAndPlus() => Assert.That(ClientContacts.TelLink("+33 6 39-98.56"), Is.EqualTo("tel:+336399856"));
    }
}
