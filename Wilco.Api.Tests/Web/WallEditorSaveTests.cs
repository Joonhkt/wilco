using System.Text.RegularExpressions;

using Wilco.Api.Tests.FakePve;

namespace Wilco.Api.Tests.Web;

/// <summary>
///     Setting up a wall: the "saved" state is the one that was sent, noted before sending. A block moved during the save
///     remains to be saved (before: "Nothing changed", and the page was left without a question with a change lost).
/// </summary>
[TestFixture]
public sealed partial class WallEditorSaveTests
{
    [Test]
    public void SaveAsync_WhenTheWallChangesDuringTheSave_ShouldKeepItToSave()
    {
        var source = File.ReadAllText(Path.Combine(DemoCompose.Root, "Wilco.Web", "Pages", "Reports", "WallEditor.razor"));
        var save = SaveBody().Match(source).Value;

        Assert.Multiple(() =>
        {
            Assert.That(save, Is.Not.Empty, "SaveAsync introuvable");
            Assert.That(save.IndexOf("var sent = Json();", StringComparison.Ordinal), Is.InRange(0, save.IndexOf("await ", StringComparison.Ordinal)),
                "l'état envoyé est noté avant l'envoi");
            Assert.That(save, Does.Contain("_SavedJson = sent;").And.Not.Contain("_SavedJson = Json();"));
        });
    }

    [GeneratedRegex(@"private async Task SaveAsync\(\).*?\r?\n    }\r?\n", RegexOptions.Singleline)]
    private static partial Regex SaveBody();
}
