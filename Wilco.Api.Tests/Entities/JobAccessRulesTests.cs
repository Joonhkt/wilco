using Entities.Constants;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Buttons of a job and of a datacenter in the interface: same rules as the API (whole datacenter, or the job's launcher).</summary>
[TestFixture]
public sealed class JobAccessRulesTests
{
    private const string Me = "user:42";

    [Test]
    public void OnDatacenter_ShouldNeedTheFunctionOnTheWholeDatacenterOrEverything()
    {
        AccessGrant[] grants =
        [
            new(Capabilities.Tools, ScopeType.Datacenter, "dc-a", null), new(Capabilities.NodesMaintenance, ScopeType.Pool, "dc-b/acme", null),
            new(Capabilities.NodesUpdate, ScopeType.All, null, null)
        ];

        Assert.Multiple(() =>
        {
            Assert.That(JobAccessRules.OnDatacenter(grants, Capabilities.Tools, "dc-a"), Is.True);
            Assert.That(JobAccessRules.OnDatacenter(grants, Capabilities.Tools, "dc-b"), Is.False, "autre datacenter");
            Assert.That(JobAccessRules.OnDatacenter(grants, Capabilities.NodesMaintenance, "dc-b"), Is.False, "un pool ne suffit pas");
            Assert.That(JobAccessRules.OnDatacenter(grants, Capabilities.NodesUpdate, "dc-b"), Is.True, "sur tout");
        });
    }

    [Test]
    public void CanInterrupt_WhenTheLauncherHasNoStopFunction_ShouldStillAllowHisOwnJob()
    {
        var launcher = Access(new AccessGrant(Capabilities.NodesMaintenance, ScopeType.Datacenter, "dc-a", null));

        Assert.Multiple(() =>
        {
            Assert.That(JobAccessRules.CanInterrupt(launcher, "dc-a", Me), Is.True, "son job");
            Assert.That(JobAccessRules.CanInterrupt(launcher, "dc-a", "user:7"), Is.False, "le job d'un autre demande « Interrompre »");
        });
    }

    [Test]
    public void CanInterrupt_WithTheStopFunctionOnTheDatacenter_ShouldAllowEveryJobOfItOnly()
    {
        var stopper = Access(new AccessGrant(Capabilities.TasksStop, ScopeType.Datacenter, "dc-a", null));

        Assert.Multiple(() =>
        {
            Assert.That(JobAccessRules.CanInterrupt(stopper, "dc-a", "user:7"), Is.True);
            Assert.That(JobAccessRules.CanInterrupt(stopper, "dc-b", "user:7"), Is.False);
        });
    }

    [Test]
    public void CanInterrupt_WhenTheLauncherCanNoLongerLaunchAnything_ShouldHideTheButton() =>
        Assert.That(JobAccessRules.CanInterrupt(Access(new AccessGrant(Capabilities.Infrastructure, ScopeType.All, null, null)), "dc-a", Me), Is.False,
            "l'API refuserait : ni outils, ni maintenance, ni « Interrompre »");

    [Test]
    public void CanAct_ShouldNeedTheFunctionOnTheDatacenterOrTheLauncherWithTheFunction()
    {
        var elsewhere = Access(new AccessGrant(Capabilities.NodesMaintenance, ScopeType.Datacenter, "dc-b", null));
        var reader = Access(new AccessGrant(Capabilities.Infrastructure, ScopeType.All, null, null));

        Assert.Multiple(() =>
        {
            Assert.That(JobAccessRules.CanAct(elsewhere, Capabilities.NodesMaintenance, "dc-b", "user:7"), Is.True);
            Assert.That(JobAccessRules.CanAct(elsewhere, Capabilities.NodesMaintenance, "dc-a", "user:7"), Is.False, "hors périmètre");
            Assert.That(JobAccessRules.CanAct(elsewhere, Capabilities.NodesMaintenance, "dc-a", Me), Is.True, "son propre job");
            Assert.That(JobAccessRules.CanAct(reader, Capabilities.NodesMaintenance, "dc-a", Me), Is.False, "sans la fonction, même pour son job");
        });
    }

    private static EffectiveAccessDto Access(params AccessGrant[] grants) => new() { PrincipalId = Me, Grants = grants };
}
