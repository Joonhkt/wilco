namespace Wilco.Api.Tests.Architecture;

/// <summary>Holes of the V9A breakage: each one red in the form without a gate, the same with the gate in the right place green.</summary>
public sealed partial class GuestIdentityGateGuardTests
{
    /// <summary>An interface declared before the partial class: the other partial files still see the constructor's service.</summary>
    [Test]
    public void Guard_WhenTheCtorFileStartsWithAnInterface_ShouldStillSeeTheOtherPartialFiles()
    {
        const string ctor = "namespace Wilco.Api.Services;\n\npublic interface IFakeService\n{\n    Task RunAsync();\n}\n\n" +
                            "internal sealed partial class FakeService(IGuestOperationsService guests) : IFakeService\n{\n}\n";
        const string other = "namespace Wilco.Api.Services;\n\ninternal sealed partial class FakeService\n{\n" +
                             "    public async Task RunAsync(string dc, int vmId, AppUser user, CancellationToken ct)\n    {\n" +
                             "        await guests.DestroyAsync(dc, vmId, user, ct);\n    }\n}\n";
        var faults = GuestWriteScanner.Faults(GuestWriteScanner.Scan([("Services/FakeService.cs", ctor), ("Services/FakeService.Run.cs", other)]),
            new Dictionary<string, string>(), new Dictionary<string, string>(), checkStale: false).ToList();
        Assert.That(faults, Has.One.Contains("FakeService.Run.cs : RunAsync : DestroyAsync sans porte"));
    }

    /// <summary>Two types in one file: each keeps its own receivers.</summary>
    [Test]
    public void Guard_WhenAFileDeclaresTwoClasses_ShouldScanEachWithItsOwnFields()
    {
        const string code = "namespace Wilco.Api.Services;\n\ninternal sealed record Row(int VmId);\n\n" +
                            "internal sealed class Second(IGuestOperationsService ops)\n{\n" +
                            "    public Task GoAsync(string dc, int vmId, AppUser user, CancellationToken ct) => ops.DestroyAsync(dc, vmId, user, ct);\n}\n";
        var faults = GuestWriteScanner.Faults(GuestWriteScanner.Scan([("Services/Two.cs", code)]), new Dictionary<string, string>(),
            new Dictionary<string, string>(), checkStale: false).ToList();
        Assert.That(faults, Has.One.Contains("GoAsync : DestroyAsync sans porte"));
    }

    /// <summary>Local function declared after the launch gate then given as a step: red; gate inside the local function: green.</summary>
    [Test]
    public void Guard_WhenALocalFunctionAfterTheLaunchGateIsUsedAsAStep_ShouldBeAFault()
    {
        const string head = "    public async Task<JobDto> StartAsync(IReadOnlyList<GuestTarget> shown, DatacenterRecord dc, AppUser user, CancellationToken ct)\n    {\n" +
                            "        var gate = await guests.ConfirmShownAsync(shown, ct);\n        await gate.PassAsync(shown[0], ct);\n";
        const string tail = "        return await jobs.StartAsync(\"x\", \"t\", dc, user, [new JobStep(\"x\", KillAsync)], ct);\n    }\n";
        var red = head + "        async Task<string?> KillAsync(CancellationToken token) => (await guests.DestroyAsync(dc.Id, shown[0].VmId, user, token)).Upid;\n" + tail;
        var green = head + "        async Task<string?> KillAsync(CancellationToken token)\n        {\n            await gate.PassAsync(shown[0], token);\n" +
                    "            return (await guests.DestroyAsync(dc.Id, shown[0].VmId, user, token)).Upid;\n        }\n\n" + tail;
        var lambda = head + "        Func<CancellationToken, Task<string?>> kill = async token => (await guests.DestroyAsync(dc.Id, shown[0].VmId, user, token)).Upid;\n" + tail;
        Assert.Multiple(() =>
        {
            Assert.That(SampleFaults(red), Has.One.Contains("DestroyAsync sans porte"));
            Assert.That(SampleFaults(lambda), Has.One.Contains("DestroyAsync sans porte"), "lambda rangé dans une variable");
            Assert.That(SampleFaults(green), Is.Empty);
        });
    }

    /// <summary>Method listed as "immediate" passed as a method group to a step: the caller is named.</summary>
    [Test]
    public void Guard_WhenAListedImmediateMethodIsPassedAsAMethodGroupStep_ShouldNameTheCaller()
    {
        const string body = "    public Task<JobDto> StartAsync(DatacenterRecord dc, AppUser user, CancellationToken ct) =>\n" +
                            "        jobs.StartAsync(\"x\", \"t\", dc, user, [new JobStep(\"x\", KillAsync)], ct);\n\n" +
                            "    private async Task<string?> KillAsync(CancellationToken token) => (await guests.DestroyAsync(\"dc\", 105, null!, token)).Upid;\n";
        Assert.That(SampleFaults(body, new Dictionary<string, string> { ["Services/FakeJobService.cs:KillAsync"] = "immédiate" }),
            Has.One.Contains("StartAsync appelle KillAsync"));
    }

    /// <summary>Gate refusal swallowed by a catch that continues: red; catch that returns (return): green.</summary>
    [Test]
    public void Guard_WhenTheGateRefusalIsSwallowed_ShouldBeAFault()
    {
        static string Body(string handler) =>
            "    public async Task<JobDto> StartAsync(IReadOnlyList<GuestTarget> shown, DatacenterRecord dc, AppUser user, CancellationToken ct)\n    {\n" +
            "        var gate = await guests.ConfirmShownAsync(shown, ct);\n" +
            "        return await jobs.StartAsync(\"x\", \"t\", dc, user, [new JobStep(\"x\", async token =>\n        {\n" +
            $"            try {{ await gate.PassAsync(shown[0], token); }} catch (ApiException) {{ {handler} }}\n" +
            "            return (await guests.DestroyAsync(dc.Id, shown[0].VmId, user, token)).Upid;\n        })], ct);\n    }\n";
        Assert.Multiple(() =>
        {
            Assert.That(SampleFaults(Body("")), Has.One.Contains("DestroyAsync sans porte"));
            Assert.That(SampleFaults(Body("logger.LogWarning(\"x\");")), Has.One.Contains("DestroyAsync sans porte"));
            Assert.That(SampleFaults(Body("return null;")), Is.Empty);
            Assert.That(SampleFaults(Body("throw;")), Is.Empty);
        });
    }
}
