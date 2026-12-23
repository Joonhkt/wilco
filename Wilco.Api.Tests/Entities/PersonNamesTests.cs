using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class PersonNamesTests
{
    private const string Automatic = "system, wilco, semaphore";

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Display_WhenTheAccountVaries_ShouldGiveANameOrAutomatique", Display_WhenTheAccountVaries_ShouldGiveANameOrAutomatique),
            ("IsAutomatic_WhenNoListIsSet_ShouldBeFalse", IsAutomatic_WhenNoListIsSet_ShouldBeFalse));

        void Display_WhenTheAccountVaries_ShouldGiveANameOrAutomatique()
        {
            (string? who, string expected)[] table =
            [
                ("sophie.laurent@example.com", "Sophie Laurent"),
                ("marc.dupuis", "Marc Dupuis"),
                ("jean-marc.dupont@example.com", "Jean-Marc Dupont"),
                ("Karim Benali", "Karim Benali"),
                ("jdupont", "jdupont"),
                ("a.b@example.com", "a.b@example.com"),
                ("system", "Automatique"),
                ("SEMAPHORE", "Automatique"),
                ("wilco@example.com", "Automatique"),
                ("", "Automatique"),
                (null, "Automatique"),
            ];
            var fautes = new List<string>();
            foreach (var (who, expected) in table)
                try { Display_WhenTheAccountVaries_ShouldGiveANameOrAutomatiqueCas(who, expected); }
                catch (Exception ecart) when (Scenarios.EstUneFaute(ecart)) { fautes.Add($"({who}, {expected}) : {ecart.Message}"); }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void IsAutomatic_WhenNoListIsSet_ShouldBeFalse()
        {
            Assert.Multiple(() =>
            {
                Assert.That(PersonNames.IsAutomatic("system", null), Is.False);
                Assert.That(PersonNames.Display("system"), Is.EqualTo("system"), "sans liste, le compte reste tel quel");
            });
        }
    }

    private static void Display_WhenTheAccountVaries_ShouldGiveANameOrAutomatiqueCas(string? who, string expected) =>
        Assert.That(PersonNames.Display(who, Automatic), Is.EqualTo(expected));
}
