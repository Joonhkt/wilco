namespace Wilco.Api.Tests.Web;

/// <summary>
///     Application templates and "Ready to use" wizard (no bUnit here: the guard reads the source, the rule is tested in
///     <c>Entities</c>): API refusals said, wizard states recalculated in the right order.
/// </summary>
[TestFixture]
public sealed class ReadyTemplateDialogTests
{
    private static string Source(params string[] path) => ReadSource(Path.Combine([RepositoryRoot(), "Wilco.Web", .. path])).ReplaceLineEndings("\n");

    private static string Method(string source, string start, string end)
    {
        var from = source.IndexOf(start, StringComparison.Ordinal);
        Assert.That(from, Is.GreaterThanOrEqualTo(0), start);
        var to = source.IndexOf(end, from + start.Length, StringComparison.Ordinal);
        return source[from..(to < 0 ? source.Length : to)];
    }

    [Test]
    public void OpenFromVm_FirstTime_ShouldPickStorageOfVmNode()
    {
        var open = Method(Source("Pages", "Isos", "ReadyTemplateDialog.razor.cs"), "public async Task OpenAsync", "private string Subtitle");

        Assert.That(open.IndexOf("_SourceVm = vmId", StringComparison.Ordinal), Is.GreaterThan(0).And.LessThan(open.IndexOf("_Storage = FirstStorage()", StringComparison.Ordinal)),
            "le stockage se choisit parmi ceux du nœud de la VM : _SourceVm est posé avant");
    }

    [Test]
    public void SelectNode_WhenStorageMissingOnNode_ShouldResetStorage()
    {
        var source = Source("Pages", "Isos", "ReadyTemplateDialog.razor");

        Assert.Multiple(() =>
        {
            Assert.That(source, Does.Contain("ValueChanged=\"v => SelectNode(v)\""), "le nœud choisi passe par SelectNode");
            Assert.That(Method(source, "private void SelectNode", "private async Task NextFromSourceAsync"),
                Does.Contain("_Review = null;").And.Contain("_Storage = ReadyTemplateRules.PickStorage(StorageOptions.Select(o => o.Value), _Storage);"));
        });
    }

    [Test]
    public void Back_ThenOtherSource_ShouldProposeNewName()
    {
        var source = Source("Pages", "Isos", "ReadyTemplateDialog.razor.cs");

        Assert.Multiple(() =>
        {
            foreach (var pick in new[] { "private void PickSource", "private void PickImage", "private void PickVm" })
            {
                var body = Method(source, pick, "    }\n");
                Assert.That(body.IndexOf("_Name = ReadyTemplateRules.ClearProposedName(_Name, _ProposedName);", StringComparison.Ordinal),
                    Is.GreaterThan(0).And.LessThan(body.IndexOf("_Review = null;", StringComparison.Ordinal)), pick);
                Assert.That(body, Does.Contain("_ProposedName = null;"), pick);
                Assert.That(body, Does.Not.Contain("_Review?.Name"), pick + " : la revue renvoie aussi le nom saisi, seul le nom proposé s'efface");
            }
        });
    }

    [Test]
    public void Review_WhenTheNameIsFilledByTheAssistant_ShouldRememberItAsProposed()
    {
        var source = Source("Pages", "Isos", "ReadyTemplateDialog.razor.cs");
        var review = Method(source, "private async Task<bool> ReviewAsync", "private string? SnippetFix");

        Assert.Multiple(() =>
        {
            Assert.That(review, Does.Contain("_Name = review.Name;").And.Contain("_ProposedName = review.Name;"));
            Assert.That(Method(source, "public async Task OpenAsync", "private string Subtitle"), Does.Contain("_ProposedName = null;"));
        });
    }

    [Test]
    public void Answer_ShouldTakeTheDriverFolderFromTheIso()
    {
        var steps = ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Api", "Services", "ReadyTemplateService.Steps.cs"));

        Assert.That(steps, Does.Contain("WindowsUnattend.DriverFolder(request.WindowsIso").And.Not.Contain("DriverFolder(target.Review.Name)"));
    }

    [Test]
    public void PurgeAnswerIsos_WhenTheSameFailureRepeats_ShouldWarnOnlyOnce()
    {
        var purge = Method(ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Api", "Services", "ReadyTemplateService.Steps.cs")), "public async Task<int> PurgeAnswerIsosAsync",
            "// pret-a-l-emploi tag");

        Assert.That(purge, Does.Contain("_PurgeFailed.AddOrUpdate(").And.Contain("logger.LogDebug("));
    }

    [Test]
    public void Delete_WhenRefused_ShouldShowTheError()
    {
        var delete = Method(Source("Pages", "Tools", "AppTemplatesPage.razor"), "private async Task DeleteAsync", "\n    }\n");

        Assert.That(delete, Does.Contain("_Toasts.ShowError(response.Error, T(\"Modèle {0} non supprimé.\", template.Name));"), "le clic ne reste plus muet");
    }

    [Test]
    public void Dump_WhenRefused_ShouldShowTheError()
    {
        var dump = Method(Source("Pages", "Vms", "CloudInitDialog.razor"), "private async Task ToggleDumpAsync", "\n    }\n");

        Assert.That(dump, Does.Contain("_ActionError = response.Success ? null : response.Error;"));
    }

    [Test]
    public void Regenerate_WhenTheAuditEntryIsRefused_ShouldSayIt()
    {
        var regenerate = Method(Source("Pages", "Certificats", "CertificatesPage.razor"), "private async Task RegenerateAsync", "\n    }\n");

        Assert.That(regenerate, Does.Contain("var audited = await _Api.AuditWilcoCertificateAsync(").And
            .Contain("_Toasts.ShowError(audited.Error, T(\"Trace d'audit du certificat non écrite.\"));"));
    }

    [Test]
    public void Request_WhenSecretsShareAName_ShouldNotUseToDictionaryOnTheRows()
    {
        var request = Method(Source("Pages", "Tools", "AppTemplatesPage.razor"), "private AppTemplateSaveRequest Request()", "private IReadOnlyList<string> Problems");

        Assert.That(request, Does.Contain("AppTemplateRules.SecretValues(").And.Not.Contain(".ToDictionary("), "deux secrets de même nom faisaient lever une clé en double");
    }

    [Test]
    public void PurgeAnswerIsos_WhenAnyFailure_ShouldOnlyRememberTheArmingRefusal()
    {
        var purge = Method(ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Api", "Services", "ReadyTemplateService.Steps.cs")), "public async Task<int> PurgeAnswerIsosAsync",
            "// pret-a-l-emploi tag");

        Assert.That(purge, Does.Contain("if (ReadyTemplateRules.RemembersPurgeRefusal(ex.Code))"));
    }
}
