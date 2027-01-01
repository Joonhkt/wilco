using System.Text.RegularExpressions;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Architecture;

/// <summary>
///     A single identity gate: each bulk or queued action on VMs confirmed in a window (power, migration, rollback to the
///     last snapshot, firewall profiles, CPU) goes through <see cref="IGuestOperationsService.ConfirmShownAsync" />, which judges by
///     <c>GuestIdentityRules.Judge</c> (stable markers), never by name alone. Read in the sources (services, MCP tools, controllers).
/// </summary>
[TestFixture]
public sealed partial class GuestIdentityGateGuardTests
{
    /// <summary>Files of the bulk actions that act on VMs shown in a window (or read again on demand, CPU).</summary>
    private static readonly string[] _GatedFiles =
    [
        "Wilco.Api/Services/GuestOperationsService.Bulk.cs", "Wilco.Api/Services/GuestOperationsService.SnapshotLast.cs",
        "Wilco.Api/Services/FirewallProfileService.cs", "Wilco.Api/Services/CpuBulkService.cs", "Wilco.Api/Services/GuestPackagesService.cs",
        "Wilco.Api/Services/ToolsService.cs"
    ];

    /// <summary>Calls that hit a VM: power, migration, snapshot, application of a profile, CPU, operation passed as a parameter.</summary>
    [GeneratedRegex(@"\b(PowerAsync|MigrateAsync|RollbackSnapshotAsync|DeleteSnapshotAsync|ApplyTargetAsync|SetCpuAsync|RebootAsync|ChangeAsync|operation)\(")]
    private static partial Regex Gesture();

    [GeneratedRegex(@"\.PassAsync\(|PassedAsync\(gate|PassGateAsync\(|EnsureSameGuestAsync\(")]
    private static partial Regex Gate();

    /// <summary>Sources of the whole Wilco.Api (services, MCP, hubs, controllers, modules, portal, background tasks), excluding bin and obj.</summary>
    private static List<(string Path, string Source)> ApiSources()
    {
        var root = Path.Combine(RepositoryFiles.RepositoryRoot(), "Wilco.Api");
        return Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(root, f).Replace('\\', '/'))
            .Where(f => !f.StartsWith("bin/", StringComparison.Ordinal) && !f.StartsWith("obj/", StringComparison.Ordinal))
            .Select(f => (f, File.ReadAllText(Path.Combine(root, f)).ReplaceLineEndings("\n"))).ToList();
    }

    /// <summary>
    ///     Positive guard, method by method: each method of Wilco.Api that hits a machine (write action of the operations service,
    ///     Proxmox write on a VM path) goes through the gate before, or appears by name in one of the two lists; an "immediate" method
    ///     that starts leaving the request (job, background, wait, loop) is red, a stale entry too.
    /// </summary>
    [Test]
    public void EveryGuestWrite_WhenAllApiMethodsAreScanned_ShouldPassTheGateOrBeListedByMethod()
    {
        var faults = GuestWriteScanner.Faults(GuestWriteScanner.Scan(ApiSources()), GuestWriteAllowList.Immediate, GuestWriteAllowList.Proven).ToList();
        Assert.That(faults, Is.Empty, string.Join(Environment.NewLine, faults));
    }

    /// <summary>The write surface is read from the interface: the actions the previous guard did not see are part of it.</summary>
    [Test]
    public void Writes_WhenReadFromTheInterface_ShouldIncludeEveryGuestMutatingGesture()
    {
        Assert.Multiple(() =>
        {
            Assert.That(GuestWriteScanner.Writes, Is.SupersetOf(new[]
            {
                "PowerAsync", "MigrateAsync", "DestroyAsync", "ConvertToTemplateAsync", "ConfigureAsync", "MoveDiskAsync", "SetCdromAsync", "SetHaAsync",
                "RollbackSnapshotAsync", "DeleteSnapshotAsync", "CreateSnapshotAsync", "RestoreAsync", "SetCpuAsync", "SetOsTypeAsync", "RamReclaimBalloonAsync",
                "SetFirewallAsync", "UpdateDiskAsync", "BulkPowerJobAsync"
            }));
            Assert.That(GuestWriteScanner.Writes, Has.None.StartWith("Get"));
        });
    }

    private const string _Head =
        "namespace Wilco.Api.Services;\n\ninternal sealed class FakeJobService(IGuestOperationsService guests, IGuestOperationsService guestService, IRateLimiter limiter)\n{\n";

    private static List<string> SampleFaults(string body, IReadOnlyDictionary<string, string>? immediate = null) =>
        GuestWriteScanner.Faults(GuestWriteScanner.Scan([("Services/FakeJobService.cs", _Head + body + "}\n")]), immediate ?? new Dictionary<string, string>(),
            new Dictionary<string, string>(), checkStale: false).ToList();

    /// <summary>Holes of the V8A breakage: each one red (the form without a gate), and the same method with the gate in the right place green.</summary>
    [Test]
    public void Guard_WhenAJobStepIsBuiltWithTargetTypedNew_ShouldNotPassAsImmediate()
    {
        const string body = "    public JobStep Later(string dc, int vmId, AppUser user) =>\n" +
                            "        new(\"x\", async (context, token) => (await guests.DestroyAsync(dc, vmId, user, token)).Upid);\n";
        Assert.That(SampleFaults(body, new Dictionary<string, string> { ["Services/FakeJobService.cs:Later"] = "immédiate" }),
            Has.One.Contains("sort de la requête"));
    }

    [Test]
    public void Guard_WhenTheServiceIsInAnUntypedLocal_ShouldSeeTheWrite()
    {
        const string body = "    public async Task GoAsync(IServiceProvider sp, int vmId, CancellationToken ct)\n    {\n" +
                            "        var ops = sp.GetRequiredService<IGuestOperationsService>();\n        await ops.DestroyAsync(\"dc\", vmId, null!, ct);\n    }\n";
        Assert.That(SampleFaults(body), Has.One.Contains("GoAsync : DestroyAsync sans porte"));
    }

    [Test]
    public void Guard_WhenARawDeleteHasItsPathInAVariable_ShouldSeeTheWrite()
    {
        const string body = "    public async Task GoAsync(IProxmoxClientFactory clients, DatacenterRecord dc, string node, int vmId, CancellationToken ct)\n    {\n" +
                            "        var writer = clients.CreateWriter(dc);\n        var path = $\"nodes/{node}/qemu/{vmId}\";\n" +
                            "        await writer.DeleteAsync(path + \"?purge=1\", ct);\n    }\n";
        Assert.That(SampleFaults(body), Has.One.Contains("GoAsync : DeleteAsync"));
    }

    [Test]
    public void Guard_WhenAListedImmediateMethodFansOutWithWhenAll_ShouldNameIt()
    {
        const string body = "    public Task GoAsync(IReadOnlyList<int> ids, CancellationToken ct) =>\n" +
                            "        Task.WhenAll(ids.Select(id => guests.DestroyAsync(\"dc\", id, null!, ct)));\n";
        Assert.That(SampleFaults(body, new Dictionary<string, string> { ["Services/FakeJobService.cs:GoAsync"] = "immédiate" }),
            Has.One.Contains("sort de la requête"));
    }

    [Test]
    public void Guard_WhenAListedImmediateHelperIsCalledFromAJobStep_ShouldNameTheCaller()
    {
        const string helper = "    private async Task<string?> HitAsync(int vmId, CancellationToken ct) => (await guests.DestroyAsync(\"dc\", vmId, null!, ct)).Upid;\n";
        const string job = "    public JobStep Later(int vmId) =>\n        new JobStep(\"x\", t => HitAsync(vmId, t));\n";
        const string direct = "    public Task<string?> NowAsync(int vmId, CancellationToken ct) => HitAsync(vmId, ct);\n";
        var immediate = new Dictionary<string, string> { ["Services/FakeJobService.cs:HitAsync"] = "immédiate" };
        Assert.Multiple(() =>
        {
            Assert.That(SampleFaults(job + helper, immediate), Has.One.Contains("Later appelle HitAsync"));
            Assert.That(SampleFaults(direct + helper, immediate), Is.Empty);
        });
    }

    [Test]
    public void Guard_WhenTheGatePassesOnceBeforeAWaitAndALoop_ShouldNameIt()
    {
        const string head = "    public async Task GoAsync(IGuestGate gate, GuestTarget shown, IReadOnlyList<int> others, CancellationToken ct)\n    {\n";
        const string once = head + "        await gate.PassAsync(shown, ct);\n        await Task.Delay(TimeSpan.FromHours(2), ct);\n" +
                            "        foreach (var id in others)\n            await guests.DestroyAsync(\"dc\", id, null!, ct);\n    }\n";
        const string each = head + "        foreach (var id in others)\n        {\n            await gate.PassAsync(shown, ct);\n" +
                            "            await guests.DestroyAsync(\"dc\", id, null!, ct);\n        }\n    }\n";
        Assert.Multiple(() =>
        {
            Assert.That(SampleFaults(once), Has.One.Contains("GoAsync : DestroyAsync sans porte"));
            Assert.That(SampleFaults(each), Is.Empty);
        });
    }

    /// <summary>Holes of the V7A breakage given to the analyzer: each action in a job step without a gate is red; the same method with the gate is green.</summary>
    [TestCase("guests.DestroyAsync(dc, vmId, user, token)")]
    [TestCase("guests.ConvertToTemplateAsync(dc, vmId, user, token)")]
    [TestCase("guests.ConfigureAsync(dc, vmId, values, a, b, user, token)")]
    [TestCase("guestService.PowerAsync(dc, vmId, power, user, token)")]
    [TestCase("guests.MoveDiskAsync(dc, vmId, disk, storage, true, user, token)")]
    public void Guard_WhenASampleWriteIsUngated_ShouldNameIt(string call)
    {
        var job = $"    public void Start()\n    {{\n        steps.Add(new JobStep(\"x\", async token => (await {call}).Upid));\n    }}\n";
        var gated = $"    public async Task StartAsync(IReadOnlyList<GuestTarget> shown)\n    {{\n        var gate = await guests.ConfirmShownAsync(shown, ct);\n" +
                    $"        steps.Add(new JobStep(\"x\", async token => {{ await gate.PassAsync(t, token); return (await {call}).Upid; }}));\n    }}\n";
        Assert.Multiple(() =>
        {
            Assert.That(SampleFaults(job), Has.Some.Contains("Start : ").And.Some.Contains("sans porte"));
            Assert.That(SampleFaults(gated), Is.Empty);
        });
    }

    [Test]
    public void Guard_WhenTheGateIsOnlyInAComment_ShouldNameIt()
    {
        var body = "    public async Task RunAsync(IGuestGate gate)\n    {\n        // await gate.PassAsync(t, token);\n        /* gate.PassAsync(t, token); */\n" +
                   "        await guests.PowerAsync(dc, vmId, power, user, token);\n    }\n";
        Assert.That(SampleFaults(body), Has.Some.Contains("RunAsync : PowerAsync sans porte"));
    }

    [Test]
    public void Guard_WhenAnUnrelatedPassAsyncIsCalled_ShouldNameIt()
    {
        var body = "    public async Task RunAsync()\n    {\n        await limiter.PassAsync(t, token);\n        await guests.PowerAsync(dc, vmId, power, user, token);\n    }\n";
        Assert.That(SampleFaults(body), Has.Some.Contains("RunAsync : PowerAsync sans porte"));
    }

    /// <summary>List by method, not by file: a method added next to a listed one is seen; a method listed as "immediate" that goes to the background too.</summary>
    [Test]
    public void Guard_WhenAListedFileGainsAnotherPathOrGoesBackground_ShouldNameIt()
    {
        var immediate = new Dictionary<string, string> { ["Services/FakeJobService.cs:StopAsync"] = "geste immédiat" };
        var listed = "    public async Task StopAsync()\n    {\n        await guests.PowerAsync(dc, vmId, power, user, ct);\n    }\n";
        var added = "    private async Task RunSequenceAsync()\n    {\n        await guests.PowerAsync(dc, vmId, power, user, ct);\n    }\n";
        var background = "    public async Task StopAsync()\n    {\n        _ = Task.Run(() => guests.PowerAsync(dc, vmId, power, user, ct));\n    }\n";
        Assert.Multiple(() =>
        {
            Assert.That(SampleFaults(listed, immediate), Is.Empty);
            Assert.That(SampleFaults(listed + added, immediate), Has.One.Contains("RunSequenceAsync : PowerAsync sans porte"));
            Assert.That(SampleFaults(background, immediate), Has.One.Contains("sort de la requête"));
        });
    }

    /// <summary>A string containing "//" does not hide the call that follows on the line; an interpolation hole remains code.</summary>
    [Test]
    public void StripComments_WhenStringsHoldCommentMarkers_ShouldKeepTheCode()
    {
        var code = GuestWriteScanner.StripComments("var u = \"http://x\"; f($\"a{(b ? \"//\" : c)}d\"); g(); // h()\n/* i() */ j();");
        Assert.Multiple(() =>
        {
            Assert.That(code, Does.Contain("g();").And.Contain("j();").And.Contain("\"http://x\""));
            Assert.That(code, Does.Not.Contain("h()").And.Not.Contain("i()"));
        });
    }

    /// <summary>The guard sees a path without a gate: with the gate removed from a package action, it names it.</summary>
    [Test]
    public void EveryGuestWrite_WhenAGateIsRemovedFromAPath_ShouldNameIt()
    {
        const string path = "Services/GuestPackagesService.cs";
        var sources = ApiSources().Where(f => f.Path.StartsWith("Services/GuestPackagesService", StringComparison.Ordinal)).ToList();
        var source = sources.Single(f => f.Path == path).Source;
        // Gate spotted by its shape (call of the gate helper just before the restart), whatever the spaces and line endings.
        var mutated = Regex.Replace(source, @"await\s+PassGateAsync\(\s*run\s*,\s*ct\s*\)\s*;\s*(?=var\s+result\s*=\s*await\s+guests\s*\.\s*PowerAsync\()", "");
        List<string> Faults(string s) => GuestWriteScanner.Faults(GuestWriteScanner.Scan(sources.Select(f => f.Path == path ? (f.Path, s) : f)),
            GuestWriteAllowList.Immediate, GuestWriteAllowList.Proven, checkStale: false).ToList();
        Assert.Multiple(() =>
        {
            Assert.That(mutated, Is.Not.EqualTo(source), "porte du redémarrage des paquets introuvable dans la source");
            Assert.That(Faults(source), Is.Empty);
            Assert.That(Faults(mutated), Has.Some.Contains("PowerAsync sans porte"));
        });
    }

    private static IEnumerable<string> Sources() =>
        new[] { "Services", "Mcp", "Controllers" }.SelectMany(d => Directory.EnumerateFiles(Path.Combine(RepositoryFiles.RepositoryRoot(), "Wilco.Api", d), "*.cs",
            SearchOption.AllDirectories));

    [Test]
    public void GuestOperations_WhenTheNameOnlyCheckIsLookedFor_ShouldNotExist()
    {
        var methods = typeof(IGuestOperationsService).GetMethods().Select(m => m.Name).ToList();
        Assert.Multiple(() =>
        {
            Assert.That(methods, Has.None.EqualTo("EnsureShownAsync"), "contrôle du nom seul : une VM recréée sous le même nom passerait");
            Assert.That(methods, Has.One.EqualTo(nameof(IGuestOperationsService.ConfirmShownAsync)));
            Assert.That(Sources().Where(f => File.ReadAllText(f).Contains("EnsureShownAsync", StringComparison.Ordinal)), Is.Empty);
        });
    }

    [Test]
    public void Judge_WhenSourcesAreScanned_ShouldBeCalledOnlyByTheGate()
    {
        var callers = Sources().Where(f => File.ReadAllText(f).Contains("GuestIdentityRules.Judge(", StringComparison.Ordinal))
            .Select(f => Path.GetFileName(f)).ToList();
        Assert.That(callers, Is.EqualTo(new[] { "GuestOperationsService.cs" }), "un seul juge : EnsureSameGuestAsync");
    }

    [Test]
    public void GroupedGestures_WhenTheirStepsAreScanned_ShouldEachPassTheGate()
    {
        var faults = new List<string>();
        foreach (var path in _GatedFiles)
        {
            var source = GuestWriteScanner.StripComments(File.ReadAllText(Path.Combine(RepositoryFiles.RepositoryRoot(), path)));
            if (!source.Contains("ConfirmShownAsync(", StringComparison.Ordinal))
                faults.Add($"{path} : aucune confirmation par la porte (ConfirmShownAsync)");
            // Each job step (new JobStep(…)) that hits a VM goes through the gate in its own lambda.
            foreach (var step in Calls(source, "new JobStep("))
                if (Gesture().IsMatch(step) && !Gate().IsMatch(step) && !GatedHelper(source, step))
                    faults.Add($"{path} : étape sans porte : {step[..Math.Min(step.Length, 120)].ReplaceLineEndings(" ")}");
        }

        // The synchronous bulk actions (RunBulkTargetsAsync): the gate just before each operation.
        var bulk = File.ReadAllText(Path.Combine(RepositoryFiles.RepositoryRoot(), "Wilco.Api/Services/GuestOperationsService.Bulk.cs"));
        if (!Regex.IsMatch(bulk, @"await gate\.PassAsync\(target, token\);\s+var result = await operation\(target, token\);"))
            faults.Add("RunBulkTargetsAsync : opération sans porte");
        Assert.That(faults, Is.Empty, string.Join(Environment.NewLine, faults));
    }

    /// <summary>Files that require the shown name (RequireShown): all confirm through the gate (RunBulkAsync does it), none compares the name at the step.</summary>
    [Test]
    public void RequireShown_WhenAFileUsesIt_ShouldAlsoConfirmThroughTheGate()
    {
        var faults = Sources().Where(f => Path.GetFileName(f) != "GuestOperationsService.Bulk.cs")
            .Where(f => File.ReadAllText(f) is var s && s.Contains("RequireShown(", StringComparison.Ordinal) && !s.Contains("ConfirmShownAsync(", StringComparison.Ordinal)
                        && !s.Contains("RunBulkAsync(", StringComparison.Ordinal))
            .ToList();
        Assert.That(faults, Is.Empty);
    }

    /// <summary>Step that delegates to a method of the same file (RebootAsync, ChangeAsync): this method goes through the gate.</summary>
    private static bool GatedHelper(string source, string step)
    {
        foreach (Match call in Regex.Matches(step, @"\b(\w+Async)\("))
        {
            var body = Regex.Match(source, @"private (?:static )?async Task(?:<[^>]+>)? " + call.Groups[1].Value + @"\((?<b>.*?)\n    \}", RegexOptions.Singleline);
            if (body.Success && Gate().IsMatch(body.Groups["b"].Value))
                return true;
        }

        return false;
    }

    /// <summary>Text of each call starting with <paramref name="start" />, up to its closing parenthesis.</summary>
    private static IEnumerable<string> Calls(string source, string start)
    {
        for (var at = source.IndexOf(start, StringComparison.Ordinal); at >= 0; at = source.IndexOf(start, at + 1, StringComparison.Ordinal))
        {
            var depth = 0;
            var end = at + start.Length - 1;
            for (; end < source.Length; end++)
            {
                depth += source[end] switch { '(' => 1, ')' => -1, _ => 0 };
                if (depth == 0)
                    break;
            }

            yield return source[at..Math.Min(end + 1, source.Length)];
        }
    }
}
