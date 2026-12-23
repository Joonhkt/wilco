using System.Text.RegularExpressions;

namespace Wilco.Api.Tests.Architecture;

/// <summary>
///     R18 qualification (V14A breakage): an identity is only built in one place (GuestOperationsService.Baseline), which requires the tasks
///     and the offline nodes; a new identity capture can therefore no longer forget OfflineNodes (case of ConfirmShownAsync before R18).
/// </summary>
[TestFixture]
public sealed partial class GuestIdentityBaselineGuardTests
{
    [GeneratedRegex(@"\bnew\s+GuestIdentity\s*\(")]
    private static partial Regex ExplicitNew();

    // Method or property that returns a GuestIdentity through a target-typed construction "=> new(…".
    [GeneratedRegex(@"GuestIdentity\??>?\s+\w+\s*\([^)]*\)\s*=>\s*new\s*\(")]
    private static partial Regex TargetTypedNew();

    [GeneratedRegex(@"\bwith\s*\{[^}]*\bOfflineNodes\s*=")]
    private static partial Regex WithBaseline();

    private static IEnumerable<(string Path, string Code)> ApiSources()
    {
        var root = Path.Combine(RepositoryFiles.RepositoryRoot(), "Wilco.Api");
        return Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                        && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Select(f => (Path.GetRelativePath(root, f), File.ReadAllText(f)));
    }

    [Test]
    public void Api_WhenAnIdentityIsBuilt_ShouldGoThroughTheSingleBaselineHelper()
    {
        var sources = ApiSources().ToList();
        var explicitNews = sources.SelectMany(s => ExplicitNew().Matches(s.Code).Select(_ => s.Path)).ToList();
        var targetTyped = sources.Where(s => TargetTypedNew().IsMatch(s.Code)).Select(s => s.Path).ToList();
        var withs = sources.Where(s => WithBaseline().IsMatch(s.Code)).Select(s => s.Path).ToList();
        Assert.Multiple(() =>
        {
            Assert.That(explicitNews, Is.EqualTo(new[] { Path.Combine("Services", "GuestOperationsService.cs") }),
                "une seule construction de GuestIdentity, dans Baseline (tâches et nœuds hors ligne exigés)");
            Assert.That(targetTyped, Is.Empty, "aucune GuestIdentity construite par « => new( » hors de Baseline");
            Assert.That(withs, Is.Empty, "OfflineNodes jamais changé après coup par « with »");
        });
    }

    [Test]
    public void Baseline_ShouldRequireTheOfflineNodesOfEveryCapture()
    {
        var code = File.ReadAllText(Path.Combine(RepositoryFiles.RepositoryRoot(), "Wilco.Api", "Services", "GuestOperationsService.cs"));
        var bulk = File.ReadAllText(Path.Combine(RepositoryFiles.RepositoryRoot(), "Wilco.Api", "Services", "GuestOperationsService.Bulk.cs"));
        Assert.Multiple(() =>
        {
            Assert.That(code, Does.Contain("IReadOnlyList<string>? offlineNodes) =>").And.Contain("OfflineNodes = offlineNodes"));
            // Grouped gate (maintenance, bulk actions): read once per datacenter and passed to Baseline.
            Assert.That(bulk, Does.Contain("var offline = await OfflineNodesAsync(datacenter, ct);").And.Contain("ReplacingTasks(tasks, t.VmId), offline)"));
        });
    }
}
