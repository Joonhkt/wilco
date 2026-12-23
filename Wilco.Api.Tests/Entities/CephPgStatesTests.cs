using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Placement groups: a clean PG under background scrubbing stays healthy.</summary>
[TestFixture]
public sealed class CephPgStatesTests
{
    private static readonly (string? state, bool expected)[] IsClean_WhenStateHasOnlyBackgroundChecks_ShouldStayCleanCases =
    [
        ("active+clean", true),
        ("active+clean+scrubbing", true),
        ("active+clean+scrubbing+deep", true),
        ("active+clean+snaptrim", true),
        ("active+clean+snaptrim_wait", true),
        ("active+undersized+degraded", false),
        ("active+clean+remapped", false),
        ("active+recovering+degraded", false),
        ("clean+scrubbing", false),
        ("", false),
        (null, false),
    ];

    [Test]
    public void IsClean_WhenStateHasOnlyBackgroundChecks_ShouldStayClean()
    {
        var fautes = new List<string>();
        foreach (var (state, expected) in IsClean_WhenStateHasOnlyBackgroundChecks_ShouldStayCleanCases)
        {
            try { Check(state, expected); }
            catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({state}, {expected}) : {e.Message}"); }
        }
        Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

        void Check(string? state, bool expected)
        {
            Assert.That(CephPgStates.IsClean(state), Is.EqualTo(expected));
        }
    }
}
