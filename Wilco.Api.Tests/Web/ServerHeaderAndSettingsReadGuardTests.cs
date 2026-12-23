namespace Wilco.Api.Tests.Web;

[TestFixture]
public sealed class ServerHeaderAndSettingsReadGuardTests
{
    private static IEnumerable<string> WebSources() =>
        Directory.EnumerateFiles(Path.Combine(RepositoryRoot(), "Wilco.Web"), "*.*", SearchOption.AllDirectories)
            .Where(f => (f.EndsWith(".cs", StringComparison.Ordinal) || f.EndsWith(".razor", StringComparison.Ordinal))
                        && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                        && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal));

    // A single reading of the public settings (PublicSettingsState, shared and cached); each component calling it made one more per page.
    [Test]
    public void GetPublicSettingsAsync_WhenSearchedInTheWebProject_ShouldBeCalledOnlyByPublicSettingsState()
    {
        var callers = WebSources().Where(f => File.ReadAllText(f).Contains("GetPublicSettingsAsync", StringComparison.Ordinal))
            .Select(Path.GetFileName).Order().ToList();

        Assert.That(callers, Is.EquivalentTo(new[] { "ProxmoxApiClient.Settings.cs", "PublicSettingsState.cs" }));
    }

    // No "Server: Kestrel" header (api, interface, portal).
    [TestCase("Wilco.Api", "Program.cs")]
    [TestCase("Wilco.Web", "Program.cs")]
    [TestCase("Wilco.Portail", "KestrelPortail.cs")]
    public void Kestrel_WhenConfigured_ShouldNotSendTheServerHeader(string project, string file) =>
        Assert.That(File.ReadAllText(Path.Combine(RepositoryRoot(), project, file)), Does.Contain("AddServerHeader = false"));
}
