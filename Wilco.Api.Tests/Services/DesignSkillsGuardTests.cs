using System.Text.RegularExpressions;

namespace Wilco.Api.Tests.Services;

/// <summary>Design guards ("skills") that can be read in the style sheets and the dialogs.</summary>
[TestFixture]
public sealed partial class DesignSkillsGuardTests
{
    /// <summary>Sliding indicators (tab marker): their height follows the bar they underline, it is not an unfolding.</summary>
    private static readonly string[] _HeightMotionAllowed = ["DetailTabs.razor.css"];

    [GeneratedRegex(@"transition\s*:[^;{}]*\b(?<![-])(?:max-height|height)\b", RegexOptions.IgnoreCase)]
    private static partial Regex HeightTransition();

    [Test]
    public void Styles_WhenADetailUnfolds_ShouldNeverAnimateItsHeight()
    {
        var web = Path.Combine(RepositoryFiles.RepositoryRoot(), "Wilco.Web");
        var separator = Path.DirectorySeparatorChar;
        var faults = Directory.EnumerateFiles(web, "*.css", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{separator}obj{separator}", StringComparison.Ordinal) && !f.Contains($"{separator}bin{separator}", StringComparison.Ordinal))
            .Where(f => !_HeightMotionAllowed.Contains(Path.GetFileName(f)))
            .Where(f => HeightTransition().IsMatch(File.ReadAllText(f)))
            .Select(f => Path.GetRelativePath(web, f))
            .ToList();

        Assert.That(faults, Is.Empty, "n° 65 : un détail se déplie sans animer sa hauteur (grille 0fr vers 1fr si l'on anime), jamais de transition sur height ou max-height");
    }

    [Test]
    public void RemoveNodePage_WhenTheNodeIsRemoved_ShouldAskForTheNodeNameInTheSameWindowAsTheArming()
    {
        var page = File.ReadAllText(Path.Combine(RepositoryFiles.RepositoryRoot(), "Wilco.Web", "Pages", "Tools", "RemoveNodePage.razor"));

        Assert.That(page, Does.Contain("<OperationTargetCard").And.Contain("HeavyTargetName=\"@shown.Node\""), "n° 67 : geste irréversible, le nom du nœud se tape dans la même fenêtre que l'armement");
    }

    [Test]
    public void MaintenanceSteps_WhenTheyEnterStaggered_ShouldStopAnimatingForReducedMotion()
    {
        var css = File.ReadAllText(Path.Combine(RepositoryFiles.RepositoryRoot(), "Wilco.Web", "Shared", "Components", "Proxmox", "NodeMaintenanceWizard.razor.css"));

        Assert.That(css, Does.Contain("@keyframes mw-step-in").And.Match(@"prefers-reduced-motion: reduce\)\s*\{\s*\.mw-steps :is\(\.mw-step, \.mw-item\) \{ animation: none; \}"),
            "n° 68 : les étapes entrent en décalé, mouvement réduit : aucune animation");
    }

    [Test]
    public void ArmedSubmit_WhenTheInputIsInvalid_ShouldStayActiveAndGreyOnlyForTheRealCauses()
    {
        var button = File.ReadAllText(Path.Combine(RepositoryFiles.RepositoryRoot(), "Wilco.Web", "Shared", "Components", "Dialog", "ArmedSubmit.razor"));

        Assert.That(button, Does.Contain("disabled=\"@(!Ready || Busy || Unavailable || _Access.IsViewingAs)\""), "un envoi n'est grisé que pendant l'envoi, sans cible prête, en lecture seule ou sans rien à faire (Unavailable)");
        Assert.That(button, Does.Not.Contain("|| Blocked ||"));
    }
}
