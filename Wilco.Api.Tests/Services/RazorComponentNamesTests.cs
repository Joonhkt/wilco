namespace Wilco.Api.Tests.Services;

/// <summary>
///     Interface: two Razor components never carry the same name, even in different folders. Otherwise a
///     <c>&lt;NodeLoadCard … /&gt;</c> tag may target the other component (depending on the <c>@using</c> in effect): it compiles, but the page
///     crashes at render ("does not have a property matching the name … "), like a node's page.
/// </summary>
[TestFixture]
public sealed class RazorComponentNamesTests
{
    [Test]
    public void RazorComponents_ShouldHaveUniqueNames()
    {
        var root = RepositoryRoot();
        var separator = Path.DirectorySeparatorChar;
        var duplicates = Directory.GetFiles(Path.Combine(root, "Wilco.Web"), "*.razor", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{separator}bin{separator}", StringComparison.Ordinal) && !f.Contains($"{separator}obj{separator}", StringComparison.Ordinal))
            .Where(f => !string.Equals(Path.GetFileName(f), "_Imports.razor", StringComparison.Ordinal))
            .GroupBy(f => Path.GetFileNameWithoutExtension(f), StringComparer.Ordinal)
            .Where(g => g.Count() > 1)
            .Select(g => $"{g.Key} : {string.Join(", ", g.Select(f => Path.GetRelativePath(root, f)))}")
            .ToList();

        Assert.That(duplicates, Is.Empty, "Composants Razor de même nom : renommer l'un d'eux.");
    }
}
