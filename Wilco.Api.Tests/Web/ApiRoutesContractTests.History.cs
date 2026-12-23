namespace Wilco.Api.Tests.Web;

public sealed partial class ApiRoutesContractTests
{
    /// <summary>
    ///     Report history: each client call lands on its own action. A literal controller route that carries the name of a
    ///     report ("vulnerabilities") shadowed the route of the kept runs and the window did not receive the expected list.
    /// </summary>
    [Test]
    public void GetVulnerabilitiesHistory_ShouldBeReachableByClientRoute()
    {
        string ActionOf(string method) => string.Join(",", _Calls.Value.Where(c => c.Method == method)
            .SelectMany(c => _Actions.Value.Where(a => a.Verb == c.Verb && a.Path.IsMatch(c.Path)).Select(a => a.Name)).Distinct());

        Assert.Multiple(() =>
        {
            Assert.That(ActionOf("GetReportRunsAsync"), Is.EqualTo("ReportHistoryController.GetRunsAsync"), "passages gardés d'un rapport, dont les Failles");
            Assert.That(ActionOf("GetVulnerabilityHistoryAsync"), Is.EqualTo("ReportHistoryController.GetVulnerabilitiesAsync"), "failles ouvertes et corrigées");
        });
    }
}
