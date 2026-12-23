using Entities.Constants;
using Entities.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     docs/droits.md keeps the catalog of functions and the built-in roles up to date with the code: each function, its description and each
///     built-in role appear in it.
/// </summary>
[TestFixture]
public sealed class RightsDocsTests
{
    private string _Droits = "";

    [OneTimeSetUp]
    public void ReadDocs()
    {
        for (var dir = new DirectoryInfo(TestContext.CurrentContext.TestDirectory); dir is not null; dir = dir.Parent)
        {
            var path = Path.Combine(dir.FullName, "docs", "droits.md");
            if (File.Exists(path) && File.Exists(Path.Combine(dir.FullName, "Wilco.slnx")))
            {
                _Droits = File.ReadAllText(path);
                return;
            }
        }

        Assert.Fail("docs/droits.md introuvable au-dessus du dossier des tests.");
    }

    [Test]
    public void Droits_ShouldDescribeEveryFunctionOfTheCatalog()
    {
        var missing = FunctionCatalog.All.Where(f => !_Droits.Contains($"**{f.Label}**", StringComparison.Ordinal)
                                                     || !_Droits.Contains(f.Description, StringComparison.Ordinal))
            .Select(f => f.Id).ToList();

        Assert.That(missing, Is.Empty, "docs/droits.md, « Catalogue des fonctions » : une ligne par fonction (libellé en gras, description du catalogue)");
    }

    [Test]
    public void Droits_ShouldDescribeEveryBuiltInRole()
    {
        var missing = FunctionCatalog.BuiltInRoles
            .Where(r => !_Droits.Contains($"| {r.Name} | `{r.Id}` | {r.Description} |", StringComparison.Ordinal))
            .Select(r => r.Id).ToList();

        Assert.That(missing, Is.Empty, "docs/droits.md, « Rôles intégrés » : une ligne par rôle (nom, identifiant, description d'origine)");
    }

    /// <summary>Developer role: the console of a lab VM is still given by hand (docs/labo.md); the role does not have it by default and the help
    /// says so.</summary>
    [Test]
    public void DeveloperRole_WhenItsLaboVmConsoleIsAsked_ShouldNotHaveItByDefaultAndTheHelpShouldSaySo()
    {
        var developer = FunctionCatalog.BuiltInRoles.Single(r => r.Id == Profiles.Developpeur).Functions;
        var line = _Droits.ReplaceLineEndings("\n").Split("\n\n").Single(l => l.StartsWith("**Développeur** n'a pas la console", StringComparison.Ordinal));

        Assert.Multiple(() =>
        {
            Assert.That(developer, Does.Not.Contain(Capabilities.VmConsole));
            Assert.That(line, Does.Contain("**Console des VM**").And.Contain("labo.md#se-connecter"));
        });
    }

}
