using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace Wilco.Portail.Tests;

/// <summary>
/// Throwaway folder of the whole portal test run (once per execution): the SQLite databases that do not have their own folder go
/// there, and it is erased at the end, even if tests failed. /tmp is in RAM: nothing must remain there.
/// </summary>
[SetUpFixture]
public sealed class BasesTest
{
    private static readonly Lazy<string> _Dossier = new(() => Directory.CreateTempSubdirectory("portail-tests-").FullName);

    /// <summary>Path of a new database (unique name) in the run's folder.</summary>
    public static string NouvelleBase() => Path.Combine(_Dossier.Value, $"portail-{Guid.NewGuid():N}.db");

    [OneTimeTearDown]
    public void EffacerTout()
    {
        if (!_Dossier.IsValueCreated)
            return;
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(_Dossier.Value, true);
        Assert.That(Directory.Exists(_Dossier.Value), Is.False, "le dossier des bases de test doit être effacé à la fin");
    }
}

[TestFixture]
public sealed partial class BasesTestGardeTests
{
    [GeneratedRegex(@"GetTempPath\(\)\s*,\s*\$?""portail-[^""]*\.db""")]
    private static partial Regex BaseDirecteDansTmp();

    private static string Dossier([CallerFilePath] string ici = "") => Path.GetDirectoryName(ici)!;

    [Test]
    public void Sources_WhenATestCreatesADatabase_ShouldNotDropItDirectlyInTheTempFolder()
    {
        var fautifs = Directory.EnumerateFiles(Dossier(), "*.cs")
            .Where(f => BaseDirecteDansTmp().IsMatch(File.ReadAllText(f)))
            .Select(Path.GetFileName)
            .ToList();

        Assert.That(fautifs, Is.Empty, "une base « portail-*.db » directement dans /tmp n'est jamais effacée : utiliser BasesTest.NouvelleBase()");
    }

    [Test]
    public void NouvelleBase_WhenAsked_ShouldBeUniqueAndInsideARunFolder()
    {
        var a = BasesTest.NouvelleBase();
        var b = BasesTest.NouvelleBase();

        Assert.Multiple(() =>
        {
            Assert.That(a, Is.Not.EqualTo(b));
            Assert.That(Path.GetDirectoryName(a), Is.EqualTo(Path.GetDirectoryName(b)));
            Assert.That(Path.GetDirectoryName(a), Is.Not.EqualTo(Path.GetTempPath().TrimEnd('/')));
            Assert.That(Directory.Exists(Path.GetDirectoryName(a)), Is.True);
        });
    }
}
