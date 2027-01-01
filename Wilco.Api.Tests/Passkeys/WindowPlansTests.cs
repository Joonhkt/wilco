using Entities.Models;
using Entities.Services;
using Wilco.Connecteur.Proxmox;
using Wilco.Connecteur.Zone;
using Wilco.Connecteur.Zone.Passkeys;
using Wilco.Contrats;

namespace Wilco.Api.Tests.Passkeys;

/// <summary>What a window signs against what its action really sends: the plan of the screen, judged by the code of the connector.</summary>
[TestFixture]
public sealed class WindowPlansTests
{
    private const string Alice = "oid-alice";
    private const string Upid = "UPID:pve1:0000C0DE:0001:66F00000:qmigrate:104:root@pam:";
    private static readonly DateTimeOffset _Now = new(2026, 11, 2, 12, 0, 0, TimeSpan.Zero);

    [TestCase(true, "keyctl", "ssh ct-features", 2)]
    [TestCase(false, "nesting", "ssh ct-features", 2)]
    [TestCase(true, "nesting", "PUT nodes/pve1/lxc/200/config features=nesting=1&swap=1024", 1)]
    public void ForContainerOptions_WhenAFeatureBelongsToRoot_ShouldAlsoSignTheNode(bool unprivileged, string feature, string call, int count)
    {
        var raw = new Dictionary<string, string> { ["unprivileged"] = unprivileged ? "1" : "0", ["swap"] = "512" };
        var plan = PasskeyPlan.ForContainerOptions(200, "pve1", raw, new UpdateContainerOptionsRequest { SwapMb = 1024, Features = [feature] });

        AssertDirect(plan, call, "PUT nodes/pve1/lxc/200/config swap=1024");
        Assert.That((plan.Count, plan.Targets.Contains("nodes/pve1")), Is.EqualTo((count, count == 2)));
        AssertRefused(plan, "ssh@pve2 ct-features", "PUT nodes/pve1/lxc/201/config swap=1024");
    }

    [Test]
    public void ForBackupVolumeEdit_WhenABackupIsProtected_ShouldSignItsStorage()
    {
        var plan = PasskeyPlan.ForBackupVolumeEdit("nas");

        AssertDirect(plan, "PUT nodes/pve1/storage/nas/content/nas%3Abackup%2Fvzdump-qemu-104.vma.zst protected=1");
        AssertRefused(plan, "PUT nodes/pve1/storage/other/content/other%3Abackup%2Fvzdump-qemu-104.vma.zst protected=1");
    }

    [TestCase(GuestType.Qemu, "qemu")]
    [TestCase(GuestType.Lxc, "lxc")]
    public void ForGuestDelete_WhenAKeptOriginalIsLocked_ShouldAlsoSignTheNodeThatUnlocksIt(GuestType type, string path)
    {
        var plan = PasskeyPlan.ForGuestDelete([(type, 104)], lockedOn: ["pve1"]);

        AssertJob(plan, "1173", $"DELETE nodes/pve1/{path}/104 purge=1", "ssh unlock 104");
        AssertRefusedJob(plan, "1173", $"DELETE nodes/pve1/{path}/105 purge=1", "ssh@pve2 unlock 104");
        AssertRefusedJob(PasskeyPlan.ForGuestDelete([(type, 104)]), "1173", "ssh unlock 104");
    }

    [Test]
    public void ForReadyTemplateUndo_WhenTheCopyIsDeleted_ShouldSignItsDeletion()
    {
        var plan = PasskeyPlan.ForReadyTemplate(null, undo: 9001);

        AssertJob(plan, "1173", "POST nodes/pve1/qemu/9001/status/stop", "DELETE nodes/pve1/qemu/9001 purge=1");
        AssertRefusedJob(plan, "1173", "DELETE nodes/pve1/qemu/104 purge=1");
    }

    [TestCase(false, true, false, "PUT nodes/pve1/qemu/9000/config ide2=ceph:cloudinit&serial0=socket")]
    [TestCase(false, true, true, "PUT nodes/pve1/qemu/9000/config ide2=ceph:cloudinit")]
    [TestCase(true, true, false, "PUT nodes/pve1/qemu/9000/config serial0=socket")]
    [TestCase(true, false, true, "PUT nodes/pve1/qemu/9000/config agent=enabled=1")]
    public void ForCloudTemplateFix_WhenATemplateLacksAPart_ShouldSignThatPartOnThisTemplate(bool drive, bool agent, bool console, string call)
    {
        var plan = PasskeyPlan.ForCloudTemplateFix(new CloudTemplateDto { VmId = 9000, Storage = "ceph", CloudInitDrive = drive, Agent = agent, SerialConsole = console });

        AssertDirect(plan, call);
        Assert.That(plan.Gestures, Has.Count.EqualTo(1));
        AssertRefused(plan, call.Replace("9000", "104", StringComparison.Ordinal));
    }

    // Typed: the file, "cicustom", then the save. Moved to another storage: the old file too. Removed: "cicustom", the file, then the save.
    [TestCase(null, null, false, 1)]
    [TestCase(null, null, true, 2)]
    [TestCase("#cloud-config", null, false, 3)]
    [TestCase("#cloud-config", "local", true, 4)]
    [TestCase("#cloud-config", "nas", false, 4)]
    [TestCase("", "local", false, 3)]
    public void ForCloudInit_WhenUserDataIsWritten_ShouldAlsoSignTheNodeAndEachWrite(string? userData, string? previous, bool reboot, int count)
    {
        var plan = PasskeyPlan.ForCloudInit(104, "pve1", new CloudInitUpdateRequest { UserData = userData, UserDataStorage = "local", Reboot = reboot }, previous);

        AssertDirect(plan, "PUT nodes/pve1/qemu/104/config ciuser=a", "PUT nodes/pve1/qemu/104/cloudinit", "POST nodes/pve1/qemu/104/status/reboot");
        if (userData is not null)
            AssertDirect(plan, "ssh snippet-user", "ssh snippet-user-remove", "PUT nodes/pve1/qemu/104/config cicustom=user=local:snippets/a");
        Assert.That((plan.Count, plan.Targets.Contains("nodes/pve1")), Is.EqualTo((count, userData is not null)));
        AssertRefused(plan, "ssh@pve2 snippet-user", "PUT nodes/pve1/qemu/105/config ciuser=a");
    }

    [Test]
    public void ForRamReclaim_WhenTheCacheIsDropped_ShouldAlsoSignTheNodesOfTheVms()
    {
        var plan = PasskeyPlan.ForRamReclaim([(104, "pve1"), (105, "pve1")]);

        AssertJob(plan, "1186", $"ssh guest-run {_CacheDrop}", "vm vm.ballon 104 0");
        Assert.That(plan.Targets, Is.EqualTo(new[] { "qemu/104", "qemu/105", "nodes/pve1" }));
        AssertRefusedJob(plan, "1186", $"ssh@pve2 guest-run {_CacheDrop}");
    }

    [Test]
    public void ForRamReclaim_WhenThereAreTooManyVmsToBeNamed_ShouldStayWellFormed() =>
        Assert.That(PasskeyPlan.ForRamReclaim(Enumerable.Range(100, PasskeyPlan.MaxTargets).Select(id => (id, "pve1"))).Targets, Is.Empty);

    // "Skip" stops the task in the request of the person, not in the job: its own signature, on the node of the task.
    [TestCase(Upid, null, "1199")]
    [TestCase("UPID:pve2:0000C0DE:0001:66F00000:hamigrate:104:root@pam:", Upid, "1199")]
    [TestCase("UPID:pve1:0000C0DE:0001:66F00000:vzmigrate:200:root@pam:", null, "1299")]
    public void ForTaskStop_WhenAStepIsSkipped_ShouldSignTheStopOfItsTaskOnItsNode(string upid, string? progress, string gesture)
    {
        var step = new JobStepDto { Label = "vm", State = JobState.Running, Upid = upid, ProgressUpid = progress };
        var plan = PasskeyPlan.ForTaskStop(JobRules.StepProgressTask(new JobDto { Id = "j", Tool = ToolIds.Migration, Title = "", DatacenterId = "dc", DatacenterName = "dc", RequestedBy = "a" }, step)!);

        AssertDirect(plan, "DELETE nodes/pve1/tasks/UPID%3Apve1%3A1");
        Assert.That(plan.Gestures, Is.EqualTo(new[] { gesture }));
        AssertRefused(plan, "DELETE nodes/pve2/tasks/UPID%3Apve2%3A1");
    }

    [TestCase("1121", ToolIds.Migration)]
    [TestCase("2197", ToolIds.ReturnGuests)]
    public void WithHa_WhenHaDrivesTheGuest_ShouldAlsoSignItsHaResource(string code, string tool)
    {
        GuestSummary[] guests = [Guest(104, "started"), Guest(105, null)];
        var plan = PasskeyPlan.ForGuestsTool(tool, guests.Select(g => (g.Type, g.VmId))).WithHa(guests);

        AssertJob(plan, code, "POST nodes/pve1/qemu/105/migrate target=pve2", "POST cluster/ha/resources/vm%3A104/migrate node=pve1");
        AssertRefusedJob(plan, code, "POST cluster/ha/resources/vm%3A105/migrate node=pve1", "POST cluster/ha/resources/vm%3A106/migrate node=pve1");
    }

    [Test]
    public void WithHa_WhenThereAreTooManyTargets_ShouldKeepTheGuestsAlone()
    {
        var guests = Enumerable.Range(100, 60).Select(id => Guest(id, "started")).ToList();
        var plan = PasskeyPlan.ForGuestsTool(ToolIds.Migration, guests.Select(g => (g.Type, g.VmId))).WithHa(guests);

        Assert.That(plan.Targets, Has.Count.EqualTo(60).And.All.StartsWith("qemu/"));
    }

    private const string _CacheDrop = "vm104:60:4096:c3luYzsgZWNobyAzID4gL3Byb2Mvc3lzL3ZtL2Ryb3BfY2FjaGVzOyBjYXQgL3Byb2MvbWVtaW5mbw==";

    private static GuestSummary Guest(int vmId, string? ha) => new() { DatacenterId = "dc", DatacenterName = "dc", VmId = vmId, Name = $"vm{vmId}", Node = "pve1", Type = GuestType.Qemu, Status = "running", HaState = ha };

    /// <summary>The account, a lost token, the new one and its two rights on the source; the remote and the job on the target.</summary>
    [Test]
    public void ForPbsSyncPair_WhenEachServerIsSigned_ShouldCoverEveryWriteItReceives()
    {
        const string token = "access/users/wilco-sync%40pbs/token/wilco";
        string[] source = ["pbs POST access/users userid=wilco-sync@pbs", $"pbs DELETE {token}", $"pbs POST {token} comment=c", "pbs PUT access/acl path=/&role=DatastoreReader", "pbs PUT access/acl path=/&role=DatastoreReader"];
        string[] target = ["pbs POST config/remote name=r", "pbs POST config/sync id=s"];

        AssertDirect(PasskeyPlan.ForPbsSyncPair(source: true), source);
        AssertDirect(PasskeyPlan.ForPbsSyncPair(source: false), target);
        Assert.That((PasskeyPlan.ForPbsSyncPair(source: true).Count, PasskeyPlan.ForPbsSyncPair(source: false).Count), Is.EqualTo((source.Length, target.Length)));
        AssertRefused(PasskeyPlan.ForPbsSyncPair(source: false), "ssh upgrade");
    }

    /// <summary>The arrival of a move: restored or received there, its network, then its start, under the number of the job.</summary>
    [Test]
    public void ForTool_WhenARelocationArrives_ShouldCoverWhatTheArrivalReceives() =>
        AssertJob(PasskeyPlan.ForTool(ToolIds.Relocation), "1120", "POST nodes/pve2/qemu vmid=104&archive=pbs:backup/vm/104&storage=ceph", "PUT nodes/pve2/qemu/104/config net0=virtio,bridge=vmbr0",
            "POST nodes/pve2/qemu/104/status/start", "POST nodes/pve2/qemu/104/status/reboot");

    [Test]
    public void ForTool_WhenAQDeviceIsAdded_ShouldCoverThePbsThatHostsIt() =>
        AssertJob(PasskeyPlan.ForTool(ToolIds.QDeviceAdd), "2255", "question", "ssh qnetd-install", "ssh qnetd-remove");

    /// <summary>"Schedule an action" on a PBS has the number of its updates: they are signed only when the schedule updates it.</summary>
    [Test]
    public void ForActionPlanRuns_WhenTheTargetIsAPbs_ShouldSignItsUpdatesOnlyIfScheduled()
    {
        var update = OperationCodes.ForTool(ToolIds.PbsUpgrade).ToString();

        Assert.That(PasskeyPlan.ForActionPlanRuns([ActionStepKind.PbsUpdate]).Gestures, Does.Contain(update));
        Assert.That(PasskeyPlan.ForActionPlanRuns([ActionStepKind.PbsGarbageCollect]).Gestures, Does.Not.Contain(update));
        foreach (var page in new[] { "ActionPlannerFormPage.razor.cs", "ActionPlannerPage.razor" })
            Assert.That(RepositoryFiles.ReadSource(Path.Combine(RepositoryFiles.RepositoryRoot(), "Wilco.Web", "Pages", "Tools", page)), Does.Not.Contain("AuditActions.ActionScheduleCreate"), page);
    }

    /// <summary>The script of a node is not replaced under the number of the scheduler: its update is a job of its own, signed when it is scheduled.</summary>
    [Test]
    public void ForActionPlanRuns_WhenTheScriptOfANodeIsUpdated_ShouldSignItsJobOnlyIfScheduled()
    {
        AssertJob(PasskeyPlan.ForActionPlanRuns([ActionStepKind.NodeSshScript]), "2383", "ssh self-update");
        AssertRefusedJob(PasskeyPlan.ForActionPlanRuns([ActionStepKind.NodeSshScript]), "2185", "ssh self-update");
        AssertRefusedJob(PasskeyPlan.ForActionPlanRuns([ActionStepKind.NodeGovernor]), "2383", "ssh self-update");
    }

    private static void AssertDirect(PasskeyPlan plan, params string[] calls) =>
        Assert.That(calls.Where(c => !PlanJudge.Direct(plan, c)), Is.Empty, "refused, signed: " + Said(plan));

    private static void AssertRefused(PasskeyPlan plan, params string[] calls) =>
        Assert.That(calls.Where(c => PlanJudge.Direct(plan, c)), Is.Empty, "accepted, signed: " + Said(plan));

    private static void AssertJob(PasskeyPlan plan, string code, params string[] calls) =>
        Assert.That(calls.Where(c => !PlanJudge.InJob(plan, code, c)), Is.Empty, "refused, signed: " + Said(plan));

    private static void AssertRefusedJob(PasskeyPlan plan, string code, params string[] calls) =>
        Assert.That(calls.Where(c => PlanJudge.InJob(plan, code, c)), Is.Empty, "accepted, signed: " + Said(plan));

    private static string Said(PasskeyPlan plan) => $"{string.Join(' ', plan.Gestures)} [{string.Join(' ', plan.Targets)}] x{plan.Count}";

    /// <summary>The plan of a window before the connector: well formed, then its real call.</summary>
    internal static class PlanJudge
    {
        /// <summary>Call sent in the request itself: under one of the signed numbers.</summary>
        public static bool Direct(PasskeyPlan plan, string call)
        {
            var order = Order("0000", call);
            return Scope(plan).GestesDe(order, WriteOf(order, false), _Now).Any();
        }

        /// <summary>Call of a job, whose number is <paramref name="code" />; <paramref name="created" />: on the guest that this job created.</summary>
        public static bool InJob(PasskeyPlan plan, string code, string call, bool created = false)
        {
            var order = Order(code, call);
            return Scope(plan).Couvre(order, WriteOf(order, created), _Now);
        }

        private static PorteePasskey Scope(PasskeyPlan plan)
        {
            var scope = new PorteePasskey("local", "dc-prod", Alice, plan.Gestures, plan.Targets, plan.Count, _Now.AddMinutes(30), null);
            Assert.That(scope.EstBienFormee(), Is.True, "malformed: " + Said(plan));
            return scope;
        }

        // By default, a guest that the operation did not create: a call allowed only on a created one is refused.
        private static ProxmoxWrite? WriteOf(Ordre order, bool created) => order.Corps switch
        {
            Ecriture e => new ProxmoxWrite(new HttpMethod(e.Methode), e.Chemin, e.Formulaire.Select(c => KeyValuePair.Create(c.Nom, (string?)c.Valeur)))
                { Origine = created ? OrigineInvite.Creee : OrigineInvite.Autre },
            Geste g when CatalogueVm.EstGesteVm(g) => new ProxmoxWrite(HttpMethod.Post, "nodes/pve1/qemu/104/agent/exec", null),
            _ => null
        };

        private static Ordre Order(string code, string call) =>
            new(1, "o-1", _Now, _Now.AddSeconds(30), "local", "dc-prod", new Emetteur(Alice, null, NatureEmetteur.Personne, null, $"{code}1.26A-1"), null, Body(call), null);

        /// <summary><c>METHOD path a=1&amp;b=2</c>, <c>pbs METHOD path a=1</c>, <c>ssh command arguments</c> on pve1, <c>ssh@pve2</c> elsewhere, <c>vm action id force</c>, <c>board action</c>, or <c>question</c> (armed?).</summary>
        private static CorpsOrdre Body(string call) => call.Split(' ') switch
        {
            [var ssh, var command, .. var arguments] when ssh.StartsWith("ssh", StringComparison.Ordinal) =>
                new CommandeNoeud(command, ssh.Split('@') is [_, var node] ? node : "pve1", arguments),
            ["vm", var name, var vmid, var force] => new Geste(name, [new("noeud", "pve1"), new("vmid", vmid), new("force", force)]),
            ["board", var name] => new Geste(name, []),
            ["question"] => new Geste(GestesVeto.Armement, []),
            ["pbs", var method, var path, .. var form] => new Ecriture(CibleEcriture.Pbs, method, path, Form(form), null),
            [var method, var path, .. var form] => new Ecriture(CibleEcriture.Pve, method, path, Form(form), null),
            _ => throw new FormatException(call)
        };

        private static List<ChampFormulaire> Form(string[] fields) =>
            [.. string.Join('&', fields).Split('&').Select(f => f.Split('=', 2)).Where(f => f.Length == 2).Select(f => new ChampFormulaire(f[0], f[1]))];
    }
}
