using System.Security.Cryptography;
using System.Text;
using Entities.Services;
using Wilco.Api.Services;
using Wilco.Connecteur.Zone;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     The maintenance script placed on the nodes is one text, shared with the Rust version of wilco: embedded as it is, known by its
///     SHA-256. Its version and its fingerprint are those of the line delivered with it (node_script.txt); a change to the script raises its
///     version, whatever the version of wilco.
/// </summary>
[TestFixture]
public sealed class NodeSshMaintenanceScriptTests
{
    private const string SharedHash = "3d68e4d409a16e4a4b3d9dcd37472addc4560110e3ae801edcb584f4ea2569f6";
    private const string DeliveredVersion = "1.0.0-beta.6";
    private const string DeliveredFingerprint = "311ed1ac5342fd0d9dcefc1dc2284c27f097a00569c4176240b304fc6c3fd2af";

    [Test]
    public void MaintenanceScript_WhenEmbedded_ShouldBeTheSharedText()
    {
        using var stream = typeof(NodeSshRules).Assembly.GetManifestResourceStream("Entities.Services.Scripts.wilco-maintenance.sh")!;

        Assert.That(Convert.ToHexStringLower(SHA256.HashData(stream)), Is.EqualTo(SharedHash));
    }

    [Test]
    public void MaintenanceScript_WhenSigned_ShouldHaveTheDeliveredVersionAndFingerprint()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var script = NodeSshRules.NodeScript(NodeScriptSigning.PublicKey(key));

        Assert.Multiple(() =>
        {
            Assert.That(NodeSshRules.ScriptVersionText, Is.EqualTo(DeliveredVersion));
            Assert.That(script, Does.Contain($"\n{NodeSshRules.VersionMarker}{DeliveredVersion}\n").And.Contain($"\nversion={DeliveredVersion}\n"));
            Assert.That(NodeSshRules.ScriptHash, Is.EqualTo(DeliveredFingerprint[..16]), "réponse du nœud à « check »");
            Assert.That(Fingerprint(NodeScriptSigning.Sign(script, key)), Is.EqualTo(DeliveredFingerprint), "celle qu'un connecteur Rust accepte");
        });
    }

    /// <summary>Fingerprint that a Rust connector computes on what it receives: without the public key, the repeated fingerprint nor the signature line.</summary>
    private static string Fingerprint(string signed)
    {
        var script = signed[..signed.LastIndexOf($"\n{NodeScriptSigning.Marker}", StringComparison.Ordinal)];
        var lines = script.Split('\n');
        lines[Array.FindIndex(lines, l => l.StartsWith("signing_key='", StringComparison.Ordinal))] = "signing_key='@SIGNKEY@'";
        lines[Array.FindIndex(lines, l => l.StartsWith("content=", StringComparison.Ordinal))] = "content=@SCRIPTHASH@";
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', lines))));
    }

    /// <summary>
    ///     The script grows with each version. Signed for "self-update", it must fit in the standard input read by a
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
            Assert.That(Encoding.UTF8.GetByteCount(signed), Is.LessThanOrEqualTo(ConnecteurLocal.EntreeMax(NodeSshCommand.SelfUpdate) * 3 / 4),
                "au-delà des trois quarts, relever la limite du connecteur une version avant le script");
            Assert.That(form.Keys, Is.EqualTo(new[] { "command" }), "champs signés dans l'ordre de la démo : jamais le script");
            Assert.That(body is not null, Is.True, "le script part à côté de l'ordre");
        });
    }
}
