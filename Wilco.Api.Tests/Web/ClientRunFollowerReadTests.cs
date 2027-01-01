using System.Text.RegularExpressions;

using Wilco.Api.Tests.FakePve;

namespace Wilco.Api.Tests.Web;

/// <summary>
///     Following a client's task: another task displayed during a reading is never lost (reading skipped, no more timer)
///     and the end of the old task is not announced a second time; the deployment panel follows the same base.
/// </summary>
[TestFixture]
public sealed partial class ClientRunFollowerReadTests
{
    [Test]
    public void ReloadAsync_WhenTheRunChangesDuringARead_ShouldDropTheOldAnswer()
    {
        var reload = ReloadBody().Match(Source("ClientRunFollower.cs")).Value;

        Assert.Multiple(() =>
        {
            Assert.That(reload, Is.Not.Empty, "ReloadAsync introuvable");
            Assert.That(reload, Does.Not.Contain("if (_Loading)"), "une lecture pour une autre tâche n'est jamais sautée");
            Assert.That(reload.IndexOf("_Reads.Next()", StringComparison.Ordinal), Is.GreaterThan(-1)
                .And.LessThan(reload.IndexOf("await Api.GetClientRunAsync", StringComparison.Ordinal)));
            Assert.That(reload, Does.Match(@"await Api\.GetClientRunAsync\(code, runId\);\r?\n\s+if \(!_Reads\.IsCurrent\(read\) \|\| runId != RunId \|\| code != Code\)\r?\n\s+return;"),
                "la réponse d'une lecture remplacée ne peint rien");
        });
    }

    [Test]
    public void Dispose_WhenTheFollowerIsDisposed_ShouldDropTheReadInFlightAndNeverStartATimer()
    {
        var source = Source("ClientRunFollower.cs");

        Assert.Multiple(() =>
        {
            Assert.That(source, Does.Match(@"_Disposed = true;\r?\n\s+_Reads\.Next\(\);"));
            Assert.That(source, Does.Match(@"if \(_Disposed \|\|[^\n]*\r?\n\s+return;\r?\n(\s+//[^\n]*\r?\n)?\s+_Timer = new Timer\(_ => _ = _Disposed \?"));
        });
    }

    [Test]
    public void ClientRunPanel_WhenItFollowsARun_ShouldInheritTheFollower()
    {
        var panel = Source("ClientRunPanel.razor");

        Assert.Multiple(() =>
        {
            Assert.That(panel, Does.StartWith("@inherits ClientRunFollower"));
            Assert.That(panel, Does.Not.Contain("new Timer("));
            Assert.That(panel, Does.Not.Contain("GetPublicSettingsAsync"), "intervalle lu dans l'état des réglages, pas à chaque tâche");
        });
    }

    private static string Source(string file) => File.ReadAllText(Path.Combine(DemoCompose.Root, "Wilco.Web", "Pages", "Clients", file));

    [GeneratedRegex(@"protected async Task ReloadAsync\(\).*?\r?\n    }\r?\n", RegexOptions.Singleline)]
    private static partial Regex ReloadBody();
}
