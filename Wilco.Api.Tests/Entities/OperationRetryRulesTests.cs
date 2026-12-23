using Entities.Constants;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class OperationRetryRulesTests
{
    private const string Number = "11131.26A-42";

    private static AuditEntryDto Entry(string action, bool success = false, string type = AuditEntityTypes.VirtualMachine, string id = "104",
        string? datacenter = "dc") =>
        new() { Action = action, Success = success, EntityType = type, EntityId = id, EntityName = "compta2", DatacenterId = datacenter, OperationNumber = Number };

    private static OperationDto Operation(params AuditEntryDto[] entries) => new() { Number = Number, Entries = entries };

    private static GuestDetailDto Guest(IReadOnlyList<PowerAction> allowed, bool power = true, string? lockName = null) => new()
    {
        Datacenter = new DatacenterRef("dc", "DC", DatacenterProtection.Production),
        Summary = new GuestSummary { DatacenterId = "dc", DatacenterName = "DC", VmId = 104, Name = "compta2", Node = "pve1", Status = "stopped", Lock = lockName },
        AllowedActions = allowed,
        Functions = power ? [Capabilities.VmPower] : []
    };

    [Test]
    public void DurationMsOf_WhenTheMainEntryHasNoDuration_ShouldTakeTheLongestEntry()
    {
        var launch = Entry(AuditActions.Start, true) with { DurationMs = 0 };
        var done = Entry(AuditActions.Start, true) with { DurationMs = 11_000 };

        Assert.Multiple(() =>
        {
            Assert.That(OperationRetryRules.DurationMsOf(Operation(launch, done)), Is.EqualTo(11_000));
            Assert.That(OperationRetryRules.DurationMsOf(Operation(done with { DurationMs = 3_000 }, done)), Is.EqualTo(3_000), "celle de l'entrée principale d'abord");
            Assert.That(OperationRetryRules.DurationMsOf(null), Is.Zero);
        });
    }

    [TestCase(AuditActions.Start, PowerAction.Start)]
    [TestCase(AuditActions.Stop, PowerAction.Stop)]
    [TestCase(AuditActions.Reboot, PowerAction.Reboot)]
    [TestCase(AuditActions.Reset, PowerAction.Reset)]
    [TestCase(AuditActions.Suspend, PowerAction.Suspend)]
    [TestCase(AuditActions.Resume, PowerAction.Resume)]
    public void Of_WhenAFailedPowerActionWithoutOptions_ShouldRetryTheSameActionOnTheSameVm(string action, PowerAction expected)
    {
        var retry = OperationRetryRules.Of(Operation(Entry(AuditActions.Arm, success: true), Entry(action)));

        Assert.That(retry, Is.EqualTo(new OperationRetry("dc", 104, expected, "compta2", "26A-42")));
    }

    [Test]
    public void Of_WhenNotRetryable_ShouldReturnNull()
    {
        Assert.Multiple(() =>
        {
            Assert.That(OperationRetryRules.Of(null), Is.Null, "pas d'opération");
            Assert.That(OperationRetryRules.Of(Operation()), Is.Null, "aucune entrée");
            Assert.That(OperationRetryRules.Of(Operation(Entry(AuditActions.Start, success: true))), Is.Null, "réussie");
            Assert.That(OperationRetryRules.Of(Operation(Entry(AuditActions.Shutdown))), Is.Null, "Éteindre : délai et coupure non gardés");
            Assert.That(OperationRetryRules.Of(Operation(Entry(AuditActions.Delete))), Is.Null, "geste non relançable");
            Assert.That(OperationRetryRules.Of(Operation(Entry(AuditActions.Start, type: AuditEntityTypes.Datacenter))), Is.Null, "pas une VM");
            Assert.That(OperationRetryRules.Of(Operation(Entry(AuditActions.Start, id: "pve1"))), Is.Null, "n° illisible");
            Assert.That(OperationRetryRules.Of(Operation(Entry(AuditActions.Start, datacenter: null))), Is.Null, "sans datacenter");
            var job = new JobDto { Id = "j1", Tool = "bulk-power", Title = "Démarrer", DatacenterId = "dc", DatacenterName = "DC", RequestedBy = "x" };
            Assert.That(OperationRetryRules.Of(Operation(Entry(AuditActions.Start)) with { Job = job }), Is.Null, "lot : sa demande n'est pas gardée");
        });
    }

    // Security: "retried from operation N" only for a failed operation of the same action on the same VM.
    [Test]
    public void Matches_WhenTheOriginIsNotAFailedSameActionOnTheSameVm_ShouldBeFalse()
    {
        var failed = Operation(Entry(AuditActions.Start));
        Assert.Multiple(() =>
        {
            Assert.That(OperationRetryRules.Matches(failed, "dc", 104, PowerAction.Start), Is.True);
            Assert.That(OperationRetryRules.Matches(null, "dc", 104, PowerAction.Start), Is.False, "inconnue");
            Assert.That(OperationRetryRules.Matches(failed, "dc2", 104, PowerAction.Start), Is.False, "autre datacenter");
            Assert.That(OperationRetryRules.Matches(failed, "dc", 105, PowerAction.Start), Is.False, "autre VM");
            Assert.That(OperationRetryRules.Matches(failed, "dc", 104, PowerAction.Stop), Is.False, "autre action");
            Assert.That(OperationRetryRules.Matches(Operation(Entry(AuditActions.Start, success: true)), "dc", 104, PowerAction.Start), Is.False, "réussie");
        });
    }

    [Test]
    public void Of_WhenAContainer_ShouldRetryIt() =>
        Assert.That(OperationRetryRules.Of(Operation(Entry(AuditActions.Start, type: AuditEntityTypes.Container)))?.VmId, Is.EqualTo(104));

    [Test]
    public void Refusal_WhenTheVmCanTakeTheActionNow_ShouldReturnNull()
    {
        var retry = new OperationRetry("dc", 104, PowerAction.Start, "compta2", "26A-42");

        Assert.That(OperationRetryRules.Refusal(retry, Guest([PowerAction.Start]), viewingAs: false), Is.Null);
    }

    [Test]
    public void Refusal_WhenBlocked_ShouldGiveAReason()
    {
        var retry = new OperationRetry("dc", 104, PowerAction.Start, "compta2", "26A-42");

        Assert.Multiple(() =>
        {
            Assert.That(OperationRetryRules.Refusal(retry, null, false), Does.Contain("compta2"), "VM disparue");
            Assert.That(OperationRetryRules.Refusal(retry, Guest([PowerAction.Start], power: false), false), Does.Contain("compta2"), "sans la fonction");
            Assert.That(OperationRetryRules.Refusal(retry, Guest([PowerAction.Start]), true), Is.Not.Null, "voir comme");
            Assert.That(OperationRetryRules.Refusal(retry, Guest([PowerAction.Stop]), false), Is.Not.Null, "déjà démarrée");
            Assert.That(OperationRetryRules.Refusal(retry, Guest([PowerAction.Start], lockName: "backup"), false), Is.Not.Null, "verrou");
        });
    }

    [TestCase("11131.26A-42", "26A-42")]
    [TestCase(" 26A-42 ", "26A-42")]
    [TestCase(null, null)]
    [TestCase("", null)]
    [TestCase("compta2; DROP", null)]
    [TestCase("26A-4200000000000000000000000000000000", null)]
    public void Note_WhenRetryOfIsGiven_ShouldKeepOnlyAReadableNumber(string? retryOf, string? expected) =>
        Assert.That(OperationRetryRules.Note(retryOf), Is.EqualTo(expected));

    [Test]
    public void Detail_WhenRetried_ShouldAppendTheSourceNumber()
    {
        Assert.Multiple(() =>
        {
            Assert.That(OperationRetryRules.Detail(null, null), Is.Null);
            Assert.That(OperationRetryRules.Detail("délai 60 s", null), Is.EqualTo("délai 60 s"));
            Assert.That(OperationRetryRules.Detail(null, "26A-42"), Does.EndWith("26A-42"));
            Assert.That(OperationRetryRules.Detail("délai 60 s", "26A-42"), Does.StartWith("délai 60 s, ").And.EndWith("26A-42"));
        });
    }
}
