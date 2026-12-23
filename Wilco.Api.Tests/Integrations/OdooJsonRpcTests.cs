using System.Text.Json;
using Wilco.Api.Integrations;

namespace Wilco.Api.Tests.Integrations;

[TestFixture]
public sealed class OdooJsonRpcTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Create_ShouldCallExecuteKwWithOneDictionaryOfValues", Create_ShouldCallExecuteKwWithOneDictionaryOfValues),
            ("Parse_WhenOdooServerError_ShouldKeepTheExceptionMessage", Parse_WhenOdooServerError_ShouldKeepTheExceptionMessage),
            ("Login_ShouldBuildACommonCallWithDatabaseLoginAndKey", Login_ShouldBuildACommonCallWithDatabaseLoginAndKey),
            ("Parse_WhenResult_ShouldReadUidAndCreatedId", Parse_WhenResult_ShouldReadUidAndCreatedId),
            ("ReadVersionAndFields_ShouldReadOdooAnswers", ReadVersionAndFields_ShouldReadOdooAnswers),
            ("TicketValues_WhenTeamOrRequesterMissing_ShouldLeaveTheirFieldsOut", TicketValues_WhenTeamOrRequesterMissing_ShouldLeaveTheirFieldsOut),
            ("FieldsGet_ShouldAskForTypesOnly", FieldsGet_ShouldAskForTypesOnly),
            ("Parse_WhenErrorWithoutData_ShouldFallBackToGenericMessage", Parse_WhenErrorWithoutData_ShouldFallBackToGenericMessage),
            ("RecordUrl_ShouldUseTheWebClientFormEveryVersionUnderstands", RecordUrl_ShouldUseTheWebClientFormEveryVersionUnderstands),
            ("""Parse_WhenNotJsonRpc_ShouldThrow ("<html><body>Bad Gateway</body></html>")""", () => Parse_WhenNotJsonRpc_ShouldThrow("<html><body>Bad Gateway</body></html>")),
            ("""Parse_WhenNotJsonRpc_ShouldThrow ("[1, 2]")""", () => Parse_WhenNotJsonRpc_ShouldThrow("[1, 2]")),
            ("Parse_WhenNotJsonRpc_ShouldThrow (\"\"\"{\"jsonrpc\": \"2.0\", \"id\": 1}\"\"\")", () => Parse_WhenNotJsonRpc_ShouldThrow("""{"jsonrpc": "2.0", "id": 1}""")));

        void Create_ShouldCallExecuteKwWithOneDictionaryOfValues()
        {
            var values = OdooJsonRpc.TicketValues("Prolongation refusée", "<p>Texte</p>", 3, "partner_email", "julie@example.com");
            using var json = JsonDocument.Parse(OdooJsonRpc.Create(2, "example", 7, "cle", "helpdesk.ticket", values));
            var parameters = json.RootElement.GetProperty("params");
            var args = parameters.GetProperty("args");

            Assert.Multiple(() =>
            {
                Assert.That(parameters.GetProperty("service").GetString(), Is.EqualTo("object"));
                Assert.That(parameters.GetProperty("method").GetString(), Is.EqualTo("execute_kw"));
                Assert.That(args[0].GetString(), Is.EqualTo("example"));
                Assert.That(args[1].GetInt32(), Is.EqualTo(7));
                Assert.That(args[2].GetString(), Is.EqualTo("cle"));
                Assert.That(args[3].GetString(), Is.EqualTo("helpdesk.ticket"));
                Assert.That(args[4].GetString(), Is.EqualTo("create"));
                Assert.That(args[5].GetArrayLength(), Is.EqualTo(1), "un seul jeu de valeurs : Odoo renvoie un identifiant");
                Assert.That(args[5][0].GetProperty("name").GetString(), Is.EqualTo("Prolongation refusée"));
                Assert.That(args[5][0].GetProperty("team_id").GetInt32(), Is.EqualTo(3));
                Assert.That(args[5][0].GetProperty("partner_email").GetString(), Is.EqualTo("julie@example.com"));
                Assert.That(args[6].ValueKind, Is.EqualTo(JsonValueKind.Object), "kwargs vide");
            });
        }

        void Parse_WhenOdooServerError_ShouldKeepTheExceptionMessage()
        {
            const string body = """
                                {"jsonrpc": "2.0", "id": 2, "error": {"code": 200, "message": "Odoo Server Error", "data": {
                                  "name": "odoo.exceptions.AccessDenied", "debug": "Traceback (most recent call last):\n...", "message": "Access Denied",
                                  "arguments": ["Access Denied"], "context": {}}}}
                                """;

            var (result, error) = OdooJsonRpc.Parse(body);

            Assert.Multiple(() =>
            {
                Assert.That(result, Is.Null);
                Assert.That(error!.Code, Is.EqualTo(200));
                Assert.That(error.Name, Is.EqualTo("odoo.exceptions.AccessDenied"));
                Assert.That(error.Readable, Is.EqualTo("Access Denied"));
                Assert.That(error.Debug, Does.StartWith("Traceback"));
            });
        }

        void Login_ShouldBuildACommonCallWithDatabaseLoginAndKey()
        {
            using var json = JsonDocument.Parse(OdooJsonRpc.Login(1, "example", "wilco@example.com", "cle"));
            var root = json.RootElement;
            var parameters = root.GetProperty("params");

            Assert.Multiple(() =>
            {
                Assert.That(root.GetProperty("jsonrpc").GetString(), Is.EqualTo("2.0"));
                Assert.That(root.GetProperty("method").GetString(), Is.EqualTo("call"));
                Assert.That(root.GetProperty("id").GetInt32(), Is.EqualTo(1));
                Assert.That(parameters.GetProperty("service").GetString(), Is.EqualTo("common"));
                Assert.That(parameters.GetProperty("method").GetString(), Is.EqualTo("login"));
                Assert.That(parameters.GetProperty("args").EnumerateArray().Select(a => a.GetString()), Is.EqualTo(new[] { "example", "wilco@example.com", "cle" }));
            });
        }

        void Parse_WhenResult_ShouldReadUidAndCreatedId()
        {
            var (uid, _) = OdooJsonRpc.Parse("""{"jsonrpc": "2.0", "id": 1, "result": 2}""");
            var (refused, _) = OdooJsonRpc.Parse("""{"jsonrpc": "2.0", "id": 1, "result": false}""");
            var (created, _) = OdooJsonRpc.Parse("""{"jsonrpc": "2.0", "id": 2, "result": 42}""");
            var (createdList, _) = OdooJsonRpc.Parse("""{"jsonrpc": "2.0", "id": 2, "result": [43]}""");

            Assert.Multiple(() =>
            {
                Assert.That(OdooJsonRpc.ReadUid(uid!.Value), Is.EqualTo(2));
                Assert.That(OdooJsonRpc.ReadUid(refused!.Value), Is.Null, "Odoo répond false quand il refuse l'identifiant ou la clé");
                Assert.That(OdooJsonRpc.ReadCreatedId(created!.Value), Is.EqualTo(42));
                Assert.That(OdooJsonRpc.ReadCreatedId(createdList!.Value), Is.EqualTo(43));
            });
        }

        void ReadVersionAndFields_ShouldReadOdooAnswers()
        {
            var (version, _) = OdooJsonRpc.Parse("""
                                                 {"jsonrpc": "2.0", "id": 1, "result": {"server_version": "17.0+e", "server_version_info": [17, 0, 0, "final", 0, "e"],
                                                  "server_serie": "17.0", "protocol_version": 1}}
                                                 """);
            var (fields, _) = OdooJsonRpc.Parse("""{"jsonrpc": "2.0", "id": 3, "result": {"name": {"type": "char"}, "team_id": {"type": "many2one"}}}""");

            Assert.Multiple(() =>
            {
                Assert.That(OdooJsonRpc.ReadVersion(version!.Value), Is.EqualTo(new OdooVersion("17.0+e", "17.0")));
                Assert.That(OdooJsonRpc.ReadFieldNames(fields!.Value), Is.EquivalentTo(new[] { "name", "team_id" }));
            });
        }

        void TicketValues_WhenTeamOrRequesterMissing_ShouldLeaveTheirFieldsOut()
        {
            var withoutTeam = OdooJsonRpc.TicketValues("Sujet", "<p>x</p>", null, "partner_email", null);
            var withoutField = OdooJsonRpc.TicketValues("Sujet", "<p>x</p>", null, null, "julie@example.com");

            Assert.Multiple(() =>
            {
                Assert.That(withoutTeam.Keys, Is.EquivalentTo(new[] { "name", "description" }));
                Assert.That(withoutField.Keys, Is.EquivalentTo(new[] { "name", "description" }));
                Assert.That(OdooJsonRpc.UsedFields(4, "x_studio_email"), Is.EqualTo(new[] { "name", "description", "team_id", "x_studio_email" }));
            });
        }

        void FieldsGet_ShouldAskForTypesOnly()
        {
            using var json = JsonDocument.Parse(OdooJsonRpc.FieldsGet(3, "example", 2, "cle", "helpdesk.ticket"));
            var args = json.RootElement.GetProperty("params").GetProperty("args");

            Assert.Multiple(() =>
            {
                Assert.That(args[4].GetString(), Is.EqualTo("fields_get"));
                Assert.That(args[5].GetArrayLength(), Is.Zero);
                Assert.That(args[6].GetProperty("attributes")[0].GetString(), Is.EqualTo("type"));
            });
        }

        void Parse_WhenErrorWithoutData_ShouldFallBackToGenericMessage()
        {
            var (_, error) = OdooJsonRpc.Parse("""{"jsonrpc": "2.0", "id": null, "error": {"code": 404, "message": "404: Not Found"}}""");

            Assert.That(error!.Readable, Is.EqualTo("404: Not Found"));
        }

        void RecordUrl_ShouldUseTheWebClientFormEveryVersionUnderstands() =>
            Assert.That(OdooJsonRpc.RecordUrl("https://example.odoo.com/", "helpdesk.ticket", 42),
                Is.EqualTo("https://example.odoo.com/web#id=42&model=helpdesk.ticket&view_type=form"));

        void Parse_WhenNotJsonRpc_ShouldThrow(string body) =>
            Assert.That(Assert.Catch(() => OdooJsonRpc.Parse(body)), Is.InstanceOf<JsonException>().Or.InstanceOf<FormatException>());
    }
}
