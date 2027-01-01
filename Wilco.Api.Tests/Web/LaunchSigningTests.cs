extern alias WilcoWeb;

using System.Reflection;
using System.Text.RegularExpressions;
using Entities.Interfaces;
using Entities.Models;
using Entities.Services;
using Microsoft.AspNetCore.Components;
using Wilco.Api.Tests.Passkeys;
using WilcoWeb::Wilco.Pages.Datacenters;
using WilcoWeb::Wilco.Pages.Vms;
using WilcoWeb::Wilco.Services;

namespace Wilco.Api.Tests.Web;

/// <summary>"New VM" and "Add a node" in production armed by passkey: what each launch signs, judged by the code of the connector on the real calls.</summary>
[TestFixture]
public sealed class LaunchSigningTests
{
    [TestCase("Vm", false, "1171", "POST nodes/pve1/qemu vmid=12041&name=web", "POST nodes/pve1/qemu/9000/clone newid=12041&full=1",
        "POST nodes/pve1/storage/local/download-url content=iso&filename=virtio-win.iso", "ssh snippet-agent")]
    [TestCase("Lxc", false, "1271", "POST nodes/pve1/aplinfo storage=local&template=debian-13", "POST nodes/pve1/lxc vmid=12041&hostname=web")]
    [TestCase("Lxc", true, "1283", "ssh helper-lxc")]
    [TestCase("Stack", false, "1571")]
    // Script chosen for a container, then back to a VM.
    [TestCase("Vm", true, "1171", "POST nodes/pve1/qemu vmid=12041&name=web")]
    public async Task NewVm_WhenAKindIsChosen_ShouldSignWhatItCreates(string kind, bool script, string code, params string[] calls)
    {
        await using var dialog = await NewVmAsync(kind, script);

        var plan = Plan(dialog);

        Assert.That(plan?.Gestures, Is.EqualTo(new[] { code }));
        Assert.That((plan!.Count, WindowPlansTests.PlanJudge.Direct(plan, "question")), Is.EqualTo((1, true)));
        Assert.That(calls.Where(c => !WindowPlansTests.PlanJudge.InJob(plan, code, c)), Is.Empty);
    }

    [TestCase("Vm", "1171", "PUT nodes/pve1/qemu/12041/config net0=virtio,bridge=v20&cores=2", "PUT nodes/pve1/qemu/12041/cloudinit",
        "PUT nodes/pve1/qemu/12041/resize disk=scsi0&size=+8G", "POST nodes/pve1/qemu/12041/config scsi1=ceph:32", "POST nodes/pve1/qemu/12041/status/start")]
    [TestCase("Lxc", "1271", "POST nodes/pve1/lxc/12041/status/start")]
    public async Task NewVm_WhenTheGuestIsCreated_ShouldOnlyCoverThatOne(string kind, string code, params string[] calls)
    {
        await using var dialog = await NewVmAsync(kind, false);

        var plan = Plan(dialog);

        Assert.That(plan, Is.Not.Null);
        Assert.That(calls.Where(c => !WindowPlansTests.PlanJudge.InJob(plan!, code, c, created: true)), Is.Empty, "the guest of this job");
        Assert.That(calls.Where(c => WindowPlansTests.PlanJudge.InJob(plan!, code, c)), Is.Empty, "another guest");
    }

    private static IEnumerable<TestCaseData> Launches()
    {
        yield return new TestCaseData(NodeWizard.JoinPlan, "2371", new[] { "ssh join" }, new[] { "ssh upgrade" }).SetArgDisplayNames("join");
        yield return new TestCaseData(NodeWizard.UpgradePlan, "2381", new[] { "ssh upgrade" }, new[] { "ssh join" }).SetArgDisplayNames("upgrade");
        yield return new TestCaseData(NodeWizard.HaTestPlan, "2321",
            new[] { "POST nodes/pve1/qemu/104/migrate target=pve2", "POST cluster/ha/resources/vm%3A104/migrate node=pve2" }, new[] { "ssh join" }).SetArgDisplayNames("HA test");
    }

    [TestCaseSource(nameof(Launches))]
    public void NodeWizard_WhenAJobStarts_ShouldSignItsNumberOnly(PasskeyPlan plan, string code, string[] calls, string[] refused)
    {
        Assert.That((string.Join(' ', plan.Gestures), plan.Count, WindowPlansTests.PlanJudge.Direct(plan, "question")), Is.EqualTo((code, 1, true)));
        Assert.That(calls.Where(c => !WindowPlansTests.PlanJudge.InJob(plan, code, c)), Is.Empty);
        Assert.That(refused.Where(c => WindowPlansTests.PlanJudge.InJob(plan, code, c)), Is.Empty);
    }

    [TestCase(true, false, true)]
    [TestCase(true, true, true)]
    [TestCase(false, true, false)]
    public async Task NodeSignButton_WhenClicked_ShouldSignItsPlanFirstOnlyUnderAPasskey(bool passkey, bool ready, bool signs)
    {
        var launched = 0;
        await using var button = await MigrationDialogsRenderTests.RenderAsync<NodeSignButton>(NodeApi(), new Dictionary<string, object>
        {
            ["Wizard"] = Wizard(passkey), ["Ready"] = ready, ["Plan"] = NodeWizard.HaTestPlan, ["Icon"] = "bi-send-check", ["CssClass"] = "btn-outline-secondary",
            ["OnLaunch"] = EventCallback.Factory.Create(new object(), () => launched++), ["ChildContent"] = (RenderFragment)(b => b.AddContent(0, "Lancer le test"))
        });
        Assert.That(Disabled(button.Html, "Lancer le test"), Is.False);

        await button.InvokeAsync("ClickAsync");
        var (asked, before) = (button.Html.Contains("Votre passkey signe", StringComparison.Ordinal), launched);
        if (signs)
            await button.InvokeAsync("LaunchAsync");

        Assert.That((asked, before, launched), Is.EqualTo((signs, signs ? 0 : 1, 1)));
        Assert.That(Disabled(button.Html, "Lancer le test"), Is.False, "the button is back: a job that failed is signed again");
    }

    // "Arm" of the window signs the addition: under a passkey, these three do not wait for it.
    [TestCase("versions", true, false)]
    [TestCase("versions", false, true)]
    [TestCase("clock", true, true)]
    public async Task Checks_WhenTheWindowIsNotArmed_ShouldOnlyOfferTheUpgradeUnderAPasskey(string code, bool passkey, bool disabled)
    {
        await using var step = await MigrationDialogsRenderTests.RenderAsync<NodeChecksStep>(NodeApi(), Step(passkey));
        step.SetField("_Open", code);
        await step.RenderAsync();

        Assert.That(Disabled(step.Html[step.Html.IndexOf("Laisser", StringComparison.Ordinal)..], "Corriger"), Is.EqualTo(disabled));
    }

    [TestCase("Rejoindre", true)]
    [TestCase("Rejoindre", false)]
    [TestCase("Lancer le test", true)]
    [TestCase("Lancer le test", false)]
    public async Task Cluster_WhenTheWindowIsNotArmed_ShouldOnlyOfferItsJobsUnderAPasskey(string label, bool passkey)
    {
        await using var step = await MigrationDialogsRenderTests.RenderAsync<NodeClusterStep>(NodeApi(joined: label != "Rejoindre"), Step(passkey));
        step.SetField("_Password", "s3cret");
        await step.RenderAsync();

        Assert.That(Disabled(step.Html, label), Is.EqualTo(!passkey));
    }

    [TestCase("NodeChecksStep", "UpgradePlan", "FixAsync(check)")]
    [TestCase("NodeClusterStep", "JoinPlan", "JoinAsync")]
    [TestCase("NodeClusterStep", "HaTestPlan", "HaTestAsync")]
    public void NodeSignButton_WhenAStepUsesIt_ShouldCarryThePlanOfItsJob(string step, string plan, string launch)
    {
        var markup = File.ReadAllText(Path.Combine(RepoRoot(), "Wilco.Web", "Pages", "Datacenters", step + ".razor"));

        Assert.That(Regex.Matches(markup, "<NodeSignButton [^\\n]*").Select(m => m.Value), Has.One.Contains($"NodeWizard.{plan}\"").And.One.Contains(launch));
    }

    private static async Task<ComponentHarness<NewVmDialog>> NewVmAsync(string kind, bool script)
    {
        var dialog = await MigrationDialogsRenderTests.RenderAsync<NewVmDialog>(MigrationDialogsRenderTests.Api(),
            new Dictionary<string, object> { ["Datacenter"] = MigrationDialogsRenderTests._Datacenter });
        dialog.SetField("_Kind", Enum.Parse(typeof(NewVmDialog).GetField("_Kind", BindingFlags.Instance | BindingFlags.NonPublic)!.FieldType, kind));
        dialog.SetField("_FromScript", script);
        return dialog;
    }

    private static PasskeyPlan? Plan(ComponentHarness<NewVmDialog> dialog) => ((OperationTarget)dialog.Call("get_Target")!).Passkey;

    private static NodeWizard Wizard(bool passkey) => new(MigrationDialogsRenderTests._Datacenter) { Name = "pve3", Address = "10.0.0.13", Passkey = passkey };

    private static Dictionary<string, object> Step(bool passkey) => new() { ["Wizard"] = Wizard(passkey), ["Ready"] = false };

    /// <summary>Is the button that ends with this label greyed out?</summary>
    private static bool Disabled(string html, string label) =>
        Regex.Match(html, $@"<button(?<attributes>[^>]*)>(?:(?!</button>).)*{label}\s*</button>", RegexOptions.Singleline) is { Success: true } button
            ? button.Groups["attributes"].Value.Contains(" disabled", StringComparison.Ordinal)
            : throw new AssertionException($"no button {label}: {html}");

    private static IProxmoxApiClient NodeApi(bool joined = false)
    {
        var api = MigrationDialogsRenderTests.Api();
        api.GetArmingChallengeAsync("dc1", Arg.Any<CancellationToken>()).Returns(ApiResponse<ArmingChallengeDto>.Ok(new ArmingChallengeDto { Passkey = true }));
        api.GetMyPasskeysAsync(Arg.Any<CancellationToken>()).Returns(ApiResponse<PasskeysDto>.Ok(new PasskeysDto
        {
            Items = [new PasskeyDto { Id = "k1", Name = "Clé", AddedAt = DateTimeOffset.UnixEpoch }], Available = true
        }));
        api.GetNodeChecksAsync("dc1", Arg.Any<NodeJoinRequest>(), Arg.Any<CancellationToken>()).Returns(ApiResponse<NodeChecksDto>.Ok(new NodeChecksDto
        {
            Datacenter = MigrationDialogsRenderTests._Datacenter, Node = "pve3",
            Checks =
            [
                new NodeCheckDto { Code = "versions", Label = "Versions", State = NodeCheckState.Fix, Message = "", Change = "3 paquets", Job = true },
                new NodeCheckDto { Code = "clock", Label = "Horloge", State = NodeCheckState.Fix, Message = "", Change = "NTP" }
            ]
        }));
        api.GetNodeClusterStateAsync("dc1", Arg.Any<NodeStepRequest>(), Arg.Any<CancellationToken>()).Returns(ApiResponse<NodeClusterStateDto>.Ok(new NodeClusterStateDto
        {
            Datacenter = MigrationDialogsRenderTests._Datacenter, Node = "pve3", Joined = joined, Member = "pve1",
            HaCandidates = [new NodeHaCandidateDto(104, "web", "pve1")]
        }));
        return api;
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Wilco.slnx")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Wilco.slnx introuvable");
    }
}
