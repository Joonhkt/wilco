extern alias WilcoWeb;
using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using BulkPowerAsk = WilcoWeb::Wilco.Pages.Datacenters.BulkPowerAsk;

namespace Wilco.Api.Tests.Services;

/// <summary>Bulk actions of a datacenter page and of a node page: same confirmation and same request, written once.</summary>
[TestFixture]
public sealed class BulkPowerAskTests
{
    private static readonly DatacenterRef _Labo = new("dc1", "Labo", DatacenterProtection.Test);

    private static List<GuestSummary> Guests(int count) =>
        [.. Enumerable.Range(1, count).Select(i => new GuestSummary { VmId = 100 + i, Name = $"vm{i}", Node = "pve1", DatacenterId = "dc1", DatacenterName = "Labo" })];

    [TestCase(PowerAction.Start, false)]
    [TestCase(PowerAction.Reboot, true)]
    [TestCase(PowerAction.Shutdown, true)]
    public void Confirm_WhenAnActionIsAsked_ShouldNameItTargetTheDatacenterAndColourTheButton(PowerAction action, bool danger)
    {
        var guests = Guests(2);

        var confirm = BulkPowerAsk.Confirm(_Labo, action, guests);

        var label = BulkPowerAsk.Label(action);
        Assert.Multiple(() =>
        {
            Assert.That(confirm.Title, Is.EqualTo(string.Format(CultureInfo.CurrentCulture, Messages.Ui_Bulk_Title, label)));
            Assert.That(confirm.Message, Is.EqualTo(string.Format(CultureInfo.CurrentCulture, Messages.Ui_Bulk_Confirm, label, 2, "\nvm1\nvm2")));
            Assert.That(confirm.ConfirmText, Is.EqualTo(label));
            Assert.That(confirm.Danger, Is.EqualTo(danger));
            Assert.That(confirm.Icon, Is.EqualTo(CommandIcons.Power(action)));
            Assert.That(confirm.Tone, Is.EqualTo(ActionTones.Of(action)));
            Assert.That(confirm.Target!.Datacenter, Is.EqualTo(_Labo));
            Assert.That(confirm.Target.Scope, Is.EqualTo(string.Format(CultureInfo.CurrentCulture, Messages.Ui_Bulk_Scope, 2)));
            Assert.That(confirm.Target.ArmingRequired, Is.True, "l'armement reste demandé");
            Assert.That(confirm.Target.Passkey!.Gestures, Is.EqualTo(PasskeyPlan.ForTool(ToolIds.BulkPower).Gestures), "passkey de l'outil d'action groupée");
        });
    }

    // Restart and shut down leave without a job: each VM is one signed execution. Start is one job, one execution.
    [TestCase(PowerAction.Reboot, 3)]
    [TestCase(PowerAction.Shutdown, 3)]
    [TestCase(PowerAction.Start, 1)]
    public void Confirm_WhenSeveralGuestsAreChosen_ShouldSignEachOfThem(PowerAction action, int executions)
    {
        var passkey = BulkPowerAsk.Confirm(_Labo, action, Guests(3)).Target!.Passkey!;

        Assert.That((passkey.Count, string.Join(' ', passkey.Targets)), Is.EqualTo((executions, "qemu/101 qemu/102 qemu/103")));
    }

    [Test]
    public void Label_WhenEachActionIsAsked_ShouldUseItsOwnVerb() =>
        Assert.That(new[] { PowerAction.Start, PowerAction.Reboot, PowerAction.Shutdown }.Select(BulkPowerAsk.Label),
            Is.EqualTo(new[] { Messages.Power_Start, Messages.Power_Reboot, Messages.Power_Shutdown }));

    [Test]
    public void Sentence_WhenMoreThanTenGuests_ShouldNameTheFirstTenOnly()
    {
        var sentence = BulkPowerAsk.Sentence(PowerAction.Shutdown, Guests(12));

        Assert.That(sentence, Does.Contain("12 VM").And.Contain("vm10\n+2").And.Not.Contain("vm11"));
    }

    [Test]
    public void Confirm_WhenAMessageIsGiven_ShouldShowItInsteadOfTheSentence() =>
        Assert.That(BulkPowerAsk.Confirm(_Labo, PowerAction.Start, Guests(1), "phrase\n\nnote").Message, Is.EqualTo("phrase\n\nnote"));

    [Test]
    public void Request_WhenGuestsAreGiven_ShouldTargetEachOneOnItsDatacenter()
    {
        var request = BulkPowerAsk.Request(PowerAction.Reboot, Guests(2));

        Assert.That(request.Action, Is.EqualTo(PowerAction.Reboot));
        Assert.That(request.Targets.Select(t => (t.DatacenterId, t.VmId)), Is.EqualTo(new[] { ("dc1", 101), ("dc1", 102) }));
    }

    [Test]
    public void NameOf_WhenTheGuestIsGone_ShouldFallBackToItsNumber()
    {
        var guests = Guests(1);

        Assert.That(BulkPowerAsk.NameOf(guests, 101), Is.EqualTo("vm1"));
        Assert.That(BulkPowerAsk.NameOf(guests, 999), Is.EqualTo("999"));
    }

    // Page of pve-demo2, "Bulk actions": "Start the 1 stopped VM", "Stop the 1 running VM".
    [Test]
    public void AllOf_WhenTheNodeHasOneVm_ShouldUseTheSingularSentenceNeverThe1()
    {
        var menu = File.ReadAllText(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", "Datacenters", "NodeActions.razor"));

        Assert.Multiple(() =>
        {
            Assert.That(BulkPowerAsk.AllOf(1, "Démarrer la VM arrêtée", "Démarrer les 1 VM arrêtée"), Is.EqualTo("Démarrer la VM arrêtée"));
            Assert.That(BulkPowerAsk.AllOf(3, "Démarrer la VM arrêtée", "Démarrer les 3 VM arrêtées"), Is.EqualTo("Démarrer les 3 VM arrêtées"));
            Assert.That(BulkPowerAsk.AllOf(0, "Migrer la VM", "Migrer les 0 VM"), Is.EqualTo("Migrer les 0 VM"), "aucune VM : bouton grisé, phrase au pluriel");
            foreach (var verb in new[] { "Démarrer", "Migrer", "Redémarrer", "Arrêter" })
                Assert.That(menu, Does.Not.Contain($"@T(\"{verb} les {{0}}\""), $"« {verb} les 1 VM » : passer par BulkPowerAsk.AllOf");
        });
    }

    [Test]
    public void Sentence_WhenEnglishAndOneGuest_ShouldSayVmSingular()
    {
        using var _ = new CultureScope("en-GB");

        var confirm = BulkPowerAsk.Confirm(_Labo, PowerAction.Reboot, Guests(1));

        Assert.Multiple(() =>
        {
            Assert.That(BulkPowerAsk.Sentence(PowerAction.Reboot, Guests(1)), Does.Contain("1 VM:").And.Not.Contain("1 VMs"));
            Assert.That(confirm.Target!.Scope, Is.EqualTo("1 VM"));
            Assert.That(BulkPowerAsk.Sentence(PowerAction.Reboot, Guests(2)), Does.Contain("2 VMs:"));
        });
    }
}
