namespace Wilco.Api.Tests.Services;

/// <summary>
///     Interface: only one dialog per action. A form in a dialog (DetailDialog, &lt;dialog&gt;) itself carries the target and
///     the arming (OperationTargetCard) and acts through GuestActionRunner.*InFormAsync: never a confirmation opened on top.
/// </summary>
[TestFixture]
public sealed class OneWindowPerActionTests
{
    // Dialogs whose confirmations start from a button of the page, outside the dialog (only one then opens).
    private static readonly HashSet<string> _PageConfirmations = new(StringComparer.Ordinal)
    {
        "RightsPage.razor", // reset, disable, delete: menus of the list
        "IsoPage.razor", // send, delete: page buttons
        "GuestCdromDialog.razor", // eject: button of the CD line on the page, outside the "Insert" dialog
        "CloudModelsPanel.razor", // complete: button of the list of other templates
        "AppTemplatesPage.razor" // delete: button of the template card, outside the editor dialog
    };

    private static readonly string[] _Confirmations = ["new ConfirmDialogRequest(", "_Dialogs.ConfirmAsync(", "_Runner.RunAsync(", "_Runner.RunClientAsync(", "_Runner.RunBulkAsync("];

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("AiSolution_WhenAppliedFromADialog_ShouldCloseTheDialogBeforeItsConfirmation", AiSolution_WhenAppliedFromADialog_ShouldCloseTheDialogBeforeItsConfirmation),
            ("Dialogs_ShouldNeverOpenAConfirmationOverThemselves", Dialogs_ShouldNeverOpenAConfirmationOverThemselves),
            ("Scripts_ShouldNeverOpenANativeConfirmation", Scripts_ShouldNeverOpenANativeConfirmation),
            ("KeyHandlers_ShouldBeMarkedSoEnterDoesNotAlsoSubmitTheWindow", KeyHandlers_ShouldBeMarkedSoEnterDoesNotAlsoSubmitTheWindow));

        // Enter in a field of a dialog clicks its main button (dialog-helper.js), except on an element that handles its own
        // keys (data-own-enter): without the mark, Enter would arm AND launch the action, or add a tag AND save.
        void KeyHandlers_ShouldBeMarkedSoEnterDoesNotAlsoSubmitTheWindow()
        {
            var root = RepositoryRoot();
            var unmarked = Directory.GetFiles(Path.Combine(root, "Wilco.Web"), "*.razor", SearchOption.AllDirectories)
                .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
                .SelectMany(f => File.ReadAllLines(f).Select((line, i) => (File: f, Line: line, Number: i + 1)))
                .Where(l => System.Text.RegularExpressions.Regex.IsMatch(l.Line, @"\s@onkey(down|up)=") && !l.Line.Contains("data-own-enter @onkey", StringComparison.Ordinal))
                .Select(l => $"{Path.GetRelativePath(root, l.File)}:{l.Number}")
                .ToList();
            var helper = File.ReadAllText(Path.Combine(root, "Wilco.Web", "wwwroot", "js", "dialog-helper.js"));
            Assert.Multiple(() =>
            {
                Assert.That(unmarked, Is.Empty, "@onkeydown / @onkeyup sans data-own-enter");
                Assert.That(helper, Does.Contain("[data-own-enter]"));
                Assert.That(helper, Does.Contain("focusFirstField(dialog)"));
            });
        }

        void AiSolution_WhenAppliedFromADialog_ShouldCloseTheDialogBeforeItsConfirmation()
        {
            // "Solution: Force stop" (AiSolutionRunner) opens a confirmation: the dialog carrying the explanation (log of a task)
            // closes first (BeforeApply), never two dialogs on top of each other.
            var root = RepositoryRoot();
            var stacked = Directory.GetFiles(Path.Combine(root, "Wilco.Web"), "*.razor", SearchOption.AllDirectories)
                .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
                .Select(f => (File: f, Text: File.ReadAllText(f)))
                .Where(f => (f.Text.Contains("<DetailDialog", StringComparison.Ordinal) || f.Text.Contains("<dialog", StringComparison.Ordinal))
                            && (f.Text.Contains("<AiExplainButton", StringComparison.Ordinal) || f.Text.Contains("<AiExplainCard", StringComparison.Ordinal))
                            && f.Text.Contains("Target=", StringComparison.Ordinal) && !f.Text.Contains("BeforeApply=", StringComparison.Ordinal))
                .Select(f => Path.GetRelativePath(root, f.File))
                .ToList();
            var runner = ReadSource(Path.Combine(root, "Wilco.Web", "Services", "AiSolutionRunner.cs"));

            Assert.Multiple(() =>
            {
                Assert.That(stacked, Is.Empty, "BeforeApply : la fenêtre se ferme avant la confirmation de la solution");
                Assert.That(runner, Does.Not.Contain("RunInFormAsync"), "la solution passe par une seule confirmation (RunAsync), hors de toute fenêtre");
            });
        }

        void Dialogs_ShouldNeverOpenAConfirmationOverThemselves()
        {
            var root = RepositoryRoot();
            var stacked = new List<string>();
            foreach (var file in Directory.GetFiles(Path.Combine(root, "Wilco.Web"), "*.razor", SearchOption.AllDirectories)
                         .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                                     && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)))
            {
                var text = File.ReadAllText(file);
                if (_PageConfirmations.Contains(Path.GetFileName(file)) || !(text.Contains("<DetailDialog", StringComparison.Ordinal) || text.Contains("<dialog", StringComparison.Ordinal)))
                    continue;
                stacked.AddRange(_Confirmations.Where(c => text.Contains(c, StringComparison.Ordinal)).Select(c => $"{Path.GetRelativePath(root, file)} : {c}"));
            }

            Assert.That(stacked, Is.Empty, "cible et armement dans le formulaire (OperationTargetCard), action par GuestActionRunner.*InFormAsync");
        }

        void Scripts_ShouldNeverOpenANativeConfirmation()
        {
            var root = RepositoryRoot();
            var native = Directory.GetFiles(Path.Combine(root, "Wilco.Web", "wwwroot", "js"), "*.js", SearchOption.AllDirectories)
                .Where(f => File.ReadAllText(f).Contains("confirm(", StringComparison.Ordinal))
                .Select(f => Path.GetRelativePath(root, f))
                .ToList();

            Assert.That(native, Is.Empty, "window.confirm ouvre une seconde fenêtre : décider dans la fenêtre elle-même");
        }
    }
}
