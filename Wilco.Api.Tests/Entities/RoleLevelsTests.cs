using Entities.Constants;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Role slider: tier of the functions, notches of a domain, notch reached, notch set.</summary>
[TestFixture]
public sealed class RoleLevelsTests
{
    private static FunctionDto Fn(string id) => FunctionCatalog.Find(id)!;

    [Test]
    public void Tier_WhenReadWriteOrIrreversibleFunction_ShouldClassifyIt()
    {
        Assert.Multiple(() =>
        {
            Assert.That(RoleLevels.Tier(Fn(Capabilities.Infrastructure)), Is.EqualTo(FunctionTier.Read));
            Assert.That(RoleLevels.Tier(Fn(Capabilities.Arming)), Is.EqualTo(FunctionTier.Act));
            Assert.That(RoleLevels.Tier(Fn(Capabilities.VmPower)), Is.EqualTo(FunctionTier.Act));
            Assert.That(RoleLevels.Tier(Fn(Capabilities.VmSnapshotsDelete)), Is.EqualTo(FunctionTier.Irreversible));
            Assert.That(RoleLevels.Tier(Fn(Capabilities.ClientsDestroy)), Is.EqualTo(FunctionTier.Irreversible));
        });
    }

    [Test]
    public void Tier_WhenIrreversible_ShouldAlwaysBeAWritingFunction()
    {
        foreach (var function in FunctionCatalog.All.Where(f => RoleLevels.IsIrreversible(f.Id)))
            Assert.That(function.Writes, Is.True, function.Id);
    }

    [Test]
    public void LevelsOf_WhenLaboOrPilotage_ShouldSkipStepsThatAddNothing()
    {
        Assert.Multiple(() =>
        {
            Assert.That(RoleLevels.LevelsOf(FunctionGroup.Labo), Is.EqualTo(new[] { RoleLevel.None, RoleLevel.Act }));
            Assert.That(RoleLevels.LevelsOf(FunctionGroup.Pilotage), Is.EqualTo(new[] { RoleLevel.None, RoleLevel.View, RoleLevel.Act }));
            Assert.That(RoleLevels.LevelsOf(FunctionGroup.Infrastructure),
                Is.EqualTo(new[] { RoleLevel.None, RoleLevel.View, RoleLevel.Act, RoleLevel.Full }));
        });
    }

    [Test]
    public void FunctionsAt_WhenTopStep_ShouldGiveTheWholeDomain()
    {
        foreach (var group in Enum.GetValues<FunctionGroup>())
        {
            var top = RoleLevels.LevelsOf(group)[^1];
            Assert.That(RoleLevels.FunctionsAt(group, top), Is.EquivalentTo(FunctionCatalog.All.Where(f => f.Group == group).Select(f => f.Id)), group.ToString());
        }
    }

    [Test]
    public void FunctionsAt_WhenAct_ShouldLeaveOutIrreversibleAndKeepArming()
    {
        var act = RoleLevels.FunctionsAt(FunctionGroup.Infrastructure, RoleLevel.Act);
        Assert.Multiple(() =>
        {
            Assert.That(act, Does.Contain(Capabilities.Arming).And.Contain(Capabilities.VmPower).And.Contain(Capabilities.Infrastructure));
            Assert.That(act, Does.Not.Contain(Capabilities.VmSnapshotsDelete).And.Not.Contain(Capabilities.VmBackups));
        });
    }

    [Test]
    public void LevelOf_WhenBuiltInRoles_ShouldGiveTheirStep()
    {
        Assert.Multiple(() =>
        {
            Assert.That(RoleLevels.LevelOf(FunctionGroup.Infrastructure, []), Is.EqualTo(RoleLevel.None));
            Assert.That(RoleLevels.LevelOf(FunctionGroup.Infrastructure, FunctionCatalog.DefaultFunctions(Profiles.LectureInfra)), Is.EqualTo(RoleLevel.View));
            Assert.That(RoleLevels.LevelOf(FunctionGroup.Infrastructure, FunctionCatalog.DefaultFunctions(Profiles.OperateurInfra)), Is.EqualTo(RoleLevel.Custom));
            Assert.That(RoleLevels.LevelOf(FunctionGroup.Clients, FunctionCatalog.DefaultFunctions(Profiles.OperateurClient)), Is.EqualTo(RoleLevel.Full));
            foreach (var group in Enum.GetValues<FunctionGroup>())
                Assert.That(RoleLevels.LevelOf(group, Capabilities.All), Is.EqualTo(RoleLevels.LevelsOf(group)[^1]), group.ToString());
        });
    }

    [Test]
    public void LevelOf_WhenFunctionImpliedByAnotherDomain_ShouldCountIt()
    {
        // Datacenters (Administration) gives read access to the infrastructure and the PBS servers by default.
        Assert.That(RoleLevels.LevelOf(FunctionGroup.Infrastructure, [Capabilities.Datacenters]), Is.EqualTo(RoleLevel.View));
    }

    [Test]
    public void WithLevel_WhenEveryOfferedStep_ShouldRoundTripAndKeepOtherDomains()
    {
        string[] start = [Capabilities.ClientsView, Capabilities.LaboUse, "inconnue"];
        foreach (var group in new[] { FunctionGroup.Infrastructure, FunctionGroup.Administration, FunctionGroup.Pilotage })
        {
            foreach (var level in RoleLevels.LevelsOf(group))
            {
                var result = RoleLevels.WithLevel(start, group, level);
                Assert.Multiple(() =>
                {
                    Assert.That(RoleLevels.LevelOf(group, result), Is.EqualTo(level), $"{group} {level}");
                    Assert.That(result, Does.Contain(Capabilities.ClientsView).And.Contain(Capabilities.LaboUse).And.Contain("inconnue"));
                });
            }
        }
    }

    [Test]
    public void WithLevel_WhenNone_ShouldRemoveTheDomainOnly()
    {
        var result = RoleLevels.WithLevel([Capabilities.VmPower, Capabilities.Infrastructure, Capabilities.Pilotage], FunctionGroup.Infrastructure, RoleLevel.None);
        Assert.That(result, Is.EqualTo(new[] { Capabilities.Pilotage }));
    }

    [Test]
    public void IrreversibleCount_WhenRoles_ShouldCountImpliedToo()
    {
        Assert.Multiple(() =>
        {
            Assert.That(RoleLevels.IrreversibleCount(FunctionCatalog.DefaultFunctions(Profiles.OperateurInfra)), Is.EqualTo(1));
            Assert.That(RoleLevels.IrreversibleCount(Capabilities.All), Is.EqualTo(RoleLevels.IrreversibleTotal));
            Assert.That(RoleLevels.IrreversibleCount([]), Is.Zero);
        });
    }
}
