using System.Text.RegularExpressions;

namespace Wilco.Api.Tests.Web;

/// <summary>
///     Failed reading (slow API, 5xx, right withdrawn): the screen keeps what it had, shows the error with "Retry" and never replaces it
///     with an empty value ("No key", "No package", "Semaphore not set up", endless spinner, vanished status dot).
/// </summary>
[TestFixture]
public sealed class SettingsReadFailuresGuardTests
{
    private static string Source(string file) => RepositoryFiles.ReadSource(Path.Combine(RepositoryFiles.RepositoryRoot(), "Wilco.Web", file)).ReplaceLineEndings("\n");

    // Component, reading whose response is no longer read through ".Data ?? empty value", retry of the error banner.
    [TestCase("Pages/Settings/AiKeyCard.razor", @"GetAiKeyAsync\(\)\)\.Data \?\?", "LoadAsync")]
    [TestCase("Pages/Settings/AppPackagesCard.razor", @"GetAppPackagesAsync\(\)\)\.Data \?\?", "LoadAsync")]
    [TestCase("Pages/Settings/CloudInitKeysCard.razor", @"GetCloudInitKeysAsync\(\)\)\.Data \?\?", "LoadAsync")]
    [TestCase("Pages/Tools/AppTemplatesPage.razor", @"Get(Launchable)?AppTemplatesAsync\(\)\)\.Data \?\?", "LoadAsync")]
    [TestCase("Pages/Settings/ClientDirectoryCard.razor", @"GetClientDirectoryAsync\(\)\)\.Data \?\?", "ReadAsync")]
    [TestCase("Pages/Ceph/CephRedirect.razor", @"GetCephDatacentersAsync\(_Leave\.Token\)\)\.Data \?\?", "LoadAsync")]
    public void Load_Failure_ShowsError(string file, string swallowed, string retry)
    {
        var source = Source(file);

        Assert.Multiple(() =>
        {
            Assert.That(source, Does.Not.Match(swallowed), "la réponse en échec n'est pas remplacée par une valeur vide");
            Assert.That(source, Does.Match(@"<ApiErrorAlert Error=""_(List)?Error"" OnRetry=""" + retry + @"""/>"), "l'erreur se montre avec « Réessayer »");
        });
    }

    [Test]
    public void Load_Failure_WhenNothingIsKnown_ShouldNotLeaveAnEndlessSpinner()
    {
        Assert.Multiple(() =>
        {
            foreach (var file in new[] { "Pages/Settings/AiKeyCard.razor", "Pages/Settings/AppPackagesCard.razor", "Pages/Settings/CloudInitKeysCard.razor",
                         "Pages/Settings/ClientDirectoryCard.razor" })
                Assert.That(Source(file), Does.Match(@"@if \(_Error is not null\)\s*\{\s*<ApiErrorAlert[^\n]*\n\s*\}\s*else\s*\{\s*<LoadingSpinner Inline/>"),
                    file + " : la roue cède la place à l'erreur");
            Assert.That(Source("Pages/Ceph/CephRedirect.razor"), Does.Match(@"@if \(_Error is null\)\s*\{\s*<LoadingSpinner/>"));
            Assert.That(Source("Pages/Tools/AppTemplatesPage.razor"), Does.Match(@"@if \(_ListError is null\)\s*\{\s*<span class=""text-muted small"">@T\(""Lecture des modèles""\)"));
        });
    }

    [Test]
    public void Refresh_Failure_KeepsLastStatus()
    {
        var source = Source("Pages/Clients/ClientArmingStatus.razor");

        Assert.Multiple(() =>
        {
            Assert.That(source, Does.Not.Match(@"GetClientArmingAsync\(Code\);\s*_Status = response\.Data;"), "un échec de relecture n'efface pas l'état gardé");
            Assert.That(source, Does.Contain("(_Status, _Error) = response.Success ? (response.Data, null) : (_Status, response.Error);"));
            Assert.That(source, Does.Contain(@"<ApiErrorAlert Error=""_Error"" OnRetry=""LoadAsync""/>"));
        });
    }

    [Test]
    public void SemaphoreRead_Failure_ShowsError()
    {
        var form = Source("Pages/Clients/ClientFormDialog.razor");
        var catalog = Source("Pages/Clients/ClientCatalogDialog.razor");

        Assert.Multiple(() =>
        {
            Assert.That(form, Does.Not.Match(@"GetClientSemaphoreEnvironmentsAsync\(\)\)\.Data \?\?"));
            Assert.That(form, Does.Match(@"new ClientSemaphoreChoicesDto \{ Configured = true, Error = read\.Error\?\.Message"), "échec : liste vide avec la raison, pas « non réglé »");
            Assert.That(catalog, Does.Not.Match(@"GetClientCatalogTemplatesAsync\(\)\)\.Data \?\?"));
            Assert.That(catalog, Does.Match(@"new ClientCatalogTemplatesDto \{ Configured = true, Error = templates\.Error\?\.Message"));
        });
    }

    [Test]
    public void OpenJob_WithUnreadableDashboard_ShowsError()
    {
        var source = Source("Pages/Tools/BackupPlannerPage.razor.cs");
        var body = Regex.Match(source, @"private async Task OpenJobAsync\(.*?\n    }\n", RegexOptions.Singleline).Value;

        Assert.Multiple(() =>
        {
            Assert.That(body, Does.Contain("!dashboard.Success || dashboard.Data is not { } data"));
            Assert.That(body.IndexOf("ShowError(dashboard.Error", StringComparison.Ordinal), Is.GreaterThan(0)
                .And.LessThan(body.IndexOf("_Edit = new JobEdit(", StringComparison.Ordinal)), "l'erreur est dite avant d'ouvrir la fenêtre");
            Assert.That(body, Does.Not.Contain("data?.Nodes").And.Not.Contain("data?.Guests"), "plus de listes vides à la place d'une lecture en échec");
        });
    }

    [Test]
    public void Reread_Failure_ShowsAlert()
    {
        var firewall = Source("Pages/Datacenters/DatacenterFirewall.razor");
        var replication = Source("Pages/Datacenters/DatacenterReplicationTab.razor");

        Assert.Multiple(() =>
        {
            Assert.That(Regex.Count(firewall, @"<ApiErrorAlert Error=""_Error"" OnRetry=""LoadAsync""/>"), Is.EqualTo(2),
                "pare-feu : l'erreur se montre aussi quand la liste est déjà affichée");
            Assert.That(Regex.Count(replication, @"<ApiErrorAlert Error=""_Error"" OnRetry=""ReloadAsync""/>"), Is.EqualTo(2),
                "réplication : l'erreur se montre aussi quand la liste est déjà affichée");
        });
    }

    [Test]
    public void FirstHealthFails_ThenPush_ShowsPills()
    {
        var source = Source("Pages/Datacenters/DatacentersPage.razor");

        Assert.That(source, Does.Contain("if (_Health?.Status is not { } known || known.Revision != status.Revision)"),
            "sans Santé lue (première lecture en échec), un résultat poussé la relit");
    }
}
