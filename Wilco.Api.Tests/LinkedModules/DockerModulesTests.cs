using Wilco.Api.LinkedModules;

namespace Wilco.Api.Tests.LinkedModules;

public sealed class DockerModulesTests
{
    // The module gives the last lines of a work each time: some come again, some went by unseen.
    [TestCase("", "ab", "ab")]
    [TestCase("ab", "ab", "")]
    [TestCase("ab", "abc", "c")]
    [TestCase("abc", "bcd", "d")]
    [TestCase("abc", "xyz", "xyz")]
    public void Fresh_ShouldGiveTheLinesThatWereNotThereBefore(string before, string now, string added) =>
        Assert.That(DockerModules.Fresh(LinesOf(before), LinesOf(now)), Is.EqualTo(LinesOf(added)));

    private static string[] LinesOf(string letters) => [.. letters.Select(l => l.ToString())];
}
