extern alias WilcoWeb;

using System.Globalization;
using WilcoWeb::Wilco.Pages.Tasks;

namespace Wilco.Api.Tests.Web;

/// <summary>"Proxmox tasks" tab: the errors are counted on the loaded tasks, and the tile says so.</summary>
[TestFixture]
public sealed class TaskListScopeTests
{
    private CultureInfo _Before = null!;

    [SetUp]
    public void SetUp() => _Before = CultureInfo.CurrentUICulture;

    [TearDown]
    public void TearDown() => CultureInfo.CurrentUICulture = _Before;

    [TestCase("fr", 300, true, ExpectedResult = "sur les 300 dernières tâches")]
    [TestCase("fr", 1, true, ExpectedResult = "sur la dernière tâche")]
    [TestCase("fr", 120, false, ExpectedResult = "sur 120 tâches")]
    [TestCase("fr", 1, false, ExpectedResult = "sur 1 tâche")]
    [TestCase("en", 300, true, ExpectedResult = "in the last 300 tasks")]
    [TestCase("en", 120, false, ExpectedResult = "in 120 tasks")]
    public string LoadedScope_WhenOlderTasksExistOrNot_ShouldSayWhatIsCounted(string language, int loaded, bool older)
    {
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(language);
        return TaskList.LoadedScope(loaded, older);
    }

    [Test]
    public void ErrorTile_WhenRendered_ShouldGiveTheScopeOfTheLoadedTasks()
    {
        var page = File.ReadAllText(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", "Tasks", "TaskList.razor"));
        var tile = page[page.IndexOf("task-kpi task-kpi-error", StringComparison.Ordinal)..page.IndexOf("task-kpi task-kpi-warning", StringComparison.Ordinal)];

        Assert.That(tile, Does.Contain("Words.Of(counts.Error, T(\"Erreur\"), T(\"Erreurs\"))").And.Contain("@LoadedScope(_Tasks.Count, _OlderCursor is not null)"));
    }
}
