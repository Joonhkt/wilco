using System.Reflection;
using Entities.Models;

namespace Wilco.Api.Tests.Entities;

/// <summary>Modules of the log filter: each action in a single module; cluster configuration outside "Node maintenance".</summary>
[TestFixture]
public sealed class AuditModulesTests
{
    private static readonly string[] _Cluster = [AuditActions.Firewall, AuditActions.Sdn, AuditActions.StorageAdd, AuditActions.ClusterOptions];

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("All_WhenActionDeclared_ShouldBeListedAndFiledInAModule", All_WhenActionDeclared_ShouldBeListedAndFiledInAModule),
            ("Actions_WhenClusterConfiguration_ShouldBeFiledUnderCluster", Actions_WhenClusterConfiguration_ShouldBeFiledUnderCluster),
            ("Actions_WhenGrouped_ShouldEachBelongToOneModuleOnly", Actions_WhenGrouped_ShouldEachBelongToOneModuleOnly));

        // <summary>An action outside the list or a module could not be filtered (maintenance resume, Docker stack, LXC template).</summary>
        void All_WhenActionDeclared_ShouldBeListedAndFiledInAModule()
        {
            var declared = typeof(AuditActions).GetFields(BindingFlags.Public | BindingFlags.Static).Where(f => f.IsLiteral).Select(f => (string)f.GetRawConstantValue()!).ToList();
            var filed = AuditModules.Actions.Values.SelectMany(a => a).ToHashSet();
            Assert.Multiple(() =>
            {
                Assert.That(declared.Except(AuditActions.All), Is.Empty, "absentes de AuditActions.All");
                Assert.That(AuditActions.All.Where(a => !filed.Contains(a)), Is.Empty, "absentes des modules du filtre");
            });
        }

        void Actions_WhenClusterConfiguration_ShouldBeFiledUnderCluster()
        {
            Assert.Multiple(() =>
            {
                Assert.That(AuditModules.Actions.ContainsKey("Cluster"), Is.True);
                Assert.That(AuditModules.Actions.GetValueOrDefault("Cluster") ?? [], Is.SupersetOf(_Cluster));
                Assert.That(_Cluster.Intersect(AuditModules.Actions["Maintenance des nœuds"]), Is.Empty);
            });
        }

        void Actions_WhenGrouped_ShouldEachBelongToOneModuleOnly() =>
            Assert.That(AuditModules.Actions.Values.SelectMany(a => a).GroupBy(a => a).Where(g => g.Count() > 1).Select(g => g.Key), Is.Empty);
    }
}
