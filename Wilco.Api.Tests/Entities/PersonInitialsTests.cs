using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class PersonInitialsTests
{
    [Test]
    public void Of_WhenNameOrLoginVaries_ShouldGiveTheSameTwoLettersEverywhere()
    {
        (string? name, string expected)[] table =
        [
            ("Julie Martin", "JM"),
            ("Sophie Laurent", "SL"),
            ("sophie.laurent", "SL"),
            ("sophie.martin@example.com", "SM"),
            ("jean-marc.dupont@example.com", "JD"),
            ("jean-pierre durand", "JD"),
            ("Jean-Marc", "JM"),
            ("  Karim   Ben Ali ", "KA"),
            (@"WILCO\karim", "KA"),
            ("Sophie", "SO"),
            ("admin", "AD"),
            ("demo@local", "DE"),
            ("élodie", "ÉL"),
            ("j", "J"),
            ("06 12", "?"),
            ("  ", "?"),
            ("", "?"),
            (null, "?"),
        ];
        var fautes = new List<string>();
        foreach (var (name, expected) in table)
            try { Of_WhenNameOrLoginVaries_ShouldGiveTheSameTwoLettersEverywhereCas(name, expected); }
            catch (Exception ecart) when (Scenarios.EstUneFaute(ecart)) { fautes.Add($"({name}, {expected}) : {ecart.Message}"); }
        Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
    }

    private static void Of_WhenNameOrLoginVaries_ShouldGiveTheSameTwoLettersEverywhereCas(string? name, string expected) =>
        Assert.That(PersonInitials.Of(name), Is.EqualTo(expected));
}
