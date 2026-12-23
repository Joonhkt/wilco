namespace Wilco.Api.Tests.Web;

/// <summary>
///     Outgoing webhooks: "Send a test" refused on input left the result of the previous test ("refused the
///     send", its reference) next to the new error. The result is cleared before validation.
/// </summary>
[TestFixture]
public sealed class WebhookDialogMarkupTests
{
    [Test]
    public void TestAsync_WhenTheFormIsRefused_ShouldClearThePreviousResultFirst()
    {
        var source = ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", "Integrations", "WebhookDialog.razor"));
        var test = source[source.IndexOf("private async Task TestAsync()", StringComparison.Ordinal)..];
        test = test[..test.IndexOf("\n    }", StringComparison.Ordinal)];

        Assert.That(test.IndexOf("_Result = null;", StringComparison.Ordinal),
            Is.GreaterThanOrEqualTo(0).And.LessThan(test.IndexOf("WebhookValidator.Validate(", StringComparison.Ordinal)));
    }
}
