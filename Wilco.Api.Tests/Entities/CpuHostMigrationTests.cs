using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Live migration of a VM with a "host" CPU to a processor of another model: offline instead.</summary>
[TestFixture]
public sealed class CpuHostMigrationTests
{
    private static readonly (string type, bool running, string? source, string? target, bool expected)[] HostModelDiffers_WhenModelsCompared_ShouldWarnOnlyForRunningHostVmOnDifferentModelCases =
    [
        ("host", true, "Xeon Gold 6130", "EPYC 7302", true),
        ("host", true, "Xeon Gold 6130", "xeon gold 6130 ", false),
        ("host", false, "Xeon Gold 6130", "EPYC 7302", false),
        ("x86-64-v2-AES", true, "Xeon Gold 6130", "EPYC 7302", false),
        ("host", true, null, "EPYC 7302", false),
        ("host", true, "Xeon Gold 6130", "", false),
    ];

    [Test]
    public void HostModelDiffers_WhenModelsCompared_ShouldWarnOnlyForRunningHostVmOnDifferentModel()
    {
        var fautes = new List<string>();
        foreach (var (type, running, source, target, expected) in HostModelDiffers_WhenModelsCompared_ShouldWarnOnlyForRunningHostVmOnDifferentModelCases)
        {
            try { Check(type, running, source, target, expected); }
            catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({type}, {running}, {source}, {target}, {expected}) : {e.Message}"); }
        }
        Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

        void Check(string type, bool running, string? source, string? target, bool expected)
        {
            Assert.That(CpuTypeRules.HostModelDiffers(type, running, source, target), Is.EqualTo(expected));
        }
    }
}
