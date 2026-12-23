using System.Text.Json;
using Entities.Models;
using Wilco.Api.Connectors;

namespace Wilco.Api.Tests.Connectors;

/// <summary>Reading of Semaphore API responses (examples in the v2.10 format) and bodies of writes.</summary>
[TestFixture]
public sealed class SemaphoreJsonTests
{
    private const string Templates = """
        [
          {"id":7,"project_id":1,"inventory_id":1,"repository_id":1,"environment_id":1,"view_id":null,"name":"Relancer le service",
           "playbook":"mariadb-kill-query.yml","arguments":null,"allow_override_args_in_task":false,"description":"KILL QUERY",
           "vault_key_id":null,"type":"","start_version":null,"build_template_id":null,"autorun":false,
           "survey_vars":[{"name":"query_id","title":"Identifiant de la requête","description":"","type":"int","required":true,"values":[],"default_value":""}],
           "suppress_success_alerts":false,"app":"ansible","git_branch":null,"task_params":{},"tasks":3},
          {"id":1,"project_id":1,"inventory_id":1,"repository_id":1,"environment_id":null,"name":"Déployer un client","playbook":"deploy-client.yml",
           "description":"","survey_vars":[{"name":"taille","title":"Taille","type":"enum","required":true,
             "values":[{"name":"Petite","value":"S"},{"name":"Moyenne","value":"M"}],"default_value":"M"}]},
          {"id":3,"project_id":1,"name":"Redémarrer la base","playbook":"restart-mariadb.yml","survey_vars":null}
        ]
        """;

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Status_ShouldMapEverySemaphoreStatus", Status_ShouldMapEverySemaphoreStatus),
            ("ReadTasks_ShouldMapStatusesDatesUserAndTemplateAndSortNewestFirst", ReadTasks_ShouldMapStatusesDatesUserAndTemplateAndSortNewestFirst),
            ("ReadEnvironments_ShouldReadExtraVarsAndNeverThePasswordOrSecrets", ReadEnvironments_ShouldReadExtraVarsAndNeverThePasswordOrSecrets),
            ("ReadTemplates_ShouldReadSurveyVarsWithTheirChoicesAndDefaults", ReadTemplates_ShouldReadSurveyVarsWithTheirChoicesAndDefaults),
            ("ReadTemplates_WhenASecretVariableHasADefault_ShouldNeverReadIt", ReadTemplates_WhenASecretVariableHasADefault_ShouldNeverReadIt),
            ("EnvironmentBodies_ShouldCarryProjectNameVarsAndKeepEnvironmentVariablesOnUpdate", EnvironmentBodies_ShouldCarryProjectNameVarsAndKeepEnvironmentVariablesOnUpdate),
            ("TaskBody_ShouldPassExtraVarsAsAJsonStringInEnvironment", TaskBody_ShouldPassExtraVarsAsAJsonStringInEnvironment),
            ("TaskBody_WhenSecretsAreGiven_ShouldPutThemInTheSecretField", TaskBody_WhenSecretsAreGiven_ShouldPutThemInTheSecretField),
            ("MergeVars_ShouldOverlayLaunchVariablesOnTheEnvironmentOnes", MergeVars_ShouldOverlayLaunchVariablesOnTheEnvironmentOnes),
            ("ReadOutput_ShouldKeepChronologicalOrderAndSemaphoreOrderForTies", ReadOutput_ShouldKeepChronologicalOrderAndSemaphoreOrderForTies),
            ("ReadTask_WhenSingleTaskHasNoTemplateFields_ShouldLeaveTheNameEmpty", ReadTask_WhenSingleTaskHasNoTemplateFields_ShouldLeaveTheNameEmpty),
            ("""ReadError_ShouldFindTheReasonInJsonOrShortText ("{\"error\":\"Task is not running\"}", "Task is not running")""", () => ReadError_ShouldFindTheReasonInJsonOrShortText("{\"error\":\"Task is not running\"}", "Task is not running")),
            ("""ReadError_ShouldFindTheReasonInJsonOrShortText ("{\"message\":\"invalid template\"}", "invalid template")""", () => ReadError_ShouldFindTheReasonInJsonOrShortText("{\"message\":\"invalid template\"}", "invalid template")),
            ("""ReadError_ShouldFindTheReasonInJsonOrShortText ("Not Found", "Not Found")""", () => ReadError_ShouldFindTheReasonInJsonOrShortText("Not Found", "Not Found")),
            ("""ReadError_ShouldFindTheReasonInJsonOrShortText ("<html><body>502 Bad Gateway</body></html>", null)""", () => ReadError_ShouldFindTheReasonInJsonOrShortText("<html><body>502 Bad Gateway</body></html>", null)),
            ("""ReadError_ShouldFindTheReasonInJsonOrShortText ("", null)""", () => ReadError_ShouldFindTheReasonInJsonOrShortText("", null)),
            ("ReadProjects_WhenNotAnArray_ShouldThrow", ReadProjects_WhenNotAnArray_ShouldThrow));

        void Status_ShouldMapEverySemaphoreStatus()
        {
            (string? value, SemaphoreTaskStatus expected)[] cases =
            [
                ("waiting", SemaphoreTaskStatus.Waiting),
                ("starting", SemaphoreTaskStatus.Starting),
                ("running", SemaphoreTaskStatus.Running),
                ("confirmed", SemaphoreTaskStatus.Running),
                ("success", SemaphoreTaskStatus.Success),
                ("error", SemaphoreTaskStatus.Error),
                ("stopping", SemaphoreTaskStatus.Stopping),
                ("stopped", SemaphoreTaskStatus.Stopped),
                ("rejected", SemaphoreTaskStatus.Stopped),
                ("not_executed", SemaphoreTaskStatus.Stopped),
                ("bizarre", SemaphoreTaskStatus.Unknown),
                (null, SemaphoreTaskStatus.Unknown),
            ];
            var fautes = new List<string>();
            foreach (var (value, expected) in cases)
            {
                var obtenu = SemaphoreJson.Status(value);
                if (!Equals(obtenu, expected))
                    fautes.Add($"({value}) : attendu {expected}, obtenu {obtenu}");
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void ReadTasks_ShouldMapStatusesDatesUserAndTemplateAndSortNewestFirst()
        {
            const string json = """
                [
                  {"id":41,"template_id":3,"project_id":1,"status":"error","debug":false,"dry_run":false,"diff":false,"playbook":"","environment":"",
                   "limit":"","user_id":1,"created":"2026-09-28T07:00:00.123456789Z","start":"2026-09-28T07:00:02Z","end":"2026-09-28T07:01:10Z",
                   "message":"","commit_hash":"3f9c2e1","commit_message":"","tpl_playbook":"restart-mariadb.yml","tpl_alias":"Redémarrer la base",
                   "tpl_type":"","tpl_app":"ansible","user_name":"amartin"},
                  {"id":42,"template_id":7,"project_id":1,"status":"running","environment":"{\"query_id\": 4012}","created":"2026-10-03T08:15:00Z",
                   "start":"2026-10-03T08:15:02+02:00","end":null,"user_id":2,"user_name":"wilco","tpl_alias":"Relancer le service"},
                  {"id":40,"template_id":3,"project_id":1,"status":"waiting_confirmation","created":"2026-09-01T00:00:00Z","start":null,"end":null}
                ]
                """;

            var tasks = SemaphoreJson.ReadTasks(json);

            Assert.Multiple(() =>
            {
                Assert.That(tasks.Select(t => t.Id), Is.EqualTo(new[] { 42, 41, 40 }));
                Assert.That(tasks[0] is { Status: SemaphoreTaskStatus.Running, IsFinished: false, User: "wilco", TemplateName: "Relancer le service", End: null }, Is.True);
                Assert.That(tasks[0].ExtraVarsJson, Is.EqualTo("{\"query_id\": 4012}"));
                Assert.That(tasks[0].Start, Is.EqualTo(new DateTimeOffset(2026, 10, 3, 6, 15, 2, TimeSpan.Zero)), "décalage horaire respecté");
                Assert.That(tasks[1] is { Status: SemaphoreTaskStatus.Error, IsFinished: true, User: "amartin", ExtraVarsJson: null }, Is.True);
                Assert.That(tasks[1].End, Is.EqualTo(new DateTimeOffset(2026, 9, 28, 7, 1, 10, TimeSpan.Zero)));
                Assert.That(tasks[2].Status, Is.EqualTo(SemaphoreTaskStatus.Waiting));
            });
        }

        void ReadEnvironments_ShouldReadExtraVarsAndNeverThePasswordOrSecrets()
        {
            const string json = """
                [{"id":2,"name":"acme","project_id":1,"password":"ancien-mot-de-passe","json":"{\"client_code\": \"acme\"}","env":"{\"TZ\":\"Europe/Paris\"}",
                  "secrets":[{"id":10,"name":"mariadb_root_password","type":"var","secret":"chut"}]},
                 {"id":1,"name":".regles","project_id":1,"password":null,"json":"","env":null,"secrets":[]}]
                """;

            var environments = SemaphoreJson.ReadEnvironments(json);
            var serialized = JsonSerializer.Serialize(environments);

            Assert.Multiple(() =>
            {
                Assert.That(environments.Select(e => e.Name), Is.EqualTo(new[] { ".regles", "acme" }));
                Assert.That(environments[1].ExtraVarsJson, Is.EqualTo("{\"client_code\":\"acme\"}"), "JSON compact");
                Assert.That(environments[0].ExtraVarsJson, Is.EqualTo("{}"), "vide : objet vide");
                Assert.That(serialized, Does.Not.Contain("ancien-mot-de-passe").And.Not.Contain("chut").And.Not.Contain("mariadb_root_password"));
                Assert.That(SemaphoreJson.ReadEnvironmentVariables(JsonSerializer.Serialize(JsonDocument.Parse(json).RootElement[0])),
                    Is.EqualTo("{\"TZ\":\"Europe/Paris\"}"), "variables d'environnement à reporter");
            });
        }

        void ReadTemplates_ShouldReadSurveyVarsWithTheirChoicesAndDefaults()
        {
            var templates = SemaphoreJson.ReadTemplates(Templates);
            var kill = templates.Single(t => t.Id == 7);
            var deploy = templates.Single(t => t.Id == 1);

            Assert.Multiple(() =>
            {
                Assert.That(templates.Select(t => t.Name), Is.EqualTo(new[] { "Déployer un client", "Redémarrer la base", "Relancer le service" }), "par nom");
                Assert.That(kill is { ProjectId: 1, EnvironmentId: 1, Playbook: "mariadb-kill-query.yml", Description: "KILL QUERY" }, Is.True);
                Assert.That(kill.SurveyVars.Single() is { Name: "query_id", Title: "Identifiant de la requête", Type: "int", Required: true, DefaultValue: null },
                    Is.True, "valeur par défaut vide : aucune");
                Assert.That(deploy.EnvironmentId, Is.Null);
                Assert.That(deploy.Description, Is.Null);
                Assert.That(deploy.SurveyVars.Single().DefaultValue, Is.EqualTo("M"));
                Assert.That(deploy.SurveyVars.Single().Values.Select(v => (v.Name, v.Value)), Is.EqualTo(new[] { ("Petite", "S"), ("Moyenne", "M") }));
                Assert.That(templates.Single(t => t.Id == 3).SurveyVars, Is.Empty, "survey_vars null");
            });
        }

        void ReadTemplates_WhenASecretVariableHasADefault_ShouldNeverReadIt()
        {
            const string json = """
                [{"id":9,"project_id":1,"name":"Changer le mot de passe MariaDB","playbook":"mariadb-password.yml",
                  "survey_vars":[{"name":"nouveau_mot_de_passe","title":"Nouveau mot de passe","type":"secret","required":true,"values":[],
                                  "default_value":"P@ssw0rd-par-defaut"},
                                 {"name":"compte","title":"Compte","type":"","required":true,"values":[],"default_value":"root"}]}]
                """;

            var template = SemaphoreJson.ReadTemplates(json).Single();

            Assert.Multiple(() =>
            {
                Assert.That(template.SurveyVars[0] is { Type: "secret", Required: true, DefaultValue: null }, Is.True, "secret jamais lu");
                Assert.That(template.SurveyVars[1].DefaultValue, Is.EqualTo("root"));
                Assert.That(JsonSerializer.Serialize(template), Does.Not.Contain("P@ssw0rd-par-defaut"));
            });
        }

        void EnvironmentBodies_ShouldCarryProjectNameVarsAndKeepEnvironmentVariablesOnUpdate()
        {
            using var created = JsonDocument.Parse(SemaphoreJson.NewEnvironmentBody(1, "gamma", null));
            using var updated = JsonDocument.Parse(SemaphoreJson.UpdateEnvironmentBody(1, 9, "gamma", "{\"client_code\":\"gamma\"}", "{\"TZ\":\"Europe/Paris\"}"));

            Assert.Multiple(() =>
            {
                Assert.That(created.RootElement.GetProperty("project_id").GetInt32(), Is.EqualTo(1));
                Assert.That(created.RootElement.GetProperty("json").GetString(), Is.EqualTo("{}"));
                Assert.That(created.RootElement.GetProperty("env").GetString(), Is.EqualTo("{}"));
                Assert.That(created.RootElement.TryGetProperty("password", out _), Is.False, "jamais de mot de passe envoyé");
                Assert.That(updated.RootElement.GetProperty("id").GetInt32(), Is.EqualTo(9));
                Assert.That(updated.RootElement.GetProperty("env").GetString(), Is.EqualTo("{\"TZ\":\"Europe/Paris\"}"));
                Assert.That(updated.RootElement.TryGetProperty("secrets", out _), Is.False, "secrets laissés tels quels par Semaphore");
            });
        }

        void TaskBody_ShouldPassExtraVarsAsAJsonStringInEnvironment()
        {
            using var withVars = JsonDocument.Parse(SemaphoreJson.TaskBody(7, "{ \"query_id\": 4012 }"));
            using var withoutVars = JsonDocument.Parse(SemaphoreJson.TaskBody(5, null));

            Assert.Multiple(() =>
            {
                Assert.That(withVars.RootElement.GetProperty("template_id").GetInt32(), Is.EqualTo(7));
                Assert.That(withVars.RootElement.GetProperty("environment").GetString(), Is.EqualTo("{\"query_id\":4012}"), "un JSON en chaîne, compact");
                Assert.That(withVars.RootElement.GetProperty("debug").GetBoolean(), Is.False);
                Assert.That(withVars.RootElement.GetProperty("dry_run").GetBoolean(), Is.False);
                Assert.That(withoutVars.RootElement.TryGetProperty("environment", out _), Is.False);
            });
        }

        void TaskBody_WhenSecretsAreGiven_ShouldPutThemInTheSecretField()
        {
            using var body = JsonDocument.Parse(SemaphoreJson.TaskBody(7, "{\"client_code\":\"acme\"}", "{ \"mot_de_passe\": \"chut\" }"));

            Assert.Multiple(() =>
            {
                Assert.That(body.RootElement.GetProperty("secret").GetString(), Is.EqualTo("{\"mot_de_passe\":\"chut\"}"));
                Assert.That(body.RootElement.GetProperty("environment").GetString(), Does.Not.Contain("chut"));
            });
        }

        void MergeVars_ShouldOverlayLaunchVariablesOnTheEnvironmentOnes()
        {
            var merged = SemaphoreJson.MergeVars("{\"client_code\":\"acme\",\"app_version\":\"1.2.4\",\"vms\":[{\"vmid\":5000}]}",
                "{\"app_version\":\"1.3.0\",\"query_id\":4012}");

            Assert.Multiple(() =>
            {
                Assert.That(merged, Is.EqualTo("{\"client_code\":\"acme\",\"app_version\":\"1.3.0\",\"vms\":[{\"vmid\":5000}],\"query_id\":4012}"));
                Assert.That(SemaphoreJson.MergeVars(null, "{\"a\":1}"), Is.EqualTo("{\"a\":1}"));
                Assert.That(SemaphoreJson.MergeVars("{}", null), Is.Null, "aucune variable");
                Assert.That(() => SemaphoreJson.MergeVars("[1]", null), Throws.InstanceOf<InvalidOperationException>());
            });
        }

        void ReadOutput_ShouldKeepChronologicalOrderAndSemaphoreOrderForTies()
        {
            const string json = """
                [{"task_id":42,"time":"2026-10-03T08:15:03Z","output":"TASK [Gathering Facts] ***"},
                 {"task_id":42,"time":"2026-10-03T08:15:02Z","output":"PLAY [Relancer le service] ***"},
                 {"task_id":42,"time":"2026-10-03T08:15:03Z","output":"ok: [acme-db-01]"}]
                """;

            var lines = SemaphoreJson.ReadOutput(json);

            Assert.That(lines.Select(l => l.Output), Is.EqualTo(new[] { "PLAY [Relancer le service] ***", "TASK [Gathering Facts] ***", "ok: [acme-db-01]" }));
        }

        void ReadTask_WhenSingleTaskHasNoTemplateFields_ShouldLeaveTheNameEmpty()
        {
            var task = SemaphoreJson.ReadTask("""{"id":42,"template_id":7,"project_id":1,"status":"success","created":"2026-10-03T08:15:00Z","start":"0001-01-01T00:00:00Z"}""");

            Assert.Multiple(() =>
            {
                Assert.That(task is { Id: 42, TemplateId: 7, TemplateName: null, Status: SemaphoreTaskStatus.Success }, Is.True);
                Assert.That(task.Start, Is.Null, "date zéro de Go : pas de date");
            });
        }

        void ReadError_ShouldFindTheReasonInJsonOrShortText(string body, string? expected) =>
            Assert.That(SemaphoreJson.ReadError(body), Is.EqualTo(expected));

        void ReadProjects_WhenNotAnArray_ShouldThrow() =>
            Assert.That(() => SemaphoreJson.ReadProjects("{\"error\":\"x\"}"), Throws.InstanceOf<InvalidOperationException>());
    }
}
