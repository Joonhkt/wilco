namespace Wilco.Contrats.Tests;

[TestFixture]
public sealed class DependancesTests
{
    [Test]
    public void GetReferencedAssemblies_WhenContractIsBuilt_ShouldReferenceTheBclOnly()
    {
        string[] references = [.. typeof(Ordre).Assembly.GetReferencedAssemblies().Select(a => a.Name ?? "")];

        Assert.That(references.Where(n => !n.StartsWith("System", StringComparison.Ordinal) && n != "netstandard"), Is.Empty);
    }
}
