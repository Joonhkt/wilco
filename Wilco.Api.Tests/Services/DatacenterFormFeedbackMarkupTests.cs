namespace Wilco.Api.Tests.Services;

/// <summary>
///     Page of a datacenter or a PBS: the input refusal, the save error and the result of
///     "Test the connection" are written under the form; when editing (long page) they went off screen and the click
///     seemed to do nothing. Each footer action brings this feedback into view.
/// </summary>
[TestFixture]
public sealed class DatacenterFormFeedbackMarkupTests
{
    private static string Form() =>
        ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", "Infrastructure", "DatacenterFormDialog.razor")).ReplaceLineEndings("\n");

    [Test]
    public void Form_WhenAFooterGestureAnswers_ShouldBringTheAnswerIntoView()
    {
        var form = Form();
        var anchor = form.IndexOf("<div id=\"@FeedbackId\"></div>", StringComparison.Ordinal);

        Assert.Multiple(() =>
        {
            Assert.That(anchor, Is.GreaterThan(0), "repère du retour");
            Assert.That(form.IndexOf("@if (_ValidationError is not null)", StringComparison.Ordinal), Is.GreaterThan(anchor), "le repère précède le refus de saisie");
            Assert.That(form, Does.Contain("await _Js.TryVoidAsync(\"scrollHelper.scrollToElement\", FeedbackId);"));
            foreach (var gesture in new[] { "NextAsync", "TestAsync", "SaveAsync" })
                Assert.That(form, Does.Contain($"private async Task {gesture}()\n    {{\n        _RevealFeedback = true;"), $"{gesture} demande le retour à l'écran");
        });
    }

    [Test]
    public void Form_WhenPveAndPbsFormsShareThePage_ShouldUseOneAnchorEach()
    {
        Assert.That(Form(), Does.Contain("private string FeedbackId => IsPbs ? \"pbs-form-feedback\" : \"dc-form-feedback\";"),
            "Datacenters et PBS : les deux fiches sont dans la même page, un repère chacune");
    }
}
