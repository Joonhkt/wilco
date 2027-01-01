using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Entities.Validation;

namespace Wilco.Api.Tests.Entities;

/// <summary>Arming requested by a token: states, expiry, scope of an approval, request sentence, validation.</summary>
[TestFixture]
public sealed class TokenArmingRulesTests
{
    [Test]
    public void CallContent_WhenTheDescriptionSaysNeverLogged_ShouldOnlyShowAMark()
    {
        using var schema = System.Text.Json.JsonDocument.Parse("""{"properties":{"key":{"description":"PEM private key. Never logged, never returned."},"node":{"description":"Node."}}}""");
        string Content(string key) => TokenArmingRules.CallContent("import", new Dictionary<string, System.Text.Json.JsonElement>
        {
            ["key"] = System.Text.Json.JsonSerializer.SerializeToElement(key), ["node"] = System.Text.Json.JsonSerializer.SerializeToElement("pve1")
        }, schema.RootElement, [1, 2, 3]);

        Assert.Multiple(() =>
        {
            Assert.That(Content("clear-text"), Does.Not.Contain("clear-text").And.Contain("pve1"));
            Assert.That(Content("clear-text"), Is.Not.EqualTo(Content("another")), "another secret, another approval");
        });
    }

    /// <summary>"shutdown" with forceStop ends in a hard stop: only a stop approval covers it.</summary>
    [Test]
    public void Match_WhenShutdownForcesTheStop_ShouldBeTheStopGesture()
    {
        Assert.Multiple(() =>
        {
            Assert.That(TokenArmingRules.Match(HttpMethod.Post, "nodes/pve1/qemu/101/status/shutdown", Form(("forceStop", "1")))?.Gesture, Is.EqualTo(TokenArmingRules.Stop));
            Assert.That(TokenArmingRules.Match(HttpMethod.Post, "nodes/pve1/qemu/101/status/shutdown", Form(("forceStop", "0")))?.Gesture, Is.EqualTo(TokenArmingRules.Shutdown));
            Assert.That(TokenArmingRules.Match(HttpMethod.Post, "nodes/pve1/qemu/101/status/shutdown", Form(("timeout", "60")))?.Gesture, Is.EqualTo(TokenArmingRules.Shutdown));
        });
    }

    private static readonly DateTimeOffset _Now = new(2026, 10, 20, 10, 42, 0, TimeSpan.Zero);

    private static Dictionary<string, string?> Form(params (string Key, string? Value)[] fields) => fields.ToDictionary(f => f.Key, f => f.Value);

    [Test]
    public void State_WhenPendingBeforeOrAfterItsDeadline_ShouldStayPendingOrExpire()
    {
        Assert.Multiple(() =>
        {
            Assert.That(TokenArmingRules.State(TokenArmingState.Pending, _Now.AddMinutes(1), null, _Now), Is.EqualTo(TokenArmingState.Pending));
            Assert.That(TokenArmingRules.State(TokenArmingState.Pending, _Now, null, _Now), Is.EqualTo(TokenArmingState.Expired));
        });
    }

    [Test]
    public void State_WhenGrantedDuringOrAfterTheGrant_ShouldStayGrantedOrExpire()
    {
        Assert.Multiple(() =>
        {
            Assert.That(TokenArmingRules.State(TokenArmingState.Granted, _Now.AddMinutes(-5), _Now.AddMinutes(10), _Now), Is.EqualTo(TokenArmingState.Granted));
            Assert.That(TokenArmingRules.State(TokenArmingState.Granted, _Now.AddMinutes(-5), _Now, _Now), Is.EqualTo(TokenArmingState.Expired));
            Assert.That(TokenArmingRules.State(TokenArmingState.Granted, _Now, null, _Now), Is.EqualTo(TokenArmingState.Expired), "accord sans fin : jamais armé");
            Assert.That(TokenArmingRules.State(TokenArmingState.Refused, _Now.AddMinutes(-5), null, _Now), Is.EqualTo(TokenArmingState.Refused));
        });
    }

    [Test]
    public void GrantMinutes_WhenRequestedOrNot_ShouldStayWithinOneMinuteAndTheMaximum()
    {
        Assert.Multiple(() =>
        {
            Assert.That(TokenArmingRules.GrantMinutes(null, 15), Is.EqualTo(15));
            Assert.That(TokenArmingRules.GrantMinutes(5, 15), Is.EqualTo(5));
            Assert.That(TokenArmingRules.GrantMinutes(60, 15), Is.EqualTo(15));
            Assert.That(TokenArmingRules.GrantMinutes(0, 15), Is.EqualTo(1));
        });
    }

    [TestCase("POST", "nodes/pve1/qemu/101/status/start", TokenArmingRules.Start)]
    [TestCase("POST", "/nodes/pve1/lxc/101/status/shutdown", TokenArmingRules.Shutdown)]
    [TestCase("POST", "nodes/pve1/qemu/101/status/stop", TokenArmingRules.Stop)]
    [TestCase("POST", "nodes/pve1/qemu/101/move_disk", TokenArmingRules.MoveDisk)]
    [TestCase("POST", "nodes/pve1/lxc/101/move_volume", TokenArmingRules.MoveDisk)]
    [TestCase("POST", "nodes/pve1/qemu/101/snapshot", TokenArmingRules.Snapshot)]
    [TestCase("POST", "nodes/pve1/qemu/101/snapshot/avant-maj/rollback", TokenArmingRules.Rollback)]
    [TestCase("DELETE", "nodes/pve1/qemu/101/snapshot/avant-maj", TokenArmingRules.SnapshotDelete)]
    public void Match_WhenAGuestGesture_ShouldGiveTheGestureAndTheVm(string method, string path, string gesture)
    {
        var write = TokenArmingRules.Match(new HttpMethod(method), path, null);

        Assert.That(write, Is.EqualTo(new TokenArmingWrite(gesture, 101, null)));
    }

    [Test]
    public void Match_WhenMigrateOrBackup_ShouldReadTheTargetAndTheSingleVm()
    {
        Assert.Multiple(() =>
        {
            Assert.That(TokenArmingRules.Match(HttpMethod.Post, "nodes/pve2/qemu/101/migrate", Form(("target", "pve3"), ("online", "1"))),
                Is.EqualTo(new TokenArmingWrite(TokenArmingRules.Migrate, 101, "pve3")));
            Assert.That(TokenArmingRules.Match(HttpMethod.Post, "nodes/pve2/vzdump", Form(("vmid", "101"), ("mode", "stop"))),
                Is.EqualTo(new TokenArmingWrite(TokenArmingRules.Backup, 101, null)));
            Assert.That(TokenArmingRules.Match(HttpMethod.Post, "nodes/pve2/vzdump", Form(("all", "1"))), Is.Null, "sauvegarde de tout");
            Assert.That(TokenArmingRules.Match(HttpMethod.Post, "nodes/pve2/vzdump", Form(("vmid", "101"), ("exclude", "102"))), Is.Null);
        });
    }

    [TestCase("POST", "nodes/pve1/qemu/101/config")]
    [TestCase("PUT", "nodes/pve1/qemu/101/config")]
    [TestCase("DELETE", "nodes/pve1/qemu/101")]
    [TestCase("POST", "nodes/pve1/qemu/101/status/start?skiplock=1")]
    [TestCase("POST", "nodes/pve1/qemu/101/../102/status/start")]
    [TestCase("POST", "nodes/pve1/status")]
    [TestCase("POST", "cluster/ha/resources")]
    [TestCase("GET", "nodes/pve1/qemu/101/status/start")]
    [TestCase("POST", "nodes/pve1/qemu/42/status/start")]
    public void Match_WhenNotAGestureAJetonCanAskFor_ShouldGiveNothing(string method, string path)
    {
        Assert.That(TokenArmingRules.Match(new HttpMethod(method), path, null), Is.Null);
    }

    [Test]
    public void Covers_WhenGestureVmOrTargetIsOutOfTheGrant_ShouldRefuse()
    {
        string[] gestures = [TokenArmingRules.Migrate];
        int[] vms = [101, 102];

        Assert.Multiple(() =>
        {
            Assert.That(TokenArmingRules.Covers(gestures, vms, "pve3", new TokenArmingWrite(TokenArmingRules.Migrate, 101, "pve3")), Is.True);
            Assert.That(TokenArmingRules.Covers(gestures, vms, "pve3", new TokenArmingWrite(TokenArmingRules.Migrate, 101, "pve1")), Is.False, "autre nœud");
            Assert.That(TokenArmingRules.Covers(gestures, vms, null, new TokenArmingWrite(TokenArmingRules.Migrate, 102, "pve1")), Is.True, "tout nœud");
            Assert.That(TokenArmingRules.Covers(gestures, vms, null, new TokenArmingWrite(TokenArmingRules.Migrate, 103, "pve3")), Is.False, "autre VM");
            Assert.That(TokenArmingRules.Covers(gestures, vms, null, new TokenArmingWrite(TokenArmingRules.Stop, 101, null)), Is.False, "autre geste");
            Assert.That(TokenArmingRules.Covers(gestures, vms, null, null), Is.False, "écriture non reconnue");
        });
    }

    [TestCase(TokenArmingRules.Start, Capabilities.VmPower)]
    [TestCase(TokenArmingRules.Stop, Capabilities.VmPower)]
    [TestCase(TokenArmingRules.Migrate, Capabilities.VmMigrate)]
    [TestCase(TokenArmingRules.MoveDisk, Capabilities.VmDisks)]
    [TestCase(TokenArmingRules.Backup, Capabilities.VmBackups)]
    [TestCase(TokenArmingRules.Rollback, Capabilities.VmSnapshots)]
    [TestCase(TokenArmingRules.SnapshotDelete, Capabilities.VmSnapshotsDelete)]
    [TestCase(TokenArmingRules.Config, Capabilities.VmConfig)]
    [TestCase(TokenArmingRules.AddNetwork, Capabilities.VmConfig)]
    [TestCase(TokenArmingRules.Create, Capabilities.VmCreate)]
    [TestCase(TokenArmingRules.Delete, Capabilities.VmCreate)]
    [TestCase(TokenArmingRules.Relocate, Capabilities.VmMigrate)]
    [TestCase(TokenArmingRules.BackupJob, Capabilities.NodesMaintenance)]
    [TestCase(TokenArmingRules.NodeCertificate, Capabilities.Certificates)]
    [TestCase(TokenArmingRules.IsoDelete, Capabilities.VmCreate)]
    [TestCase(TokenArmingRules.HaRuleDelete, Capabilities.NodesMaintenance)]
    [TestCase(TokenArmingRules.IsoEject, Capabilities.VmConfig)]
    [TestCase(TokenArmingRules.DefenderOff, Capabilities.VmConfig)]
    [TestCase(TokenArmingRules.HaRemains, Capabilities.VmHa)]
    [TestCase(TokenArmingRules.ReplicationDelete, Capabilities.NodesMaintenance)]
    [TestCase(TokenArmingRules.Notes, Capabilities.VmConfig)]
    [TestCase(TokenArmingRules.RemoveDisk, Capabilities.VmConfig)]
    [TestCase(TokenArmingRules.Firewall, Capabilities.VmConfig)]
    [TestCase(TokenArmingRules.ContainerConvert, Capabilities.VmBackups)]
    [TestCase(TokenArmingRules.HaRemove, Capabilities.VmHa)]
    [TestCase(TokenArmingRules.Unlock, Capabilities.VmConfig)]
    [TestCase(TokenArmingRules.PbsMuteRestart, Capabilities.PbsOperate)]
    [TestCase(TokenArmingRules.TaskStop, Capabilities.TasksStop)]
    [TestCase(TokenArmingRules.HealthReplicate, Capabilities.NodesMaintenance)]
    [TestCase(TokenArmingRules.StoragePurge, Capabilities.NodesMaintenance)]
    [TestCase(TokenArmingRules.CephOsdRemove, Capabilities.NodesMaintenance)]
    [TestCase(TokenArmingRules.PbsSyncPair, Capabilities.Datacenters)]
    [TestCase(TokenArmingRules.PbsGroupDelete, Capabilities.PbsOperate)]
    [TestCase(TokenArmingRules.RestoreToNewVm, Capabilities.VmCreate)]
    [TestCase(TokenArmingRules.FileRestore, Capabilities.VmBackups)]
    [TestCase(TokenArmingRules.FirewallRuleDelete, Capabilities.NodesMaintenance)]
    [TestCase(TokenArmingRules.CpuBulk, Capabilities.Tools)]
    [TestCase(TokenArmingRules.UpdatesRefresh, Capabilities.NodesUpdate)]
    [TestCase(TokenArmingRules.JobContinue, Capabilities.Datacenters)]
    [TestCase(TokenArmingRules.CorosyncLinkRemove, Capabilities.NodesMaintenance)]
    [TestCase(TokenArmingRules.SdnApply, Capabilities.NodesMaintenance)]
    [TestCase(TokenArmingRules.MaintenanceStart, Capabilities.NodesMaintenance)]
    [TestCase(TokenArmingRules.BmcPowerOff, Capabilities.NodesMaintenance)]
    [TestCase(TokenArmingRules.MaintenanceMajor, Capabilities.NodesMaintenance)]
    [TestCase(TokenArmingRules.PlannerRun, Capabilities.NodesMaintenance)]
    [TestCase(TokenArmingRules.NodeScriptUpdate, Capabilities.IntegrationsManage)]
    [TestCase(TokenArmingRules.PbsNag, Capabilities.PbsOperate)]
    [TestCase(TokenArmingRules.GuestErrors, Capabilities.VmCommand)]
    [TestCase(TokenArmingRules.DockerBulkPower, Capabilities.VmPower)]
    [TestCase(TokenArmingRules.DockerApply, Capabilities.VmCommand)]
    [TestCase(TokenArmingRules.DockerRevert, Capabilities.VmConfig)]
    [TestCase(TokenArmingRules.DatacenterEdit, Capabilities.Datacenters)]
    [TestCase(TokenArmingRules.ClientSequence, Capabilities.ClientsUpdate)]
    [TestCase(TokenArmingRules.ClientDestroy, Capabilities.ClientsDestroy)]
    [TestCase(TokenArmingRules.ClientNetwork, Capabilities.ClientsDeploy)]
    [TestCase(TokenArmingRules.ClientSheetDelete, Capabilities.ClientsRegistry)]
    [TestCase("format", null)]
    public void Capability_WhenAGesture_ShouldGiveTheFunctionTheApiChecks(string gesture, string? capability)
    {
        Assert.That(TokenArmingRules.Capability(gesture), Is.EqualTo(capability));
    }

    [Test]
    public void Gestures_WhenListed_ShouldEachHaveAFunction()
    {
        Assert.That(TokenArmingRules.Gestures.Where(g => TokenArmingRules.Capability(g.Id) is null), Is.Empty);
    }

    [Test]
    public void CoversTool_WhenAGestureOfAnMcpTool_ShouldMatchItsVmOrItsNameAndItsTargetNode()
    {
        string[] onVm = [TokenArmingRules.Config];
        string[] create = [TokenArmingRules.Create];
        string[] migrate = [TokenArmingRules.Migrate];
        int[] vms = [101];

        Assert.Multiple(() =>
        {
            Assert.That(TokenArmingRules.CoversTool(onVm, vms, [], null, TokenArmingRules.Config, 101, null, null), Is.True);
            Assert.That(TokenArmingRules.CoversTool(onVm, vms, [], null, TokenArmingRules.Config, 102, null, null), Is.False, "autre VM");
            Assert.That(TokenArmingRules.CoversTool(onVm, vms, [], null, TokenArmingRules.AddDisk, 101, null, null), Is.False, "autre geste");
            Assert.That(TokenArmingRules.CoversTool(create, [], ["web01"], null, TokenArmingRules.Create, null, "web01", null), Is.True);
            Assert.That(TokenArmingRules.CoversTool(create, [], ["web01"], null, TokenArmingRules.Create, null, "web02", null), Is.False, "autre nom");
            Assert.That(TokenArmingRules.CoversTool(migrate, vms, [], "pve2", TokenArmingRules.Migrate, 101, null, "pve2"), Is.True);
            Assert.That(TokenArmingRules.CoversTool(migrate, vms, [], "pve2", TokenArmingRules.Migrate, 101, null, "pve3"), Is.False, "autre nœud");
        });
    }

    [Test]
    public void CoversTool_WhenAToolApplyGrantNamesOneTool_ShouldCoverOnlyThatToolOnItsVms()
    {
        string[] tool = [TokenArmingRules.ToolApply];
        int[] vms = [101, 102];
        string[] names = ["web01", "evacuate", "onboot"];
        Assert.Multiple(() =>
        {
            Assert.That(TokenArmingRules.CoversTool(tool, vms, names, null, TokenArmingRules.ToolApply, 102, "onboot", null), Is.True);
            Assert.That(TokenArmingRules.CoversTool(tool, vms, names, null, TokenArmingRules.ToolApply, 102, "evacuate", null), Is.False,
                "une VM nommée comme l'outil ne l'accorde pas");
            Assert.That(TokenArmingRules.CoversTool(tool, vms, names, null, TokenArmingRules.ToolApply, 103, "onboot", null), Is.False, "autre VM");
            Assert.That(TokenArmingRules.CoversTool(tool, vms, ["web01", "web02"], null, TokenArmingRules.ToolApply, 101, "onboot", null), Is.False,
                "accord sans nom d'outil");
            Assert.That(TokenArmingValidator.Create(new TokenArmingRequestCreate { Gestures = [TokenArmingRules.ToolApply], VmIds = [101, 102], Names = ["onboot"] }, 15,
                tool: true), Is.Null, "un outil nommé, plusieurs VM");
            Assert.That(TokenArmingValidator.Create(new TokenArmingRequestCreate { Gestures = [TokenArmingRules.ToolApply], VmIds = [101], Names = ["onboot", "ha"] }, 15,
                tool: true), Is.Not.Null, "un seul outil par demande");
        });
    }

    [Test]
    public void CoversTool_WhenACommandGrantNamesAContainer_ShouldCoverNeitherTheVmNorAnotherContainer()
    {
        string[] command = [TokenArmingRules.Command];
        Assert.Multiple(() =>
        {
            Assert.That(TokenArmingRules.CoversTool(command, [101], ["web01", "nginx"], null, TokenArmingRules.Command, 101, "nginx", null), Is.True);
            Assert.That(TokenArmingRules.CoversTool(command, [101], ["web01", "nginx"], null, TokenArmingRules.Command, 101, "redis", null), Is.False, "autre conteneur");
            Assert.That(TokenArmingRules.CoversTool(command, [101], ["web01", "nginx"], null, TokenArmingRules.Command, 101, null, null), Is.False, "la VM elle-même");
            Assert.That(TokenArmingRules.CoversTool(command, [101], ["web01"], null, TokenArmingRules.Command, 101, "nginx", null), Is.False, "accord sur la VM seule");
        });
    }

    // What the person approves must not hide a part of the command: right-to-left mark, zero-width space, carriage return.
    [Test]
    public void DescribeContent_WhenTheCommandHoldsInvisibleCharacters_ShouldShowThem()
    {
        var text = TokenArmingRules.DescribeContent("Lancer", "echo a\r\nrm\u202E -f\u200B x", full: true);

        Assert.That(text, Does.Contain("echo a\\u{000D} ⏎ rm\\u{202E} -f\\u{200B} x"));
    }

    [Test]
    public void Match_WhenAnMcpOnlyGesture_ShouldNeverRecognizeAWrite()
    {
        // The actions of the MCP tools only apply to the tool: the veto still recognizes neither config, nor deletion, nor clone.
        Assert.Multiple(() =>
        {
            Assert.That(TokenArmingRules.Match(HttpMethod.Put, "nodes/pve1/qemu/101/config", Form(("memory", "4096"))), Is.Null);
            Assert.That(TokenArmingRules.Match(HttpMethod.Delete, "nodes/pve1/qemu/101", null), Is.Null);
            Assert.That(TokenArmingRules.Match(HttpMethod.Post, "nodes/pve1/qemu/101/clone", Form(("newid", "150"))), Is.Null);
        });
    }

    [Test]
    public void Validator_WhenAnMcpOnlyGestureOrAName_ShouldAcceptItFromAToolOnly()
    {
        var config = new TokenArmingRequestCreate { Gestures = [TokenArmingRules.Config], VmIds = [101] };
        var create = new TokenArmingRequestCreate { Gestures = [TokenArmingRules.Create], Names = ["web01"] };

        Assert.Multiple(() =>
        {
            Assert.That(TokenArmingValidator.Create(config, 15), Is.Not.Null, "par l'API : geste inconnu");
            Assert.That(TokenArmingValidator.Create(config, 15, tool: true), Is.Null);
            Assert.That(TokenArmingValidator.Create(create, 15, tool: true), Is.Null);
            Assert.That(TokenArmingValidator.Create(create with { VmIds = [101] }, 15, tool: true), Is.Not.Null, "créer : un nom, pas de VM");
            Assert.That(TokenArmingValidator.Create(create with { Names = [] }, 15, tool: true), Is.Not.Null);
            Assert.That(TokenArmingValidator.Create(config with { Names = ["x"] }, 15, tool: true), Is.Not.Null, "un nom pour un geste sur une VM");
            // Stack or containers of a host VM named freely (action and names), one VM, without comma.
            var bulk = new TokenArmingRequestCreate { Gestures = [TokenArmingRules.DockerBulkChange], VmIds = [101], Names = ["remove web-1 web-2"] };
            Assert.That(TokenArmingValidator.Create(bulk, 15, tool: true), Is.Null);
            Assert.That(TokenArmingValidator.Create(bulk with { Names = ["remove a,b"] }, 15, tool: true), Is.Not.Null, "virgule refusée");
            Assert.That(TokenArmingValidator.Create(bulk with { VmIds = [101, 102] }, 15, tool: true), Is.Not.Null, "une seule VM hôte");
            Assert.That(TokenArmingValidator.Create(new TokenArmingRequestCreate { Gestures = [TokenArmingRules.DockerRestart], VmIds = [101], Names = ["a b"] }, 15,
                tool: true), Is.Not.Null, "restart_container garde la règle d'un nom de conteneur");
        });
    }

    [Test]
    public void Validator_WhenAFreeNamedToolGesture_ShouldTakeAnyNameWithoutCommaAlone()
    {
        TokenArmingRequestCreate Iso(params string[] names) => new() { Gestures = [TokenArmingRules.IsoDelete], Names = names };

        Assert.Multiple(() =>
        {
            Assert.That(TokenArmingValidator.Create(Iso("local:iso/debian_13.iso"), 15, tool: true), Is.Null, "volume d'ISO : deux-points, barre, souligné");
            Assert.That(TokenArmingValidator.Create(Iso("a,b"), 15, tool: true), Is.Not.Null, "virgule : séparateur de la liste des noms");
            Assert.That(TokenArmingValidator.Create(Iso("x", "y"), 15, tool: true), Is.Not.Null, "un seul objet par demande");
            Assert.That(TokenArmingValidator.Create(Iso(new string('a', 201)), 15, tool: true), Is.Not.Null);
            Assert.That(TokenArmingValidator.Create(Iso("x"), 15), Is.Not.Null, "geste d'outil : jamais par l'API");
            Assert.That(TokenArmingValidator.Create(new TokenArmingRequestCreate { Gestures = [TokenArmingRules.IsoDelete, TokenArmingRules.Pool], Names = ["x"] }, 15,
                tool: true), Is.Not.Null, "seul dans sa demande");
            Assert.That(TokenArmingValidator.Create(new TokenArmingRequestCreate { Gestures = [TokenArmingRules.Create], Names = ["web_01"] }, 15, tool: true),
                Is.Not.Null, "créer une VM garde la règle d'un nom de VM");
        });
    }

    [TestCase("a, b\tc", "a b c")]
    [TestCase("  x  ", "x")]
    public void ObjectName_WhenTextHasCommasOrBlanks_ShouldGiveAValidName(string text, string expected)
    {
        var name = TokenArmingRules.ObjectName(text);

        Assert.Multiple(() =>
        {
            Assert.That(name, Is.EqualTo(expected));
            Assert.That(TokenArmingRules.IsObjectName(name), Is.True);
        });
    }

    [Test]
    public void Gestures_WhenToolGestures_ShouldBeMcpOnlyAndNeverRecognizedByTheVeto()
    {
        string[] ids = [TokenArmingRules.NodeCertificate, TokenArmingRules.IsoDelete, TokenArmingRules.Replication, TokenArmingRules.DefenderOn, TokenArmingRules.HaRemains];

        Assert.That(ids.Select(TokenArmingRules.FindGesture), Has.All.Matches<TokenArmingGesture?>(g => g is { McpOnly: true }));
    }

    [Test]
    public void Describe_WhenMigrationToANode_ShouldSayItInOneSentence()
    {
        var text = TokenArmingRules.Describe([TokenArmingRules.Migrate], ["cob-app1", "cob-app2", "cob-db1"], "cob-pve3");

        Assert.That(text, Is.EqualTo("Migrer cob-app1, cob-app2, cob-db1 vers cob-pve3"));
    }

    [Test]
    public void SplitAndJoin_WhenStored_ShouldRoundTrip()
    {
        Assert.Multiple(() =>
        {
            Assert.That(TokenArmingRules.SplitIds(TokenArmingRules.Join(new[] { 101, 102 })), Is.EqualTo(new[] { 101, 102 }));
            Assert.That(TokenArmingRules.SplitText(TokenArmingRules.Join(new[] { "start", "migrate" })), Is.EqualTo(new[] { "start", "migrate" }));
        });
    }

    [Test]
    public void Validator_WhenRequestIsIncomplete_ShouldExplainWhy()
    {
        TokenArmingRequestCreate Valid() => new() { Gestures = [TokenArmingRules.Migrate], VmIds = [101], TargetNode = "pve3", Minutes = 15 };

        Assert.Multiple(() =>
        {
            Assert.That(TokenArmingValidator.Create(Valid(), 15), Is.Null);
            Assert.That(TokenArmingValidator.Create(Valid() with { Gestures = [] }, 15), Is.Not.Null);
            Assert.That(TokenArmingValidator.Create(Valid() with { Gestures = ["format-disk"] }, 15), Does.Contain("format-disk"));
            Assert.That(TokenArmingValidator.Create(Valid() with { VmIds = [] }, 15), Is.Not.Null);
            Assert.That(TokenArmingValidator.Create(Valid() with { VmIds = [42] }, 15), Does.Contain("42"));
            Assert.That(TokenArmingValidator.Create(Valid() with { Gestures = [TokenArmingRules.Start] }, 15), Is.Not.Null, "nœud cible sans migration");
            Assert.That(TokenArmingValidator.Create(Valid() with { TargetNode = "pve 3" }, 15), Is.Not.Null);
            Assert.That(TokenArmingValidator.Create(Valid() with { Minutes = 60 }, 15), Is.Not.Null);
        });
    }

    [Test]
    public void Create_WhenTheVmIdIsZeroOrAListIsNull_ShouldAnswerAValidationError()
    {
        var zero = new TokenArmingRequestCreate { Gestures = ["start"], VmIds = [0] };
        var nullNames = new TokenArmingRequestCreate { Gestures = ["start"], VmIds = [101], Names = null! };

        Assert.Multiple(() =>
        {
            Assert.That(TokenArmingValidator.Create(zero, 60),
                Is.EqualTo(string.Format(System.Globalization.CultureInfo.CurrentCulture, global::Entities.Resources.Messages.Error_TokenArming_BadVmId, 0)));
            Assert.That(TokenArmingValidator.Create(nullNames, 60), Is.Null, "« names: null » : aucune liste nommée");
            Assert.That(TokenArmingValidator.Normalized(nullNames).Names, Is.Empty);
        });
    }
}
