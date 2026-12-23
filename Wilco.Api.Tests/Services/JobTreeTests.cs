namespace Wilco.Api.Tests.Services;

/// <summary>Tree of a job's steps: the unreadable output of a step is only toasted on click, not at each reread.</summary>
[TestFixture]
public sealed class JobTreeTests
{
    [Test]
    public void RelectureSilencieuseNeRepeteLeToast()
    {
        var markup = ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", "Shared", "Components", "Proxmox", "JobTree.razor"));

        Assert.Multiple(() =>
        {
            Assert.That(markup, Does.Contain("LoadOutputAsync(int index, bool silent = false)").And.Contain("else if (!silent)"));
            Assert.That(markup, Does.Contain("LoadOutputAsync(auto.Index, silent: true)"), "ouverture d'office au rendu : silencieuse");
            Assert.That(markup, Does.Contain("LoadOutputAsync(index, silent: true)"), "relecture de la minuterie : silencieuse");
            Assert.That(markup, Does.Contain("await LoadOutputAsync(step.Index);"), "le clic d'ouverture garde son toast");
        });
    }
}
