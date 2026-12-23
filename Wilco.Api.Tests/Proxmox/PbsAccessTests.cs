using System.Text.Json;
using Wilco.Api.Data;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Tests.Proxmox;

/// <summary>
///     Reading of GET /access/permissions (real format: PBS writes the propagation bit as a boolean, PVE as 0 / 1) and matching of a
///     PVE storage of type "pbs" with a declared PBS server.
/// </summary>
[TestFixture]
public sealed class PbsAccessTests
{
    // PBS 4: GET /api2/json/access/permissions?path=/datastore/backups (token with the Audit role on / and DatastoreAdmin on /datastore).
    private const string PbsResponse = """
        {"/datastore/backups":{"Datastore.Audit":true,"Datastore.Backup":true,"Datastore.Modify":true,"Datastore.Prune":true,"Datastore.Read":true,"Datastore.Verify":true,"Remote.Audit":true,"Sys.Audit":true}}
        """;

    // PBS 4, without a path: default paths and those of the ACL tree that give at least one privilege.
    private const string PbsAllPaths = """
        {"/":{"Datastore.Audit":true,"Remote.Audit":true,"Sys.Audit":true},"/access":{"Datastore.Audit":true,"Remote.Audit":true,"Sys.Audit":true},"/datastore":{"Datastore.Audit":true,"Datastore.Modify":false,"Remote.Audit":true,"Sys.Audit":true}}
        """;

    // PVE 9 : GET /api2/json/access/permissions?path=/storage (bits 0/1).
    private const string PveResponse = """
        {"/storage":{"Datastore.Audit":1,"Datastore.AllocateSpace":1,"Sys.Audit":0}}
        """;

    private static JsonElement Parse(string json) => JsonDocument.Parse(json).RootElement.Clone();

    [Test]
    public void Parse_WhenPbsBooleans_ShouldListPrivilegesOfThePath()
    {
        var map = PermissionsParser.Parse(Parse(PbsResponse));

        Assert.That(PermissionsParser.At(map, "/datastore/backups"), Is.SupersetOf(new[] { "Datastore.Audit", "Datastore.Modify", "Sys.Audit" }));
    }

    [Test]
    public void Parse_WhenPropagateBitIsFalseOrZero_ShouldStillCountThePrivilege()
    {
        var pbs = PermissionsParser.Parse(Parse(PbsAllPaths));
        var pve = PermissionsParser.Parse(Parse(PveResponse));

        Assert.Multiple(() =>
        {
            Assert.That(pbs.Keys, Is.EquivalentTo(new[] { "/", "/access", "/datastore" }));
            Assert.That(PermissionsParser.At(pbs, "/datastore"), Does.Contain("Datastore.Modify"), "accordé sur /datastore, non propagé");
            Assert.That(PermissionsParser.At(pve, "/storage"), Is.EquivalentTo(new[] { "Datastore.Audit", "Datastore.AllocateSpace", "Sys.Audit" }));
        });
    }

    [Test]
    public void At_WhenNoPrivilegeOnThePath_ShouldBeEmpty()
    {
        Assert.Multiple(() =>
        {
            Assert.That(PermissionsParser.At(PermissionsParser.Parse(Parse("{}")), "/system/status"), Is.Empty);
            Assert.That(PermissionsParser.At(PermissionsParser.Parse(Parse(PbsAllPaths)), "/system/status"), Is.Empty);
            Assert.That(PermissionsParser.Parse(Parse("null")), Is.Empty);
        });
    }

    [Test]
    public void At_WhenSingleEntryUnderAnotherSpelling_ShouldUseIt() =>
        Assert.That(PermissionsParser.At(PermissionsParser.Parse(Parse(PbsResponse)), "/datastore/backups/"), Does.Contain("Datastore.Audit"));

    private static DatacenterRecord Server(string url, params string[] fallbacks) => new()
    {
        Id = "pbs", Name = "PBS Cobalt", ApiUrl = url, TokenId = "wilco@pbs!wilco", TokenSecret = "secret", FallbackUrls = fallbacks,
        TlsFingerprint = "AA:BB:CC:DD:EE:FF:00:11:22:33:44:55:66:77:88:99:AA:BB:CC:DD:EE:FF:00:11:22:33:44:55:66:77:88:99"
    };

    [TestCase("172.21.0.40", null, true)]
    [TestCase("172.21.0.40", 8007, true)]
    [TestCase("172.21.0.40", 8008, false)]
    [TestCase("pbs.cobalt.local", null, false)]
    [TestCase("172.21.9.40", null, true)]
    public void Matches_ShouldCompareHostAndPortOfEveryEntryUrl(string host, int? port, bool expected) =>
        Assert.That(PbsWriterMatcher.Matches(Server("https://172.21.0.40:8007", "https://172.21.9.40:8007"), host, port, null), Is.EqualTo(expected));

    [Test]
    public void Matches_WhenSameFingerprintUnderAnotherName_ShouldMatch() =>
        Assert.That(PbsWriterMatcher.Matches(Server("https://172.21.0.40:8007"), "pbs.cobalt.local", null,
            "aa:bb:cc:dd:ee:ff:00:11:22:33:44:55:66:77:88:99:aa:bb:cc:dd:ee:ff:00:11:22:33:44:55:66:77:88:99"), Is.True);
}
