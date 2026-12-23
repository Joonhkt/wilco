using System.Text;
using System.Text.Json.Nodes;
using Entities.Models;
using Wilco.Api.Connectors;

namespace Wilco.Api.Tests.Connectors;

/// <summary>Reading of Guacamole REST API responses (examples in the 1.5 format) and link that opens a connection.</summary>
[TestFixture]
public sealed class GuacamoleJsonTests
{
    private const string Connections = """
        {
          "1": {"name":"acme-app-01 (RDP)","identifier":"1","parentIdentifier":"3","protocol":"rdp",
                "attributes":{"guacd-encryption":null,"failover-only":null,"weight":null,"max-connections":null},"activeConnections":1,"lastActive":1759478400000},
          "2": {"name":"acme-db-01 (SSH)","identifier":"2","parentIdentifier":"3","protocol":"ssh","attributes":{},"activeConnections":0},
          "15": {"name":"docker1 (SSH)","identifier":"15","parentIdentifier":"ROOT","protocol":"ssh","attributes":{},"activeConnections":0},
          "16": {"name":"orphelin","identifier":"16","parentIdentifier":"99","protocol":"vnc"}
        }
        """;

    private const string Groups = """
        {
          "1": {"name":"Clients","identifier":"1","parentIdentifier":"ROOT","type":"ORGANIZATIONAL","activeConnections":1,"attributes":{}},
          "3": {"name":"ACME Industrie","identifier":"3","parentIdentifier":"1","type":"ORGANIZATIONAL","activeConnections":1,"attributes":{}}
        }
        """;

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("ConnectionBody_WhenCreating_ShouldCarryTheRdpParametersAndAttributesWithoutIdentifier", ConnectionBody_WhenCreating_ShouldCarryTheRdpParametersAndAttributesWithoutIdentifier),
            ("ReadGroups_ShouldGiveEachGroupItsPathFromTheRootAndSortByPath", ReadGroups_ShouldGiveEachGroupItsPathFromTheRootAndSortByPath),
            ("ReadConnections_ShouldNameTheParentGroupAndSortByGroupThenName", ReadConnections_ShouldNameTheParentGroupAndSortByGroupThenName),
            ("ReadToken_ShouldReadTheTokenAndDataSources", ReadToken_ShouldReadTheTokenAndDataSources),
            ("ClientUrl_ShouldEncodeIdentifierTypeAndDataSourceLikeTheGuacamoleClient", ClientUrl_ShouldEncodeIdentifierTypeAndDataSourceLikeTheGuacamoleClient),
            ("ConnectionBody_WhenUpdating_ShouldNameTheConnection", ConnectionBody_WhenUpdating_ShouldNameTheConnection),
            ("ReadConnection_ShouldReadACreatedConnectionWithoutItsParameters", ReadConnection_ShouldReadACreatedConnectionWithoutItsParameters),
            ("ReadGroups_WhenParentsLoop_ShouldStop", ReadGroups_WhenParentsLoop_ShouldStop),
            ("ReadToken_WhenNoToken_ShouldThrow", ReadToken_WhenNoToken_ShouldThrow),
            ("ReadConnections_WhenEmpty_ShouldReturnNothing", ReadConnections_WhenEmpty_ShouldReturnNothing),
            ("ReadError_ShouldReadMessageAndType (\"\"\"{\"message\":\"Permission Denied.\",\"translatableMessage\":{\"key\":\"APP.TEXT_UNTRANSLATED\"},\"statusCode\":null,\"expected\":null,\"type\":\"PERMISSION_DENIED\"}\"\"\", \"Permission Denied.\", \"PERMISSION_DENIED\")", () => ReadError_ShouldReadMessageAndType("""{"message":"Permission Denied.","translatableMessage":{"key":"APP.TEXT_UNTRANSLATED"},"statusCode":null,"expected":null,"type":"PERMISSION_DENIED"}""", "Permission Denied.", "PERMISSION_DENIED")),
            ("ReadError_ShouldReadMessageAndType (\"\"\"{\"message\":\"Invalid login.\",\"type\":\"INVALID_CREDENTIALS\"}\"\"\", \"Invalid login.\", \"INVALID_CREDENTIALS\")", () => ReadError_ShouldReadMessageAndType("""{"message":"Invalid login.","type":"INVALID_CREDENTIALS"}""", "Invalid login.", "INVALID_CREDENTIALS")),
            ("""ReadError_WhenNotJson_ShouldReturnNull ("")""", () => ReadError_WhenNotJson_ShouldReturnNull("")),
            ("""ReadError_WhenNotJson_ShouldReturnNull ("<html>404</html>")""", () => ReadError_WhenNotJson_ShouldReturnNull("<html>404</html>")),
            ("ReadConnection_WhenNoIdentifier_ShouldThrow (\"\"\"{\"name\":\"sans identifiant\",\"protocol\":\"rdp\"}\"\"\")", () => ReadConnection_WhenNoIdentifier_ShouldThrow("""{"name":"sans identifiant","protocol":"rdp"}""")),
            ("ReadConnection_WhenNoIdentifier_ShouldThrow (\"\"\"[{\"identifier\":\"1\"}]\"\"\")", () => ReadConnection_WhenNoIdentifier_ShouldThrow("""[{"identifier":"1"}]""")),
            ("ReadPermissionPatch_ShouldAddOrRemoveTheReadPermissionOfTheConnection (true, \"\"\"[{\"op\":\"add\",\"path\":\"/connectionPermissions/21\",\"value\":\"READ\"}]\"\"\")", () => ReadPermissionPatch_ShouldAddOrRemoveTheReadPermissionOfTheConnection(true, """[{"op":"add","path":"/connectionPermissions/21","value":"READ"}]""")),
            ("ReadPermissionPatch_ShouldAddOrRemoveTheReadPermissionOfTheConnection (false, \"\"\"[{\"op\":\"remove\",\"path\":\"/connectionPermissions/21\",\"value\":\"READ\"}]\"\"\")", () => ReadPermissionPatch_ShouldAddOrRemoveTheReadPermissionOfTheConnection(false, """[{"op":"remove","path":"/connectionPermissions/21","value":"READ"}]""")));

        void ConnectionBody_WhenCreating_ShouldCarryTheRdpParametersAndAttributesWithoutIdentifier()
        {
            var body = JsonNode.Parse(GuacamoleJson.ConnectionBody(new GuacamoleRdpConnection
            {
                Name = "ab-testsso-1 (test-sso, 3f2a9c)", ParentIdentifier = "9", Hostname = "172.21.30.12", Username = @".\Administrateur",
                Password = "Mot-de-passe-VM-42"
            }))!;

            Assert.Multiple(() =>
            {
                Assert.That(body["identifier"], Is.Null, "création : Guacamole donne l'identifiant");
                Assert.That(body["parentIdentifier"]!.GetValue<string>(), Is.EqualTo("9"));
                Assert.That(body["protocol"]!.GetValue<string>(), Is.EqualTo("rdp"));
                Assert.That(body["parameters"]!.AsObject().ToDictionary(p => p.Key, p => p.Value!.GetValue<string>()), Is.EqualTo(new Dictionary<string, string>
                {
                    ["hostname"] = "172.21.30.12", ["port"] = "3389", ["username"] = @".\Administrateur", ["password"] = "Mot-de-passe-VM-42", ["security"] = "nla",
                    ["ignore-cert"] = "true"
                }), "paramètres en texte, comme l'interface de Guacamole");
                Assert.That(body["attributes"]!.AsObject().Select(a => a.Key), Does.Contain("max-connections").And.Contain("guacd-hostname"),
                    "attributs toujours envoyés (Guacamole les lit à chaque écriture)");
            });
        }

        void ReadGroups_ShouldGiveEachGroupItsPathFromTheRootAndSortByPath()
        {
            var groups = GuacamoleJson.ReadGroups("""
                {
                  "3": {"name":"ACME Industrie","identifier":"3","parentIdentifier":"1","type":"ORGANIZATIONAL","activeConnections":1,"attributes":{}},
                  "1": {"name":"Clients","identifier":"1","parentIdentifier":"ROOT","type":"ORGANIZATIONAL","activeConnections":1,"attributes":{}},
                  "9": {"name":"Labo","identifier":"9","parentIdentifier":"ROOT","type":"ORGANIZATIONAL","activeConnections":0,"attributes":{}},
                  "12": {"name":"Caché","identifier":"12","parentIdentifier":"40","type":"BALANCING","activeConnections":0,"attributes":{}}
                }
                """);

            Assert.Multiple(() =>
            {
                Assert.That(groups.Select(g => g.Path), Is.EqualTo(new[] { "Caché", "Clients", "Clients › ACME Industrie", "Labo" }),
                    "parent invisible du compte : le chemin s'arrête au groupe");
                Assert.That(groups.Single(g => g.Identifier == "3") is { Name: "ACME Industrie", ParentIdentifier: "1" }, Is.True);
            });
        }

        void ReadConnections_ShouldNameTheParentGroupAndSortByGroupThenName()
        {
            var connections = GuacamoleJson.ReadConnections(Connections, Groups);

            Assert.Multiple(() =>
            {
                Assert.That(connections.Select(c => c.Name), Is.EqualTo(new[] { "docker1 (SSH)", "orphelin", "acme-app-01 (RDP)", "acme-db-01 (SSH)" }),
                    "sans groupe connu d'abord, puis par groupe et par nom");
                Assert.That(connections.Single(c => c.Identifier == "1") is
                    { Protocol: "rdp", ParentIdentifier: "3", GroupName: "ACME Industrie", ActiveConnections: 1 }, Is.True);
                Assert.That(connections.Single(c => c.Identifier == "15") is { ParentIdentifier: "ROOT", GroupName: null }, Is.True, "racine : pas de groupe");
                Assert.That(connections.Single(c => c.Identifier == "16").GroupName, Is.Null, "groupe invisible pour le compte");
                Assert.That(GuacamoleJson.CountGroups(Groups), Is.EqualTo(2));
            });
        }

        void ReadToken_ShouldReadTheTokenAndDataSources()
        {
            var token = GuacamoleJson.ReadToken("""
                {"authToken":"C90FD5D9C8E3A0F1B2","username":"wilco","dataSource":"mysql","availableDataSources":["mysql","mysql-shared"]}
                """);

            Assert.Multiple(() =>
            {
                Assert.That(token.AuthToken, Is.EqualTo("C90FD5D9C8E3A0F1B2"));
                Assert.That(token.DataSource, Is.EqualTo("mysql"));
                Assert.That(token.AvailableDataSources, Is.EqualTo(new[] { "mysql", "mysql-shared" }));
                Assert.That(token.ToString(), Does.Not.Contain("C90FD5D9C8E3A0F1B2"), "jamais le jeton dans un log");
            });
        }

        void ClientUrl_ShouldEncodeIdentifierTypeAndDataSourceLikeTheGuacamoleClient()
        {
            var url = GuacamoleJson.ClientUrl("https://outils.example.com/guacamole/", "1", "mysql");
            var encoded = url["https://outils.example.com/guacamole/#/client/".Length..];

            Assert.Multiple(() =>
            {
                // "1\0c\0mysql" in base64: MQBjAG15c3Fs (no padding here).
                Assert.That(url, Is.EqualTo("https://outils.example.com/guacamole/#/client/MQBjAG15c3Fs"));
                Assert.That(Encoding.UTF8.GetString(Convert.FromBase64String(Uri.UnescapeDataString(encoded))), Is.EqualTo("1\0c\0mysql"));
                Assert.That(GuacamoleJson.ClientUrl("https://g.local", "12", "mysql"), Does.EndWith("%3D"), "remplissage « = » encodé pour l'URL");
            });
        }

        void ConnectionBody_WhenUpdating_ShouldNameTheConnection()
        {
            var body = JsonNode.Parse(GuacamoleJson.ConnectionBody(new GuacamoleRdpConnection
            {
                Identifier = "21", Name = "vm", ParentIdentifier = "9", Hostname = "172.21.30.13", IgnoreCert = false
            }))!;

            Assert.Multiple(() =>
            {
                Assert.That(body["identifier"]!.GetValue<string>(), Is.EqualTo("21"));
                Assert.That(body["parameters"]!["ignore-cert"]!.GetValue<string>(), Is.Empty, "booléen faux de Guacamole : vide");
            });
        }

        void ReadConnection_ShouldReadACreatedConnectionWithoutItsParameters()
        {
            // Response to POST …/connections (Guacamole 1.5): the created connection, without its parameters.
            var connection = GuacamoleJson.ReadConnection("""
                {"name":"ab-testsso-1 (test-sso, 3f2a9c)","identifier":"21","parentIdentifier":"9","protocol":"rdp",
                 "attributes":{"guacd-encryption":null,"failover-only":null,"weight":null,"max-connections":null,"guacd-hostname":null,"guacd-port":null,
                 "max-connections-per-user":null},"activeConnections":0}
                """);

            Assert.That(connection is { Identifier: "21", Name: "ab-testsso-1 (test-sso, 3f2a9c)", ParentIdentifier: "9", Protocol: "rdp", ActiveConnections: 0 },
                Is.True);
        }

        void ReadGroups_WhenParentsLoop_ShouldStop()
        {
            var groups = GuacamoleJson.ReadGroups("""
                {"1":{"name":"A","identifier":"1","parentIdentifier":"2"},"2":{"name":"B","identifier":"2","parentIdentifier":"1"}}
                """);

            Assert.That(groups.Select(g => g.Path), Is.EqualTo(new[] { "A › B", "B › A" }));
        }

        void ReadToken_WhenNoToken_ShouldThrow() =>
            Assert.That(() => GuacamoleJson.ReadToken("{\"message\":\"Invalid login.\"}"), Throws.InstanceOf<InvalidOperationException>());

        void ReadConnections_WhenEmpty_ShouldReturnNothing() =>
            Assert.That(GuacamoleJson.ReadConnections("{}", "{}"), Is.Empty);

        void ReadError_ShouldReadMessageAndType(string body, string message, string type) =>
            Assert.That(GuacamoleJson.ReadError(body), Is.EqualTo(new GuacamoleError(message, type)));

        void ReadError_WhenNotJson_ShouldReturnNull(string body) =>
            Assert.That(GuacamoleJson.ReadError(body), Is.Null);

        void ReadConnection_WhenNoIdentifier_ShouldThrow(string json) =>
            Assert.That(() => GuacamoleJson.ReadConnection(json), Throws.InstanceOf<InvalidOperationException>());

        void ReadPermissionPatch_ShouldAddOrRemoveTheReadPermissionOfTheConnection(bool read, string expected) =>
            Assert.That(GuacamoleJson.ReadPermissionPatch("21", read), Is.EqualTo(expected));
    }
}
