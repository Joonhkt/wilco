using System.Text.RegularExpressions;
using Entities.Services;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     Console of Health actions: bounded script output, error output added once, collector carried by the action's flow; the
///     dialog shows it folded after a success as after a failure, and only if there is one.
/// </summary>
[TestFixture]
public sealed partial class HealthFixOutputTests
{
    [Test]
    public void Block_WhenTheScriptWroteOnStdoutAndStderr_ShouldKeepBothOnceUnderTheNodeAndCommand()
    {
        Assert.Multiple(() =>
        {
            Assert.That(HealthFixOutput.Block("pve1", NodeSshCommand.KernelPurge, "purged=0\n", "kernel purge refused: apt would also remove x\n"),
                Is.EqualTo("# pve1 : kernel-purge\npurged=0\nkernel purge refused: apt would also remove x\n"));
            Assert.That(HealthFixOutput.Block("pve1", NodeSshCommand.KernelPurge, "a\nb\n", "b"), Is.EqualTo("# pve1 : kernel-purge\na\nb\n"), "erreur déjà dans la sortie");
            Assert.That(HealthFixOutput.Block("pve1", NodeSshCommand.KernelPurge, "", null), Is.Null, "rien écrit : aucun bloc");
        });
    }

    [Test]
    public void Bounded_WhenTheOutputIsLong_ShouldKeepTheLastLinesThenTheLastCharacters()
    {
        var lines = string.Join('\n', Enumerable.Range(1, HealthFixOutput.MaxLines + 50).Select(i => "ligne " + i));
        var wide = string.Join('\n', Enumerable.Range(1, 100).Select(_ => new string('x', 1000)));

        Assert.Multiple(() =>
        {
            Assert.That(HealthFixOutput.Bounded(lines).Split('\n'), Has.Length.EqualTo(HealthFixOutput.MaxLines));
            Assert.That(HealthFixOutput.Bounded(lines), Does.StartWith("ligne 51\n").And.EndWith("ligne " + (HealthFixOutput.MaxLines + 50)));
            Assert.That(HealthFixOutput.Bounded(wide), Has.Length.EqualTo(HealthFixOutput.MaxChars));
        });
    }

    [Test]
    public void Add_WhenACollectorLivesLong_ShouldDropTheStartAndKeepOnlyTheBoundedEnd()
    {
        var console = new HealthFixOutput();
        for (var i = 0; i < 400; i++)
            console.Add("pve1", NodeSshCommand.SysClean, new string('x', 999) + "\n" + i, null);

        var kept = console.KeptChars;
        Assert.Multiple(() =>
        {
            Assert.That(kept, Is.LessThanOrEqualTo(2 * HealthFixOutput.MaxChars), "mémoire bornée : le début est lâché au fil de l'eau");
            Assert.That(console.Text, Does.EndWith("\n399").And.Length.LessThanOrEqualTo(HealthFixOutput.MaxChars), "la fin est rendue, bornée");
        });
    }

    [Test]
    public async Task Start_WhenAGestureRunsScriptsInAwaitedCalls_ShouldCollectThemInOrderOnlyInsideTheGesture()
    {
        static async Task<string?> GestureAsync()
        {
            var console = HealthFixOutput.Start();
            await Task.Yield();
            HealthFixOutput.Current?.Add("pve1", NodeSshCommand.CorosyncRestart, "un\n", "");
            await Task.Run(() => HealthFixOutput.Current?.Add("pve2", NodeSshCommand.CorosyncRestart, "deux\n", ""));
            return console.Text;
        }

        var text = await GestureAsync();

        Assert.Multiple(() =>
        {
            Assert.That(text, Is.EqualTo("# pve1 : corosync-restart\nun\n# pve2 : corosync-restart\ndeux"));
            Assert.That(HealthFixOutput.Current, Is.Null, "hors du geste : aucun collecteur");
        });
    }

    [Test]
    public void FixDialog_WhenAGestureReturnsOrFails_ShouldShowItsConsoleFoldedOnlyWhenThereIsOne()
    {
        var source = RepositoryFiles.ReadSource(Path.Combine(RepositoryFiles.RepositoryRoot(), "Wilco.Web", "Pages", "Health", "HealthFixDialog.razor"))
            .ReplaceLineEndings("\n");
        var block = ConsoleBlock().Match(source).Value;
        var run = RunCore().Match(source).Value;

        Assert.Multiple(() =>
        {
            Assert.That(block, Does.StartWith("@if (_Console is { Length: > 0 } console)"), "aucun bloc sans console");
            Assert.That(block, Does.Contain("<details class=\"hs-console\">").And.Not.Contain(" open"), "replié par défaut");
            Assert.That(block, Does.Contain("<summary>@T(\"Console\")</summary>").And.Contain("<StepOutputPane Text=\"@console\"/>"));
            Assert.That(run, Does.Contain("(_RunError, _Console) = (error, error?.TechnicalDetails)"), "échec : la console rendue dans la fenêtre");
            Assert.That(run, Does.Contain("if (done is { Output.Length: > 0 })\n            (_Console, _Ran) = (done.Output, true);"), "réussite avec console : la fenêtre reste");
            Assert.That(run, Does.Contain("else if (done is not null)\n            await _Dialog.CloseAsync();"), "sans console : fermée comme avant");
            Assert.That(source, Does.Contain("&& _Fix is { Existing: false } && !_Ran;"), "après le geste : plus de bouton de geste");
        });
    }

    [GeneratedRegex(@"@if \(_Console is \{ Length: > 0 \} console\)[\s\S]*?</details>")]
    private static partial Regex ConsoleBlock();

    [GeneratedRegex(@"private async Task RunCoreAsync\(string\? diskChoice\)[\s\S]*?\n    }\n")]
    private static partial Regex RunCore();
}
