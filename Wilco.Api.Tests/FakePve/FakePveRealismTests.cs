using Microsoft.AspNetCore.TestHost;
using Wilco.FakePve;

namespace Wilco.Api.Tests.FakePve;

/// <summary>Refusals of the fake Proxmox in the real format: at the call (400, synchronous 500) or in the task (UPID then exitstatus), never one for the other.</summary>
[TestFixture]
public sealed class FakePveRealismTests
{
    private static FakePveState State(FakePveOptions? options = null) =>
        new(options ?? new FakePveOptions { ClusterName = "pve-test", Seed = 1, NodeCount = 3, TaskDuration = TimeSpan.Zero });

    private static string Exit(FakePveState state, FakeGuest guest, string upid)
    {
        _ = state.Resources();
        return (string)state.TaskStatus(guest.Node, upid)["exitstatus"]!;
    }

    [Test]
    public void CreateSnapshot_WhenNameAlreadyUsed_ShouldReturnATaskThatFails()
    {
        var state = State();
        var guest = state.Guest("pve-node-01", "qemu", 100);
        state.CreateSnapshot(guest, "avant", null, false);
        _ = state.Resources();

        var upid = state.CreateSnapshot(guest, "avant", null, false);

        Assert.That(Exit(state, guest, upid), Is.EqualTo("snapshot name 'avant' already used"));
    }

    [Test]
    public void CreateSnapshot_WhenNameIsReserved_ShouldRefuseAtCallTime()
    {
        var state = State();
        var guest = state.Guest("pve-node-01", "qemu", 100);

        Assert.That(() => state.CreateSnapshot(guest, "current", null, false), Throws.TypeOf<FakePveException>().With.Property("Status").EqualTo(400));
    }

    [Test]
    public void DeleteSnapshot_WhenUnknown_ShouldReturnATaskThatFails()
    {
        var state = State();
        var guest = state.Guest("pve-node-01", "qemu", 100);

        var upid = state.DeleteSnapshot(guest, "absent");

        Assert.That(Exit(state, guest, upid), Is.EqualTo("snapshot 'absent' does not exist"));
    }

    [Test]
    public void Power_WhenGuestLocked_ShouldReturnATaskThatFailsWithoutTheVmNumber()
    {
        var state = State();
        var guest = state.Guest("pve-node-01", "qemu", 100);
        guest.Status = "stopped";
        guest.Lock = "backup";

        var upid = state.Power(guest, "start", 180, false, false);

        Assert.That(Exit(state, guest, upid), Is.EqualTo("VM is locked (backup)"));
        Assert.That(guest.Status, Is.EqualTo("stopped"));
    }

    [Test]
    public void DestroyCephPool_WhenDeletionDisabled_ShouldReturnATaskThatFails()
    {
        var state = State();
        var pool = (string)state.CephPools("pve-node-01")[0]["pool_name"]!;
        var upid = state.DestroyCephPool("pve-node-01", pool, false);

        _ = state.Resources();

        Assert.That((string)state.TaskStatus("pve-node-01", upid)["exitstatus"]!, Does.Contain("pool deletion is disabled"));
    }

    [Test]
    public void SetConfig_WhenGuestLocked_ShouldRefuse()
    {
        var state = State();
        var guest = state.Guest("pve-node-01", "qemu", 100);
        guest.Lock = "backup";

        Assert.That(() => state.SetConfig(guest, new Dictionary<string, string> { ["cores"] = "4" }),
            Throws.TypeOf<FakePveException>().With.Message.EqualTo("VM is locked (backup)"));
    }

    [Test]
    public void SetConfig_WhenKeyUnknown_ShouldAnswer400WithErrors()
    {
        var state = State();
        var guest = state.Guest("pve-node-01", "qemu", 100);

        FakePveException? caught = null;
        try
        {
            state.SetConfig(guest, new Dictionary<string, string> { ["cores"] = "77", ["coress"] = "4" });
        }
        catch (FakePveException ex)
        {
            caught = ex;
        }

        Assert.That(caught, Is.Not.Null);
        Assert.That(caught!.Status, Is.EqualTo(400));
        Assert.That(caught.Message, Is.EqualTo("Parameter verification failed."));
        Assert.That(caught.Errors!["coress"], Does.Contain("not defined in schema"));
        Assert.That(guest.Config["cores"], Is.Not.EqualTo("77"), "rien d'écrit");
    }

    [Test]
    public void Destroy_WhenGuestLocked_ShouldRefuse()
    {
        var state = State();
        var guest = state.Guest("pve-node-01", "qemu", 100);
        guest.Status = "stopped";
        guest.Lock = "backup";

        Assert.That(() => state.Destroy(guest), Throws.TypeOf<FakePveException>().With.Message.EqualTo("VM is locked (backup)"));
    }

    [Test]
    public void ConvertToTemplate_WhenVmHasSnapshots_ShouldRefuse()
    {
        var state = State();
        var guest = state.Guest("pve-node-01", "qemu", 100);
        guest.Status = "stopped";
        state.CreateSnapshot(guest, "avant", null, false);
        _ = state.Resources();

        Assert.That(() => state.ConvertToTemplate(guest), Throws.TypeOf<FakePveException>().With.Message.Contains("contains snapshots"));
    }

    [Test]
    public void UpdatePool_WhenVmAlreadyMemberOrNotMember_ShouldRefuseAndWriteNothing()
    {
        var state = State();
        state.CreatePool("p1", null);
        state.UpdatePool("p1", null, "100", false);
        var added = state.Pools().First(p => (string)p["poolid"]! == "p1");

        Assert.That(() => state.UpdatePool("p1", "nouveau", "100", false), Throws.TypeOf<FakePveException>().With.Message.Contains("already a pool member"));
        Assert.That(() => state.UpdatePool("p1", null, "101", true), Throws.TypeOf<FakePveException>().With.Message.Contains("not a pool member"));
        Assert.That(() => state.UpdatePool("p1", null, null, false, false, "absent-storage"), Throws.TypeOf<FakePveException>().With.Message.Contains("does not exist"));
        Assert.That((string?)state.Pools().First(p => (string)p["poolid"]! == "p1").GetValueOrDefault("comment") ?? "", Is.Not.EqualTo("nouveau"), "refus : pas de mise à jour à moitié");
        Assert.That(added, Is.Not.Null);
    }

    [Test]
    public void SdnUpdateZone_WhenTokenLacksSdnAllocate_ShouldAnswer403()
    {
        var state = State(new FakePveOptions { ClusterName = "pve-test", Seed = 1, NodeCount = 3, TaskDuration = TimeSpan.Zero, DeniedPrivileges = ["SDN.Allocate"] });

        Assert.That(() => state.SdnUpdateZone("z", new Dictionary<string, string>()), Throws.TypeOf<FakePveException>().With.Property("Status").EqualTo(403));
        Assert.That(() => state.SdnApply(), Throws.TypeOf<FakePveException>().With.Property("Status").EqualTo(403));
    }

    [Test]
    public void Param_ShouldCarryTheFieldInErrorsLikeProxmox()
    {
        var ex = FakePveException.Param("pg_num", "value must have a minimum value of 8");

        Assert.That(ex.Status, Is.EqualTo(400));
        Assert.That(ex.Message, Is.EqualTo("Parameter verification failed."));
        Assert.That(ex.Errors!["pg_num"], Is.EqualTo("value must have a minimum value of 8"));
    }

    [Test]
    public void DecodeQuotedPrintable_WhenUtf8SequencesAndSoftBreaks_ShouldRestoreTheText()
    {
        Assert.That(FakeMailParser.DecodeQuotedPrintable("Pr=C3=AAt =\r\npour demain"), Is.EqualTo("Prêt pour demain"));
    }

    [Test]
    public async Task Authorize_WhenRedirectUriNotRegistered_ShouldRefuseTheRequest()
    {
        await using var app = FakeServicesApp.Build(new FakeServicesOptions
        {
            SmtpPort = -1,
            OpenId = new FakeOpenIdOptions { RedirectUris = ["http://localhost:8085/signin/callback"] }
        }, configure: builder => builder.WebHost.UseTestServer());
        await app.StartAsync();
        using var client = app.GetTestServer().CreateClient();
        const string Rest = "&response_type=code&client_id=wilco&scope=openid&code_challenge=abc&code_challenge_method=S256";

        using var good = await client.GetAsync("/oidc/authorize?redirect_uri=http%3A%2F%2Flocalhost%3A8085%2Fsignin%2Fcallback" + Rest);
        using var bad = await client.GetAsync("/oidc/authorize?redirect_uri=http%3A%2F%2Fevil.example.com%2Fcb" + Rest);

        Assert.That(good.StatusCode, Is.EqualTo(System.Net.HttpStatusCode.OK));
        Assert.That(bad.StatusCode, Is.EqualTo(System.Net.HttpStatusCode.BadRequest));
    }

    [Test]
    public void SaveJob_WhenKeyUnknown_ShouldAnswer400()
    {
        var pbs = new FakePbsState(new FakePveOptions { ClusterName = "pve-test", Seed = 1, NodeCount = 3, TaskDuration = TimeSpan.Zero });
        var form = new Microsoft.AspNetCore.Http.FormCollection(new Dictionary<string, Microsoft.Extensions.Primitives.StringValues>
        {
            ["id"] = "p-test", ["store"] = "backups", ["schedule"] = "daily", ["keep-dayly"] = "3"
        });

        Assert.That(() => pbs.SaveJob("root@pam", "prune", null, form), Throws.TypeOf<FakePveException>().With.Property("Status").EqualTo(400));
    }
}
