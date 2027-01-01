using System.Text.RegularExpressions;

using Wilco.Api.Tests.FakePve;

namespace Wilco.Api.Tests.Web;

/// <summary>
///     Health windows: a window closed then reopened right away on another item never receives the reading of the first one
///     (the diagnosis of one item under the title of another, with its armed action); each API reading is followed by this check.
/// </summary>
[TestFixture]
public sealed partial class HealthDialogsReadTests
{
    [TestCase("HealthFixDialog.razor")]
    [TestCase("HealthRamDialog.razor")]
    [TestCase("HealthIoCapDialog.razor")]
    [TestCase("HealthMigrationDialog.razor")]
    [TestCase("HealthReplicateDialog.razor")]
    [TestCase("HealthPbsMuteDialog.razor")]
    [TestCase("NetworkAlignDialog.razor")]
    public void ShowAsync_WhenTheDialogIsReopened_ShouldDropThePreviousRead(string dialog)
    {
        var source = Source(dialog);
        var show = ShowBody().Match(source).Value;

        Assert.Multiple(() =>
        {
            Assert.That(show, Is.Not.Empty, "ShowAsync introuvable");
            Assert.That(show, Does.Contain("_Reads.Renew();"), "la lecture de l'ouverture d'avant est abandonnée");
            Assert.That(show.IndexOf("_Reads.Renew();", StringComparison.Ordinal), Is.LessThan(show.IndexOf("await ", StringComparison.Ordinal)),
                "avant toute lecture");
            Assert.That(source, Does.Contain("@implements IDisposable"));
        });
    }

    [TestCase("HealthFixDialog.razor", "GetHealthFixAsync", 5)]
    [TestCase("HealthFixDialog.razor", "StartRootTotpAsync", 1)]
    [TestCase("HealthRamDialog.razor", "GetRamReductionAsync", 1)]
    [TestCase("HealthIoCapDialog.razor", "GetNodeIoLoadAsync", 1)]
    [TestCase("HealthIoCapDialog.razor", "GetIoLimitsAsync", 1)]
    [TestCase("HealthMigrationDialog.razor", "GetFailedMigrationsAsync", 1)]
    [TestCase("HealthMigrationDialog.razor", "GetMigrationRerunPlanAsync", 1)]
    [TestCase("HealthReplicateDialog.razor", "GetReplicationPlanAsync", 1)]
    [TestCase("HealthPbsMuteDialog.razor", "GetPbsMuteAsync", 1)]
    [TestCase("NetworkAlignDialog.razor", "GetNetworkAlignmentAsync", 1)]
    public void Read_WhenItWasReplaced_ShouldPaintNothing(string dialog, string read, int reads)
    {
        var source = Source(dialog);
        var guarded = Regex.Count(source, $@"await _Api\.{read}\([^\n]*\);\r?\n\s+if \(ct\.IsCancellationRequested\)\s+return;");

        Assert.That(guarded, Is.EqualTo(reads), $"chaque lecture {read} est suivie du contrôle « lecture remplacée »");
    }

    [Test]
    public void OnClosed_WhenTheFixDialogCloses_ShouldDropTheReadsInFlight()
    {
        var closed = ClosedBody().Match(Source("HealthFixDialog.razor")).Value;

        Assert.That(closed, Does.Contain("_Reads.Cancel();").And.Contain("_Rereads.Cancel();"));
    }

    private static string Source(string dialog) => File.ReadAllText(Path.Combine(DemoCompose.Root, "Wilco.Web", "Pages", "Health", dialog));

    [GeneratedRegex(@"public async Task ShowAsync\(.*?\r?\n    }\r?\n", RegexOptions.Singleline)]
    private static partial Regex ShowBody();

    [GeneratedRegex(@"private async Task OnClosed\(\).*?\r?\n    }\r?\n", RegexOptions.Singleline)]
    private static partial Regex ClosedBody();
}
