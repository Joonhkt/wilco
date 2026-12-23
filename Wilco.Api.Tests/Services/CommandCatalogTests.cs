using Entities.Constants;
using Entities.Services;

namespace Wilco.Api.Tests.Services;

[TestFixture]
public sealed class CommandCatalogTests
{
    private static UiAccess Access(bool viewingAs, string[] spaces, params string[] roles) => new(roles.ToHashSet(StringComparer.Ordinal), spaces, viewingAs);

    private static readonly UiAccess _Admin = Access(false, [Spaces.Infrastructure, Spaces.Labo, Spaces.Clients], UserRoles.DevOps);
    private static readonly UiAccess _Developer = Access(false, [Spaces.Labo], UserRoles.WilcoLabo);

    private static IEnumerable<string> Labels(IEnumerable<CommandEntry> commands) => commands.Select(c => c.Label);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Filter_WhenTyped_ShouldPutTheExpectedCommandFirst", Filter_WhenTyped_ShouldPutTheExpectedCommandFirst),
            ("Score_ShouldRankLabelStartThenWordStartThenInitialsThenContainsThenHint", Score_ShouldRankLabelStartThenWordStartThenInitialsThenContainsThenHint),
            ("For_WhenAdmin_ShouldStartWithActionsThenPages", For_WhenAdmin_ShouldStartWithActionsThenPages),
            ("For_WhenDeveloper_ShouldOnlyOfferWhatHeCanOpen", For_WhenDeveloper_ShouldOnlyOfferWhatHeCanOpen),
            ("For_WhenViewingAs_ShouldHideActionsThatChangeSomething", For_WhenViewingAs_ShouldHideActionsThatChangeSomething),
            ("Filter_WhenQueryIsEmpty_ShouldKeepEverythingInOrder", Filter_WhenQueryIsEmpty_ShouldKeepEverythingInOrder),
            ("Filter_WhenNothingMatches_ShouldBeEmpty", Filter_WhenNothingMatches_ShouldBeEmpty),
            ("For_WhenNoInventoryNorClientRight_ShouldNotOfferToSearchVmsNodesOrClientsAndShouldNameTheTheme",
                For_WhenNoInventoryNorClientRight_ShouldNotOfferToSearchVmsNodesOrClientsAndShouldNameTheTheme),
            ("Offers_WhenAccountLacksTheRight_ShouldNotNameTheCommandInTheShortcutsHelp", Offers_WhenAccountLacksTheRight_ShouldNotNameTheCommandInTheShortcutsHelp));

        // The shortcuts help only lists the commands the account has (Support: no "new VM").
        void Offers_WhenAccountLacksTheRight_ShouldNotNameTheCommandInTheShortcutsHelp()
        {
            var support = Access(false, [Spaces.Clients], UserRoles.Support);
            Assert.Multiple(() =>
            {
                Assert.That(CommandCatalog.Offers(_Admin, "/inventory?new=1"), Is.True);
                Assert.That(CommandCatalog.Offers(support, "/inventory?new=1"), Is.False);
                Assert.That(CommandCatalog.Offers(Access(true, [Spaces.Infrastructure], UserRoles.DevOps), "/inventory?new=1"), Is.False);
            });
        }

        // "Search: a VM, a node, a client" is only said to those who have these rights; the applied theme is named.
        void For_WhenNoInventoryNorClientRight_ShouldNotOfferToSearchVmsNodesOrClientsAndShouldNameTheTheme()
        {
            var direction = Access(false, [], UserRoles.WilcoPilotage);
            string? HintOf(UiAccess access, CommandAction action, bool? dark = null) => CommandCatalog.For(access, dark).Single(c => c.Action == action).Hint;

            Assert.Multiple(() =>
            {
                Assert.That(HintOf(direction, CommandAction.OpenSearch), Does.Not.Contain("VM").And.Not.Contain("nœud").And.Not.Contain("client"));
                Assert.That(HintOf(_Developer, CommandAction.OpenSearch), Does.Not.Contain("VM").And.Not.Contain("client"));
                Assert.That(HintOf(_Admin, CommandAction.OpenSearch), Does.Contain("VM").And.Contain("client"));
                Assert.That(HintOf(_Admin, CommandAction.ToggleTheme, dark: true), Is.Not.EqualTo(HintOf(_Admin, CommandAction.ToggleTheme, dark: false)));
            });
        }

        void Filter_WhenTyped_ShouldPutTheExpectedCommandFirst()
        {
            (string query, string expected)[] cases =
            [
                ("creer", "Créer (VM, LXC, Docker)"),
                ("lxc", "Créer (VM, LXC, Docker)"),
                ("ceph", "Configurer Ceph"),
                ("theme", "Thème clair ou sombre"),
                ("taches", "Toutes les tâches"),
                ("sante", "Santé"),
            ];
            var fautes = new List<string>();
            foreach (var (query, expected) in cases)
            {
                var obtenu = CommandCatalog.Filter(CommandCatalog.For(_Admin), query)[0].Label;
                if (!Equals(obtenu, expected))
                    fautes.Add($"({query}) : attendu {expected}, obtenu {obtenu}");
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void Score_ShouldRankLabelStartThenWordStartThenInitialsThenContainsThenHint()
        {
            var command = new CommandEntry("Toutes les tâches", "bi-x", "Action", "Tâches Proxmox et jobs", null);

            Assert.Multiple(() =>
            {
                Assert.That(CommandCatalog.Score(command, ["toutes"]), Is.EqualTo(0));
                Assert.That(CommandCatalog.Score(command, ["tache"]), Is.EqualTo(1));
                Assert.That(CommandCatalog.Score(command, ["tlt"]), Is.EqualTo(2));
                Assert.That(CommandCatalog.Score(command, ["aches"]), Is.EqualTo(3));
                Assert.That(CommandCatalog.Score(command, ["proxmox"]), Is.EqualTo(4));
                Assert.That(CommandCatalog.Score(command, ["ceph"]), Is.Null);
            });
        }

        void For_WhenAdmin_ShouldStartWithActionsThenPages()
        {
            var commands = CommandCatalog.For(_Admin);

            Assert.Multiple(() =>
            {
                Assert.That(Labels(commands.Take(4)), Is.EqualTo(new[] { "Créer (VM, LXC, Docker)", "Nouvel environnement", "Configurer Ceph", "Toutes les tâches" }));
                Assert.That(commands.Any(c => c.Action == CommandAction.ToggleTheme), Is.True);
                Assert.That(commands.Any(c => c.Href == "/health"), Is.True);
                Assert.That(commands.Count(c => c.Href == "/tasks"), Is.EqualTo(1), "« Toutes les tâches » remplace la page Tâches");
                Assert.That(commands.Count(c => c.Href == "/lab/new"), Is.EqualTo(1));
            });
        }

        void For_WhenDeveloper_ShouldOnlyOfferWhatHeCanOpen()
        {
            var hrefs = CommandCatalog.For(_Developer).Select(c => c.Href).ToList();

            Assert.Multiple(() =>
            {
                Assert.That(hrefs, Does.Contain("/lab/new"));
                Assert.That(hrefs, Has.None.EqualTo("/inventory?new=1").And.None.EqualTo("/tasks").And.None.EqualTo("/health"));
                Assert.That(hrefs, Has.None.StartsWith("/tools"));
            });
        }

        void For_WhenViewingAs_ShouldHideActionsThatChangeSomething()
        {
            var commands = CommandCatalog.For(Access(true, [Spaces.Infrastructure, Spaces.Labo], UserRoles.DevOps));

            Assert.Multiple(() =>
            {
                Assert.That(commands.Where(c => c.Manage), Is.Empty);
                Assert.That(Labels(commands), Does.Contain("Toutes les tâches").And.Contain("Thème clair ou sombre"));
            });
        }

        void Filter_WhenQueryIsEmpty_ShouldKeepEverythingInOrder()
        {
            var commands = CommandCatalog.For(_Admin);

            Assert.That(CommandCatalog.Filter(commands, "  "), Is.EqualTo(commands));
        }

        void Filter_WhenNothingMatches_ShouldBeEmpty() =>
            Assert.That(CommandCatalog.Filter(CommandCatalog.For(_Admin), "zzzz"), Is.Empty);
    }
}
