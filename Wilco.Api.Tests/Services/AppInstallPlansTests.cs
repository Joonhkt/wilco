using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Services;
using Wilco.Connecteur.Zone.Passkeys;

namespace Wilco.Api.Tests.Services;

/// <summary>Installation plans under passkey: bound to their person, datacenter, VM, template and revision, single-use, expired at their
/// end.</summary>
[TestFixture]
public sealed class AppInstallPlansTests
{
    private static readonly DateTimeOffset _Now = DateTimeOffset.UnixEpoch.AddDays(1);

    private static AppInstallPlan Plan(string id = "p1", string user = "alice", int vmId = 104) =>
        new(id, user, "dc-prod", vmId, 7, 3, _Now.AddMinutes(10),
            new AppInstallPrepared("1.0.0", "titre", "audit", null, [], [new AppInstallScript("Contrôles", "true", "true")]));

    [Test]
    public void Refusal_WhenThePlanMatchesBeforeItsEnd_ShouldAccept() =>
        Assert.That(AppInstallPlans.Refusal(Plan(), "alice", "dc-prod", 104, 7, 3, _Now), Is.Null);

    [Test]
    public void Refusal_WhenMissingOrExpired_ShouldAskForANewPlan()
    {
        Assert.Multiple(() =>
        {
            Assert.That(AppInstallPlans.Refusal(null, "alice", "dc-prod", 104, 7, 3, _Now), Is.EqualTo(Messages.AppInstall_PlanMissing));
            Assert.That(AppInstallPlans.Refusal(Plan(), "alice", "dc-prod", 104, 7, 3, _Now.AddMinutes(10)), Is.EqualTo(Messages.AppInstall_PlanMissing));
        });
    }

    [TestCase("bob", "dc-prod", 104, 7, 3)]
    [TestCase("alice", "dc-autre", 104, 7, 3)]
    [TestCase("alice", "dc-prod", 105, 7, 3)]
    [TestCase("alice", "dc-prod", 104, 8, 3)]
    [TestCase("alice", "dc-prod", 104, 7, 4)]
    public void Refusal_WhenThePersonDatacenterVmTemplateOrRevisionDiffers_ShouldRefuse(string user, string datacenter, int vmId, long templateId, int revision) =>
        Assert.That(AppInstallPlans.Refusal(Plan(), user, datacenter, vmId, templateId, revision, _Now), Is.EqualTo(Messages.AppInstall_PlanChanged));

    [Test]
    public void Take_WhenTakenTwiceOrReplacedByANewerPlanOfTheSameVm_ShouldServeOnce()
    {
        var plans = new AppInstallPlans(TimeProvider.System);
        var end = DateTimeOffset.UtcNow.AddMinutes(10);
        plans.Add(Plan("p1") with { ExpiresAt = end });
        plans.Add(Plan("p2") with { ExpiresAt = end });
        plans.Add(Plan("p3", vmId: 105) with { ExpiresAt = end });

        Assert.Multiple(() =>
        {
            Assert.That(plans.Take("p1"), Is.Null, "remplacé par le plan suivant de la même VM");
            Assert.That(plans.Take("p2")?.Id, Is.EqualTo("p2"));
            Assert.That(plans.Take("p2"), Is.Null, "usage unique");
            Assert.That(plans.Take("p3")?.Id, Is.EqualTo("p3"));
            Assert.That(plans.Take(null), Is.Null);
        });
    }

    [Test]
    public void ForAppInstall_WhenBuiltFromTheScripts_ShouldSignTheToolEachExactCommandAndTheVmOnce()
    {
        var plan = PasskeyPlan.ForAppInstall(104, ["a", "b", "b"]);
        var portee = new PorteePasskey("local", "dc-prod", "alice", plan.Gestures, plan.Targets, plan.Count, _Now.AddMinutes(5), null);

        Assert.Multiple(() =>
        {
            Assert.That(plan.Gestures, Is.EqualTo(new[] { OperationCodes.ForTool(ToolIds.AppInstall).ToString() }));
            Assert.That(plan.Targets, Is.EqualTo(new[]
            {
                PorteePasskey.PrefixeCommande + GuestCommandRules.Fingerprint("a"), PorteePasskey.PrefixeCommande + GuestCommandRules.Fingerprint("b"), "qemu/104"
            }));
            Assert.That(plan.Count, Is.EqualTo(1));
            Assert.That(portee.EstBienFormee(), Is.True);
        });
    }

    [Test]
    public void ToString_WhenLogged_ShouldShowNeitherTheLinesNorTheHiddenValues()
    {
        var prepared = new AppInstallPrepared("1.0.0", "titre", "audit", "empreinte", ["jeton-secret"], [new AppInstallScript("Source", "curl /app-files/jeton-secret", "curl ***")]);

        Assert.Multiple(() =>
        {
            Assert.That(prepared.ToString(), Does.Not.Contain("jeton-secret"));
            Assert.That((Plan() with { Prepared = prepared }).ToString(), Does.Not.Contain("jeton-secret"));
        });
    }
}
