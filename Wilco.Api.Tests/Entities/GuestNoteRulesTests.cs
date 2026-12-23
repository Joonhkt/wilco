using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>"Save the note": new note with text, already written note whose text changes (emptied included).</summary>
[TestFixture]
public sealed class GuestNoteRulesTests
{
    private static readonly (string? initial, string text, bool expected)[] CanSave_WhenTheTextIsCompared_ShouldAllowOnlyAChangeCases =
    [
        (null, "Serveur web", true),
        (null, "   ", false),
        ("", "", false),
        ("Serveur web", "Serveur web  ", false),
        ("Serveur web", "Serveur web, contact JM", true),
        ("Serveur web", "", true),
    ];

    [Test]
    public void CanSave_WhenTheTextIsCompared_ShouldAllowOnlyAChange()
    {
        var fautes = new List<string>();
        foreach (var (initial, text, expected) in CanSave_WhenTheTextIsCompared_ShouldAllowOnlyAChangeCases)
        {
            try { Check(initial, text, expected); }
            catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({initial}, {text}, {expected}) : {e.Message}"); }
        }
        Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

        void Check(string? initial, string text, bool expected)
        {
            Assert.That(GuestNoteRules.CanSave(initial, text), Is.EqualTo(expected));
        }
    }
}
