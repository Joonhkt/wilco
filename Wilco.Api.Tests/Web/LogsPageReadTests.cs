using Wilco.Api.Tests.FakePve;

namespace Wilco.Api.Tests.Web;

/// <summary>
///     Logs: a reading that fails while previous lines remain on screen (other filters, or quick reading of the nodes only)
///     says so; otherwise the page shows old lines under the new filters as if the reading had succeeded.
/// </summary>
[TestFixture]
public sealed class LogsPageReadTests
{
    [Test]
    public void ReadAsync_WhenTheReadFailsOverKeptLines_ShouldSayIt()
    {
        var source = ReadSource(Path.Combine(DemoCompose.Root, "Wilco.Web", "Pages", "Logs", "LogsPage.razor"));
        var start = source.IndexOf("private async Task ReadAsync(bool fresh)", StringComparison.Ordinal);
        var read = source[start..source.IndexOf("private async Task AllLinesAsync()", StringComparison.Ordinal)];
        var failure = read[read.IndexOf("else if (_Read is null)", StringComparison.Ordinal)..];

        Assert.Multiple(() =>
        {
            Assert.That(failure, Does.Contain("_Error = response.Error;"), "sans ligne à l'écran : l'erreur prend la place de la liste");
            Assert.That(failure, Does.Contain("else").And.Contain("_Toasts.ShowError(response.Error?.Message"), "avec des lignes gardées : l'échec est annoncé");
        });
    }
}
