using System.Diagnostics;
using System.Text.Json;
using Entities.Models;
using Entities.Services;
using Wilco.Api.Tests.FakePve;

namespace Wilco.Api.Tests.Web;

/// <summary>
///     Lists of the wall blocks: only the lines that fit in the height of the block remain, then "and N more"
///     (wall-fit.js, pure rule <c>fitCount</c> executed by node); the server sends up to <see cref="WallGrid.ListCap" /> lines when the block sets none.
/// </summary>
[TestFixture]
public sealed class WallListFitTests
{
    private static readonly DateTimeOffset _Now = new(2026, 11, 4, 12, 0, 0, TimeSpan.Zero);

    private static int[] Fit(string call)
    {
        var script = Path.Combine(DemoCompose.Root, "Wilco.Web", "wwwroot", "js", "wall-fit.js");
        var info = new ProcessStartInfo("node", ["-e", $"console.log(JSON.stringify(({call}).map(c => c)))"]) { RedirectStandardOutput = true, UseShellExecute = false };
        info.Environment["WALL_FIT"] = script;
        Process process;
        try
        {
            process = Process.Start(info)!;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            Assert.Ignore("node absent : règle pure non exécutée ici");
            throw;
        }

        using (process)
        {
            var output = process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            return JsonSerializer.Deserialize<int[]>(output)!;
        }
    }

    private static string Calls(params (double Available, double[] Heights, double More, int Extra)[] cases) =>
        "[" + string.Join(",", cases.Select(c => FormattableString.Invariant($"require(process.env.WALL_FIT).fitCount({c.Available}, [{string.Join(",", c.Heights)}], {c.More}, {c.Extra})"))) + "]";

    [Test]
    public void FitCount_WhenEverythingFitsAndNothingIsHidden_ShouldKeepEveryRowWithoutTheMoreLine()
    {
        var kept = Fit(Calls((90, [30, 30, 30], 20, 0), (95, [30, 30, 30], 20, 0), (0, [], 20, 0)));
        Assert.That(kept, Is.EqualTo(new[] { 3, 3, 0 }));
    }

    [Test]
    public void FitCount_WhenRowsDoNotFit_ShouldKeepOnlyWhatFitsNextToTheMoreLine()
    {
        var kept = Fit(Calls((100, [30, 30, 30], 20, 2), (89, [30, 30, 30], 20, 0), (50, [30, 30, 30], 20, 0), (19, [30, 30], 20, 5), (70, [10, 50, 10, 10], 20, 0)));
        Assert.That(kept, Is.EqualTo(new[] { 2, 2, 1, 0, 1 }), "la ligne « et N autres » prend sa place avant les lignes ; une ligne haute arrête la liste (ordre gardé)");
    }

    [Test]
    public void Build_WhenABlockFixesNoRowCount_ShouldSendTheListCapAndCountTheRest()
    {
        var tasks = Enumerable.Range(0, WallGrid.ListCap + 5).Select(i => new TaskDto { Upid = "u" + i, DatacenterId = "dc-a", DatacenterName = "Metz", Node = "n", State = TaskState.Error, StartedAt = _Now.AddMinutes(-i), Type = "vzdump" }).ToList();
        var inputs = new WallInputs
        {
            Datacenters = [new DatacenterHealth { Datacenter = new DatacenterRef("dc-a", "Metz", DatacenterProtection.Test), Reachable = true }],
            Numbers = new Dictionary<string, int> { ["dc-a"] = 1 }, Now = _Now, Tasks = tasks
        };
        WallBlockView Of(int? rows) => WallViews.Build(new WallDto(1, "w", "W", false, null, true, [new WallBlockDto(WallBlockKind.FailedTasks, 0, 0, 4, 2, null, null, null, rows, 0, false)], _Now), inputs).Blocks.Single();

        var free = Of(null);
        var fixedRows = Of(2);
        Assert.Multiple(() =>
        {
            Assert.That((free.StatusCount, free.Lines.Count, free.HiddenLines), Is.EqualTo((WallGrid.ListCap + 5, WallGrid.ListCap, 5)));
            Assert.That((fixedRows.Lines.Count, fixedRows.HiddenLines), Is.EqualTo((2, WallGrid.ListCap + 3)), "le nombre de lignes choisi dans le configurateur reste un plafond");
        });
    }

    [Test]
    public void MoreLine_ShouldAgreeWithTheNumberInBothLanguagesAndBeFitByTheScriptOnEveryListBlock()
    {
        var web = Path.Combine(DemoCompose.Root, "Wilco.Web");
        var view = File.ReadAllText(Path.Combine(web, "Shared", "Components", "Walls", "WallView.razor"));
        var english = File.ReadAllText(Path.Combine(DemoCompose.Root, "Entities", "Resources", "Ui", "en", "commun.json"));
        Assert.Multiple(() =>
        {
            Assert.That(view, Does.Contain("hidden == 1 ? T(\"et 1 autre\") : T(\"et {0} autres\", hidden)"), "pluriel accordé, écrit une seule fois");
            Assert.That(english, Does.Contain("\"et 1 autre\": \"and 1 other\"").And.Contain("\"et {0} autres\": \"and {0} others\""));
            Assert.That(System.Text.RegularExpressions.Regex.Count(view, "data-wall-fit"), Is.GreaterThanOrEqualTo(5), "cartes à liste");
            Assert.That(System.Text.RegularExpressions.Regex.Count(view, @"@MoreLine\("), Is.GreaterThanOrEqualTo(5), "chaque liste finit par « et N autres »");
            Assert.That(File.ReadAllText(Path.Combine(web, "App.razor")), Does.Contain("js/wall-fit.js"));
            Assert.That(File.ReadAllText(Path.Combine(web, "Components", "PublicWallPage.razor")), Does.Contain("/js/wall-fit.js"), "la télé d'un lien aussi");
        });
    }
}
