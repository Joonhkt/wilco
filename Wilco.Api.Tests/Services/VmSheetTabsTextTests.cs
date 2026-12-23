using System.Text.RegularExpressions;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     Page of a VM: a text that refers to an "X tab" must name a tab that exists (the Disks tab became the
///     "Move the disks" dialog of the summary).
/// </summary>
[TestFixture]
public sealed partial class VmSheetTabsTextTests
{
    private static readonly string[] _VmTabs = ["Résumé", "Services", "Logiciels", "Console", "Snapshots", "Sauvegardes", "Pare-feu", "Tâches"];

    [Test]
    public void VmPagesMarkup_WhenReferringToATab_ShouldNameAnExistingTab()
    {
        var root = RepositoryRoot();
        var wrong = Directory.GetFiles(Path.Combine(root, "Wilco.Web", "Pages", "Vms"), "*.razor")
            .SelectMany(f => File.ReadAllLines(f).Select((line, i) => (File: f, Line: i + 1, Text: line)))
            .SelectMany(l => TabReference().Matches(l.Text).Select(m => (l.File, l.Line, Tab: m.Groups[1].Value)))
            .Where(r => !_VmTabs.Contains(r.Tab))
            .Select(r => $"{Path.GetFileName(r.File)}:{r.Line} : onglet {r.Tab}")
            .ToList();

        Assert.That(wrong, Is.Empty, "renvoi à un onglet absent de la fiche d'une VM");
    }

    [GeneratedRegex(@"[Oo]nglet (\p{Lu}\p{Ll}+(?:-\p{Ll}+)?)")]
    private static partial Regex TabReference();
}
