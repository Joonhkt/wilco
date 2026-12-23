namespace Wilco.Api.Tests.Services;

/// <summary>
///     "Explain" with solutions, checked in the screen sources: no chat (no free input apart from "Paste the
///     answer"), an action always goes through its usual dialog, the log dialog widens, dedicated page and Conversations tab.
/// </summary>
[TestFixture]
public sealed class AiExplainMarkupTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Card_ShouldOfferSolutionsItDoesNotWorkAndTheOwnPageButNoChat", Card_ShouldOfferSolutionsItDoesNotWorkAndTheOwnPageButNoChat),
            ("ConversationPage_AndTab_ShouldBeReservedToThoseWhoExplain", ConversationPage_AndTab_ShouldBeReservedToThoseWhoExplain));

        void Card_ShouldOfferSolutionsItDoesNotWorkAndTheOwnPageButNoChat()
        {
            var card = Read("Shared", "Components", "AiExplainCard.razor");

            Assert.Multiple(() =>
            {
                Assert.That(card, Does.Contain("Ça ne marche pas").And.Contain("Ouvrir en page").And.Contain("Coller la réponse"));
                Assert.That(card.Split("<textarea").Length - 1, Is.EqualTo(1), "une seule zone de saisie : la réponse collée, jamais un chat");
                Assert.That(card, Does.Not.Contain("<input"), "pas de champ de question");
                Assert.That(card, Does.Contain("_Solutions.ApplyAsync(target, action)"), "le geste passe par sa fenêtre habituelle (armement, audit)");
                Assert.That(card, Does.Not.Contain("PowerAsync(").And.Not.Contain("UnlockGuestAsync("), "jamais d'appel direct d'un geste");
                Assert.That(card, Does.Contain("AllowedAsync("), "seuls les gestes permis partent vers l'IA");
                Assert.That(card, Does.Contain("<CopyButton"), "une commande se copie, jamais lancée");
            });
        }

        void ConversationPage_AndTab_ShouldBeReservedToThoseWhoExplain()
        {
            var page = Read("Pages", "Tasks", "ConversationPage.razor");
            var tasks = Read("Pages", "Tasks", "TaskList.razor");

            Assert.Multiple(() =>
            {
                Assert.That(page, Does.Contain("@page \"/tasks/conversations/{Id:long}\"").And.Contain("UserRoles.ExplainAlerts"));
                Assert.That(page, Does.Contain("<AiExplainCard Conversation=\"conversation\" Page/>"));
                Assert.That(tasks, Does.Contain("<ConversationsView").And.Contain("UserRoles.ExplainAlerts"));
            });
        }
    }

    private static string Read(params string[] path) => ReadSource(Path.Combine([RepositoryRoot(), "Wilco.Web", .. path]));
}
