using Entities.Resources;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Route of a node's shell: maintenance key (without login) or Proxmox prompt, and the line that says why.</summary>
[TestFixture]
public sealed class NodeShellRouteRulesTests
{
    private static readonly NodeShellRouteInputs Ready = new(true, true, NodeSshRules.ShellSince, false, false, false);

    [Test]
    public void Choose_WhenScenarios_ShouldPickSshOnlyWhenEverythingIsReady() => Scenarios.Run(
        ("tout est prêt : clé SSH, sans note", () =>
        {
            Assert.That(NodeShellRouteRules.Choose(Ready), Is.EqualTo(NodeShellFallback.None));
            Assert.That(NodeShellRouteRules.Note(NodeShellFallback.None), Is.Null);
        }),
        ("script plus récent : clé SSH", () => Assert.That(NodeShellRouteRules.Choose(Ready with { ScriptVersion = NodeSshRules.ShellSince + 3 }), Is.EqualTo(NodeShellFallback.None))),
        ("démo : termproxy sans note", () =>
        {
            Assert.That(NodeShellRouteRules.Choose(Ready with { Simulated = true }), Is.EqualTo(NodeShellFallback.Simulated));
            Assert.That(NodeShellRouteRules.Note(NodeShellFallback.Simulated), Is.Null);
        }),
        ("connecteur distant : termproxy", () => Assert.That(NodeShellRouteRules.Choose(Ready with { Remote = true }), Is.EqualTo(NodeShellFallback.RemoteConnector))),
        ("pas de clé : termproxy, note « non posée »", () =>
        {
            Assert.That(NodeShellRouteRules.Choose(Ready with { HasKey = false }), Is.EqualTo(NodeShellFallback.NoKey));
            Assert.That(NodeShellRouteRules.Note(NodeShellFallback.NoKey), Is.EqualTo(Messages.NodeShell_Route_NoKey));
        }),
        ("empreinte d'hôte non retenue : termproxy (jamais de première connexion par le shell)",
            () => Assert.That(NodeShellRouteRules.Choose(Ready with { HostPinned = false }), Is.EqualTo(NodeShellFallback.HostUnknown))),
        ("script trop ancien ou version inconnue : termproxy", () =>
        {
            Assert.That(NodeShellRouteRules.Choose(Ready with { ScriptVersion = NodeSshRules.ShellSince - 1 }), Is.EqualTo(NodeShellFallback.ScriptTooOld));
            Assert.That(NodeShellRouteRules.Choose(Ready with { ScriptVersion = null }), Is.EqualTo(NodeShellFallback.ScriptTooOld));
        }),
        ("pseudo-terminal refusé récemment : termproxy, note « à recoller »", () =>
        {
            Assert.That(NodeShellRouteRules.Choose(Ready with { PtyRefused = true }), Is.EqualTo(NodeShellFallback.PtyRefused));
            Assert.That(NodeShellRouteRules.Note(NodeShellFallback.PtyRefused), Is.EqualTo(Messages.NodeShell_Route_PtyRefused));
        }),
        ("chaque repli a sa ligne, sauf la démo", () =>
        {
            foreach (var fallback in Enum.GetValues<NodeShellFallback>().Except([NodeShellFallback.None, NodeShellFallback.Simulated]))
                Assert.That(NodeShellRouteRules.Note(fallback), Is.Not.Empty, fallback.ToString());
        }),
        ("« shell » : script à jour, armé (modifie)", () =>
        {
            Assert.That(NodeSshRules.MinVersion(NodeSshCommand.Shell), Is.EqualTo(59));
            Assert.That(NodeSshRules.Wire(NodeSshCommand.Shell), Is.EqualTo("shell"));
            Assert.That(NodeSshRules.Modifies(NodeSshCommand.Shell), Is.True);
        }));
}
