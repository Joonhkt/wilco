namespace Wilco.Api.Tests.Services;

/// <summary>
///     Design of the Lab, Clients, Administration areas and of the palette: the rules that keep truncated texts, boxes of different
///     heights and misaligned cards from coming back.
/// </summary>
[TestFixture]
public sealed class AdminZoneDesignTests
{
    private string _Front = "";

    [OneTimeSetUp]
    public void FindFront()
    {
        for (var dir = new DirectoryInfo(TestContext.CurrentContext.TestDirectory); dir is not null; dir = dir.Parent)
        {
            var front = Path.Combine(dir.FullName, "Wilco.Web");
            if (File.Exists(Path.Combine(dir.FullName, "Wilco.slnx")) && File.Exists(Path.Combine(front, "App.razor")))
            {
                _Front = front;
                break;
            }
        }

        if (_Front.Length == 0)
            Assert.Fail("Wilco.Web/App.razor introuvable au-dessus du dossier des tests.");
    }

    private string Read(string file) => ReadSource(Path.Combine(_Front, file)).Replace("\r\n", "\n", StringComparison.Ordinal);

    [TestCase("Pages/Clients/ClientFormDialog.razor")]
    [TestCase("Pages/Integrations/ReverseProxyDialog.razor")]
    public void FormDialogSelects_WhenNextToInputs_ShouldHaveTheFieldSize(string file)
    {
        var markup = Read(file);

        Assert.That(markup, Does.Contain("<SingleSelect "));
        Assert.That(markup, Does.Not.Contain("Large=").And.Not.Contain("Filter=\"true\""), "Une seule taille de liste de formulaire, celle des champs.");
    }
}
