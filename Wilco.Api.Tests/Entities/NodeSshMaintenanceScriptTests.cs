using System.Security.Cryptography;
using System.Text;
using Entities.Services;
using Wilco.Api.Services;
using Wilco.Connecteur.Zone;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     The maintenance script placed on the nodes lives in an embedded .sh file; its final content (all substitutions
///     made) is frozen by its SHA-256: a change to the script changes the hash, hence the version, and this test must be updated.
/// </summary>
[TestFixture]
public sealed class NodeSshMaintenanceScriptTests
{
    private const string KnownHash = "528312fe232e18a47a8ba350270eca59c62ae2d75589e434f6a51bd702acf1a5";

    [Test]
    public void MaintenanceScript_WhenBuilt_ShouldMatchKnownHash()
    {
        // The wilco version changes with each delivery: its two lines go back to the mark, the rest of the body is kept.
        var script = NodeSshRules.NodeScript()
            .Replace($"{NodeSshRules.VersionMarker}{NodeSshRules.ScriptVersionText}\n", $"{NodeSshRules.VersionMarker}@VERSION@\n", StringComparison.Ordinal)
            .Replace($"\nversion={NodeSshRules.ScriptVersionText}\n", "\nversion=@VERSION@\n", StringComparison.Ordinal)
            // The content hash follows the version (it is computed on the already substituted body): it goes back to its mark too.
            .Replace($"\ncontent={NodeSshRules.ScriptHash}\n", "\ncontent=@SCRIPTHASH@\n", StringComparison.Ordinal);

        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(script))).ToLowerInvariant();

        Assert.That(hash, Is.EqualTo(KnownHash));
    }

    /// <summary>
    ///     The script grows with each version (72: 210 KB). Signed for "self-update", it must fit in the standard input read by a
    ///     remote connector, and never travel in a signed order, even in demo: escaped as JSON in the fake Proxmox order, the
    ///     full script exceeded the maximum size of an order ("Ordre refusé par le connecteur (Malforme)").
    /// </summary>
    [Test]
    public void MaintenanceScript_WhenSentToSelfUpdate_ShouldFitTheTunnelInputAndStayOutOfTheSignedOrder()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var signed = NodeScriptSigning.Sign(NodeSshRules.NodeScript(NodeScriptSigning.PublicKey(key)), key);

        var (form, body) = SimulatedNodeShell.Request(NodeSshRules.Wire(NodeSshCommand.SelfUpdate), signed);

        Assert.Multiple(() =>
        {
            Assert.That(Encoding.UTF8.GetByteCount(signed), Is.LessThanOrEqualTo(ConnecteurLocal.EntreeMaxOctets), "entrée standard par le tunnel d'un connecteur distant");
            Assert.That(form.Keys, Is.EqualTo(new[] { "command" }), "champs signés dans l'ordre de la démo : jamais le script");
            Assert.That(body is not null, Is.True, "le script part à côté de l'ordre");
        });
    }
}
