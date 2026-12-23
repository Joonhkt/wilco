namespace Wilco.Api.Tests.Services;

/// <summary>
///     "Check rights" stayed on "0 of 19": the report arrives after the last render of the progress loop, and the click that
///     opens the dialog only redraws its own component. So the dialog must redraw itself at the end, whatever the outcome.
/// </summary>
[TestFixture]
public sealed class TokenRightsDialogRenderTests
{
    [Test]
    public void CheckAsync_WhenTheRunEnds_ShouldRedrawTheDialogInAFinally()
    {
        var source = ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", "Infrastructure", "TokenRightsDialog.razor"));
        var start = source.IndexOf("private async Task CheckAsync()", StringComparison.Ordinal);
        var end = source.IndexOf("private async Task PollAsync(", StringComparison.Ordinal);
        Assert.That(start, Is.GreaterThan(0));
        Assert.That(end, Is.GreaterThan(start));
        var check = source[start..end];
        var finallyAt = check.IndexOf("finally", StringComparison.Ordinal);
        Assert.That(finallyAt, Is.GreaterThan(0), "CheckAsync doit redessiner la fenêtre dans un finally");
        Assert.That(check[finallyAt..], Does.Contain("StateHasChanged();"), "le finally doit appeler StateHasChanged");
    }
}
