using System.Text.Json;
using Wilco.Api.Integrations;

namespace Wilco.Api.Tests.Integrations;

[TestFixture]
public sealed class TeamsCardTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Build_WhenFactsAndLinks_ShouldAddAFactSetAndOpenUrlButtonsForAbsoluteLinksOnly", Build_WhenFactsAndLinks_ShouldAddAFactSetAndOpenUrlButtonsForAbsoluteLinksOnly),
            ("Build_ShouldWrapAnAdaptiveCardInAWorkflowsMessage", Build_ShouldWrapAnAdaptiveCardInAWorkflowsMessage));

        void Build_WhenFactsAndLinks_ShouldAddAFactSetAndOpenUrlButtonsForAbsoluteLinksOnly()
        {
            var json = TeamsCard.Build(new TeamsMessage
            {
                Title = "Titre\nsur deux lignes",
                Text = "Texte",
                Facts = [new NotificationFact("Demandeur", "Julie Martin"), new NotificationFact("Ticket Odoo", "n° 42")],
                Actions = [new TeamsAction("Ouvrir", "https://wilco.example.com/lab/environments/abc"), new TeamsAction("Relatif", "/lab")]
            });
            using var document = JsonDocument.Parse(json);
            var card = document.RootElement.GetProperty("attachments")[0].GetProperty("content");
            var facts = card.GetProperty("body")[2];
            var actions = card.GetProperty("actions");

            Assert.Multiple(() =>
            {
                Assert.That(card.GetProperty("body")[0].GetProperty("text").GetString(), Is.EqualTo("Titre sur deux lignes"));
                Assert.That(facts.GetProperty("type").GetString(), Is.EqualTo("FactSet"));
                Assert.That(facts.GetProperty("facts")[0].GetProperty("title").GetString(), Is.EqualTo("Demandeur"));
                Assert.That(facts.GetProperty("facts")[1].GetProperty("value").GetString(), Is.EqualTo("n° 42"));
                Assert.That(actions.GetArrayLength(), Is.EqualTo(1), "un lien relatif ne s'ouvrirait pas depuis Teams");
                Assert.That(actions[0].GetProperty("type").GetString(), Is.EqualTo("Action.OpenUrl"));
                Assert.That(actions[0].GetProperty("url").GetString(), Is.EqualTo("https://wilco.example.com/lab/environments/abc"));
            });
        }

        void Build_ShouldWrapAnAdaptiveCardInAWorkflowsMessage()
        {
            var json = TeamsCard.Build(new TeamsMessage { Title = "Prolongation demandée", Text = "Julie a épuisé ses prolongations." });
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            var attachment = root.GetProperty("attachments")[0];
            var card = attachment.GetProperty("content");

            Assert.Multiple(() =>
            {
                Assert.That(root.GetProperty("type").GetString(), Is.EqualTo("message"));
                Assert.That(root.GetProperty("attachments").GetArrayLength(), Is.EqualTo(1));
                Assert.That(attachment.GetProperty("contentType").GetString(), Is.EqualTo("application/vnd.microsoft.card.adaptive"));
                Assert.That(card.GetProperty("type").GetString(), Is.EqualTo("AdaptiveCard"));
                Assert.That(card.GetProperty("version").GetString(), Is.EqualTo("1.4"));
                Assert.That(card.GetProperty("$schema").GetString(), Does.Contain("adaptivecards.io"));
                Assert.That(card.GetProperty("body")[0].GetProperty("text").GetString(), Is.EqualTo("Prolongation demandée"));
                Assert.That(card.GetProperty("body")[0].GetProperty("weight").GetString(), Is.EqualTo("Bolder"));
                Assert.That(card.GetProperty("body")[1].GetProperty("text").GetString(), Is.EqualTo("Julie a épuisé ses prolongations."));
                Assert.That(card.GetProperty("body")[1].GetProperty("wrap").GetBoolean(), Is.True);
                Assert.That(card.TryGetProperty("actions", out _), Is.False, "pas de bouton sans lien");
            });
        }
    }
}
