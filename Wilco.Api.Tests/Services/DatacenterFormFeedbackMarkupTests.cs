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

    /// <summary>Another wilco at work: the warning of the test holds what confirms, once; the wizard leaves the test step as soon as it succeeds.</summary>
    [Test]
    public void Form_WhenAnotherWilcoIsActive_ShouldWarnOnTheLastStepAndAskThereForWhatConfirms()
    {
        var form = Form();

        Assert.Multiple(() =>
        {
            Assert.That(form, Does.Contain("private ConnectionTestResult? ShownTest => Show(2) || (_Step == 3 && _Test is { Warnings.Count: > 0, PbsAccess: null }) ? _Test : null;"));
            Assert.That(form, Does.Contain("var warnings = IsWarned ? [_SaveError!.Message] : test.Warnings;"), "the refusal takes the place of the warning");
            Assert.That(form, Does.Contain("<ApiErrorAlert Error=\"@(IsWarned ? null : _SaveError)\""), "never said twice");
            Assert.That(form, Does.Contain("@T(\"Tapez {0} pour confirmer\", code)").And.Contain("id=\"dc-confirm-name\""), "code to copy");
            Assert.That(form, Does.Contain("<OperationTargetCard Target=\"target\"/>"), "production to arm, in the same window");
            Assert.That(form, Does.Contain("ModuleSigning.SendAsync(_Api, _Js, () => _Api.CreateDatacenterAsync(request))"), "signed, then sent again");
            Assert.That(form, Does.Contain("ConfirmName = TextRules.NullIfBlank(_ConfirmName)"));
        });
    }

    [Test]
    public void Form_WhenPveAndPbsFormsShareThePage_ShouldUseOneAnchorEach()
    {
        Assert.That(Form(), Does.Contain("private string FeedbackId => IsPbs ? \"pbs-form-feedback\" : \"dc-form-feedback\";"),
            "Datacenters et PBS : les deux fiches sont dans la même page, un repère chacune");
    }
}
