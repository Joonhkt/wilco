namespace Wilco.Api.Tests.Services;

/// <summary>
///     Guards of the Permissions page and of the sign-in dialogs: retrying rereads what failed, no endless spinner under an error,
///     a proposed scope is an accepted scope, a double click does not relaunch a batch, each pending action goes out.
/// </summary>
[TestFixture]
public sealed class RightsAndSignInMarkupTests
{
    private static string Source(string file) => ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", file)).Replace("\r\n", "\n", StringComparison.Ordinal);

    [TestCase("Pages/Rights/GrantAssistant.razor", "OnRetry=\"RetryPoolsAsync\"", "OnRetry=\"@(() => PickPoolAsync(_PoolId))\"")]
    [TestCase("Pages/Rights/LinkedGroupsTab.razor", "(response.Success ? [] : _Groups)", "(response.Success ? [] : null)")]
    [TestCase("Pages/Rights/LinkedGroupsTab.razor", "        if (_LoadError is null)\n        {\n            <LoadingSpinner Inline/>", "    @if (_Groups is null)\n    {\n        <LoadingSpinner Inline/>")]
    [TestCase("Pages/Rights/LinkedGroupsTab.razor", ".. ObjectGroups.Select(g => new SelectOption<string>(ScopeKey(ScopeType.Group, g.Id), g.Name)",
        "Datacenters.Select(d => new SelectOption<string>(ScopeKey(ScopeType.Datacenter")]
    [TestCase("Pages/Rights/ObjectsTab.razor", "        finally\n        {\n            await OnChanged.InvokeAsync();", "        await LoadAsync();\n        await OnChanged.InvokeAsync();")]
    [TestCase("Pages/Rights/RightsPage.razor.cs", "    private async Task SaveAdminScopesAsync(PrincipalType type, string id)\n    {\n        // Double clic",
        "            var response = await _Api.GrantAsync(request);\n            if (await PendingAsync(response.Error))")]
    [TestCase("Pages/Rights/RolesTab.razor", "        if (_Busy || _Form is not { } form)\n            return;", "        if (_Form is not { } form)\n            return;\n        var request = new RoleUpsertRequest")]
    [TestCase("Pages/Settings/EntraAppDialog.razor", "T(\"Application partagée : votre adresse est ajoutée.\"), withTag: false)", "T(\"Application partagée : votre adresse est ajoutée.\")),")]
    [TestCase("Pages/Settings/SignInProvidersCard.razor", "retire le bouton « Se connecter avec {2} »", "retire le bouton « Se connecter avec Microsoft »")]
    [TestCase("Pages/Settings/ClientDirectoryDialog.razor", "ClientDirectoryRules.PollingDone(state, _RenewStarted, _Rotated)", "public void Dispose() => _Timer?.Dispose();")]
    public void Markup_WhenRead_ShouldHoldTheGuard(string file, string expected, string removed)
    {
        var markup = Source(file);

        Assert.Multiple(() =>
        {
            Assert.That(markup, Does.Contain(expected));
            Assert.That(markup, Does.Not.Contain(removed));
        });
    }
}
