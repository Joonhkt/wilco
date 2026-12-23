namespace Wilco.Api.Tests;

/// <summary>
///     Guards that read a component read it in full: markup, code-behind and every other partial. Without that, a
///     "must not contain" guard goes blind, without failing, the day a code-behind is split.
/// </summary>
[TestFixture]
public sealed class RepositoryFilesTests
{
    private string _Folder = "";

    [SetUp]
    public void SetUp()
    {
        _Folder = Path.Combine(Path.GetTempPath(), "wilco-composant-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_Folder);
        Write("Fiche.razor", "<p>balisage</p>");
        Write("Fiche.razor.cs", "partial class Fiche { /* principal */ }");
        Write("Fiche.Actions.razor.cs", "partial class Fiche { /* actions */ }");
        Write("Fiche.razor.Etat.cs", "partial class Fiche { /* etat */ }");
        Write("FicheVoisine.razor", "<p>voisine</p>");
        Write("FicheVoisine.razor.cs", "partial class FicheVoisine { /* autre composant */ }");
        Write("Seule.razor", "<p>seule</p>");
        Write("notes.md", "texte");
    }

    [TearDown]
    public void TearDown() => Directory.Delete(_Folder, true);

    [Test]
    public void Component_WhenTheCodeBehindIsSplit_ShouldReadTheMarkupAndEveryPartial()
    {
        var text = Component(In("Fiche.razor"));

        Assert.Multiple(() =>
        {
            Assert.That(text, Does.StartWith("<p>balisage</p>"));
            Assert.That(text, Does.Contain("principal").And.Contain("actions").And.Contain("etat"));
            Assert.That(text, Does.Not.Contain("autre composant"), "un composant au nom qui commence pareil n'est pas lu");
        });
    }

    [Test]
    public void Component_WhenThereIsNoCodeBehind_ShouldReadTheMarkupAlone() =>
        Assert.That(Component(In("Seule.razor")), Is.EqualTo("<p>seule</p>"));

    [Test]
    public void ComponentCode_WhenAskedByAnyOfItsFiles_ShouldReadEveryPartialWithoutTheMarkup()
    {
        foreach (var name in new[] { "Fiche.razor", "Fiche.razor.cs", "Fiche.Actions.razor.cs" })
        {
            var code = ComponentCode(In(name));

            Assert.That(code, Does.Contain("principal").And.Contain("actions").And.Contain("etat").And.Not.Contain("balisage"), name);
        }
    }

    [Test]
    public void ComponentCodeFiles_WhenSplit_ShouldListTheMainFileFirstAndEachFileOnce() =>
        Assert.That(ComponentCodeFiles(In("Fiche.razor")).Select(Path.GetFileName),
            Is.EqualTo(new[] { "Fiche.razor.cs", "Fiche.Actions.razor.cs", "Fiche.razor.Etat.cs" }));

    [Test]
    public void ReadSource_WhenGivenAComponentOrItsCodeBehind_ShouldWidenToThePartials()
    {
        Assert.Multiple(() =>
        {
            Assert.That(ReadSource(In("Fiche.razor")), Is.EqualTo(Component(In("Fiche.razor"))));
            Assert.That(ReadSource(In("Fiche.razor.cs")), Is.EqualTo(ComponentCode(In("Fiche.razor"))));
            Assert.That(ReadSource(In("Fiche.Actions.razor.cs")), Does.Contain("actions").And.Not.Contain("principal"),
                "un partiel demandé par son nom est lu seul : les balayages de dossier ne lisent rien deux fois");
            Assert.That(ReadSource(In("notes.md")), Is.EqualTo("texte"));
        });
    }

    /// <summary>
    ///     The guards' folder scans look for <c>*.razor.cs</c>: a component partial named otherwise (<c>X.Actions.cs</c>)
    ///     would escape them. So every code file of a component is named <c>X.razor.cs</c> or <c>X.Part.razor.cs</c>.
    /// </summary>
    [Test]
    public void WebComponents_WhenTheirCodeIsSplit_ShouldNameEveryPartialDotRazorDotCs()
    {
        var web = Path.Combine(RepositoryRoot(), "Wilco.Web");
        var separator = Path.DirectorySeparatorChar;
        var faults = Directory.EnumerateFiles(web, "*.razor", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{separator}obj{separator}", StringComparison.Ordinal) && !f.Contains($"{separator}bin{separator}", StringComparison.Ordinal))
            .SelectMany(ComponentCodeFiles)
            .Where(f => !f.EndsWith(".razor.cs", StringComparison.Ordinal))
            .Select(f => Path.GetRelativePath(web, f).Replace('\\', '/'))
            .ToList();

        Assert.That(faults, Is.Empty, "partiel de composant à nommer X.Partie.razor.cs (vu par les gardes qui balaient *.razor.cs)");
    }

    private string In(string name) => Path.Combine(_Folder, name);

    private void Write(string name, string text) => File.WriteAllText(In(name), text);
}
