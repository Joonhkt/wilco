using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class FrenchTextTests
{
    private static readonly (string text, string expected)[] Elide_WhenDeIsFollowedByAWord_ShouldElideOnlyBeforeAVowelCases =
    [
        ("Création de eval-test-1 lancée", "Création d'eval-test-1 lancée"),
        ("L'OS de Elsa n'a pas répondu", "L'OS d'Elsa n'a pas répondu"),
        ("De eval-x à compta2", "D'eval-x à compta2"),
        ("Création de compta2 lancée", "Création de compta2 lancée"),
        ("Retour de hôte-1", "Retour de hôte-1"),
        ("garde aussi", "garde aussi"),
        ("code de « agt »", "code de « agt »"),
    ];

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Elide_WhenDeIsFollowedByAWord_ShouldElideOnlyBeforeAVowel", Elide_WhenDeIsFollowedByAWord_ShouldElideOnlyBeforeAVowel),
            ("""Of_WhenGivenAName_ShouldChooseDeOrDApostrophe ("eval-x", "d'eval-x")""", () => Of_WhenGivenAName_ShouldChooseDeOrDApostrophe("eval-x", "d'eval-x")),
            ("""Of_WhenGivenAName_ShouldChooseDeOrDApostrophe ("compta2", "de compta2")""", () => Of_WhenGivenAName_ShouldChooseDeOrDApostrophe("compta2", "de compta2")));

        void Elide_WhenDeIsFollowedByAWord_ShouldElideOnlyBeforeAVowel()
        {
            var fautes = new List<string>();
            foreach (var (text, expected) in Elide_WhenDeIsFollowedByAWord_ShouldElideOnlyBeforeAVowelCases)
            {
                try { Check(text, expected); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({text}, {expected}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(string text, string expected)
            {
                Assert.That(FrenchText.Elide(text), Is.EqualTo(expected));
            }
        }

        void Of_WhenGivenAName_ShouldChooseDeOrDApostrophe(string name, string expected) =>
            Assert.That(FrenchText.Of(name), Is.EqualTo(expected));
    }
}
