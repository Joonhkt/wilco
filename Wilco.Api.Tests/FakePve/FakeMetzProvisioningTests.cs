using System.Text.Json.Nodes;
using Wilco.FakePve;

namespace Wilco.Api.Tests.FakePve;

/// <summary>
///     Live register of the clients of the fake Metz cluster and task engine of the fake Semaphore when it targets a fake Proxmox: the
///     deployment or destruction task stops after its checks and runs until the end of its continuation (played by FakeMetzProvisioner).
/// </summary>
[TestFixture]
public sealed class FakeMetzProvisioningTests
{
    private const int DeployTemplate = 1;
    private const int DestroyTemplate = 2;
    private const int RestartAppTemplate = 4;

    [Test]
    public async Task AllRules()
    {
        await Scenarios.RunAsync(
            ("Deploy_WhenAProxmoxTargetIsSet_ShouldStopAfterTheChecksAndRunUntilItsSuiteEnds", Deploy_WhenAProxmoxTargetIsSet_ShouldStopAfterTheChecksAndRunUntilItsSuiteEnds),
            ("Destroy_WhenTheSuiteFailsOrTheTaskIsStopped_ShouldEndAccordingly", Destroy_WhenTheSuiteFailsOrTheTaskIsStopped_ShouldEndAccordingly),
            ("FreeSlot_WhenClientsAreDeployedAndDestroyed_ShouldGiveTheFirstFreeSlice", () => { FreeSlot_WhenClientsAreDeployedAndDestroyed_ShouldGiveTheFirstFreeSlice(); return Task.CompletedTask; }),
            ("Tasks_WhenNoProxmoxTargetOrForADeployedClient_ShouldKeepTheJournalOnlyBehaviourAndKnowTheClient", Tasks_WhenNoProxmoxTargetOrForADeployedClient_ShouldKeepTheJournalOnlyBehaviourAndKnowTheClient),
            ("WithVlan_WhenNet0HasATagOrNot_ShouldSetTheClientVlan", () => { WithVlan_WhenNet0HasATagOrNot_ShouldSetTheClientVlan(); return Task.CompletedTask; }));

        async Task Deploy_WhenAProxmoxTargetIsSet_ShouldStopAfterTheChecksAndRunUntilItsSuiteEnds()
        {
            var state = State("http://pve.test:8006");
            var task = state.AddTask(FakeSemaphoreState.MetzProject, Launch(DeployTemplate, new JsonObject
            {
                ["client_code"] = "gamma", ["client_name"] = "Gamma Conseil", ["pool"] = "gamma", ["vlan"] = 206, ["app_version"] = "1.3.0",
                ["vms"] = new JsonArray(new JsonObject { ["vmid"] = 5060, ["name"] = "gamma-app-01", ["role"] = "app" },
                    new JsonObject { ["vmid"] = 5061, ["name"] = "gamma-db-01", ["role"] = "db" })
            }));
            var id = (int)task["id"]!;
            Assert.That(state.Runs.TryRead(out var run), Is.True, "suite à jouer sur le faux Proxmox");

            await WaitAsync(() => Status(state, id) == "running");
            var waiting = Status(state, id);
            state.Append(run!, "", "TASK [Créer le pool gamma] ***", "changed: [localhost]");
            state.Complete(run!, fails: false);
            await WaitAsync(() => Status(state, id) == "success");

            Assert.Multiple(() =>
            {
                Assert.That(run!.Effect, Is.TypeOf<FakeMetzDeployment>());
                var deployment = (FakeMetzDeployment)run.Effect;
                Assert.That(deployment is { Code: "gamma", Name: "Gamma Conseil", Pool: "gamma", Vlan: 206, Version: "1.3.0", Storage: "ceph-vm" }, Is.True);
                Assert.That(deployment.Vms, Is.EqualTo(new[]
                {
                    new FakeMetzDeployVm(5060, "gamma-app-01", "app", "tpl-win2022-app"), new FakeMetzDeployVm(5061, "gamma-db-01", "db", "tpl-debian12-mariadb")
                }), "VM de l'environnement du client, templates des règles");
                Assert.That(waiting, Is.EqualTo("running"), "script affiché, suite pas finie");
                Assert.That(Status(state, id), Is.EqualTo("success"));
                Assert.That(Output(state, id), Does.Contain("TASK [Vérifier que le client n'existe pas] ").And.Contain("changed: [localhost]"));
            });
        }

        async Task Destroy_WhenTheSuiteFailsOrTheTaskIsStopped_ShouldEndAccordingly()
        {
            var state = State("http://pve.test:8006");
            var failing = (int)state.AddTask(FakeSemaphoreState.MetzProject, Launch(DestroyTemplate, new JsonObject { ["client_code"] = "fjord", ["confirmation"] = "fjord" }))["id"]!;
            state.Runs.TryRead(out var failingRun);
            var stopped = (int)state.AddTask(FakeSemaphoreState.MetzProject, Launch(DestroyTemplate, new JsonObject { ["client_code"] = "eole", ["confirmation"] = "eole" }))["id"]!;
            state.Runs.TryRead(out var stoppedRun);

            await WaitAsync(() => Status(state, failing) == "running" && Status(state, stopped) == "running");
            state.Append(failingRun!, "", "TASK [Supprimer le pool fjord] ***", "fatal: [localhost]: FAILED! => {}");
            state.Complete(failingRun!, fails: true);
            state.Stop(FakeSemaphoreState.MetzProject, stopped);
            var appendedAfterStop = state.Append(stoppedRun!, "changed: [localhost]");
            await WaitAsync(() => Status(state, failing) == "error" && Status(state, stopped) == "stopped");

            Assert.Multiple(() =>
            {
                Assert.That(failingRun!.Effect, Is.EqualTo(new FakeMetzDestruction("fjord", "fjord")), "pool du client (« {code} » des règles)");
                Assert.That(Status(state, failing), Is.EqualTo("error"));
                Assert.That(appendedAfterStop, Is.False, "arrêt demandé : le playbook s'interrompt");
                Assert.That(Status(state, stopped), Is.EqualTo("stopped"));
            });
        }

        void FreeSlot_WhenClientsAreDeployedAndDestroyed_ShouldGiveTheFirstFreeSlice()
        {
            var registry = new FakeMetzRegistry();
            var initial = registry.FreeSlot(FakeMetzClients.VmIdBase, FakeMetzClients.VmIdStep, 2);

            var gamma = registry.Add("gamma", "Gamma Conseil", "1.3.0", 216, [new FakeMetzClients.Vm(5160, "gamma-app-01", "app"), new FakeMetzClients.Vm(5161, "gamma-db-01", "db")]);
            var afterDeploy = registry.FreeSlot(FakeMetzClients.VmIdBase, FakeMetzClients.VmIdStep, 2);
            var removed = registry.Remove("eole");
            var afterDestroy = registry.FreeSlot(FakeMetzClients.VmIdBase, FakeMetzClients.VmIdStep, 2);

            Assert.Multiple(() =>
            {
                Assert.That(initial, Is.EqualTo(16), "quatorze clients de départ et deux déploiements inachevés");
                Assert.That(gamma.Index, Is.EqualTo(16), "rang suivant : requêtes et sondes propres");
                Assert.That(registry.Find("gamma"), Is.EqualTo(gamma));
                Assert.That(afterDeploy, Is.EqualTo(17));
                Assert.That(removed?.Code, Is.EqualTo("eole"));
                Assert.That(afterDestroy, Is.EqualTo(4), "tranche d'Éole libérée");
                Assert.That(FakeMetzClients.Find("eole"), Is.Not.Null, "les clients de départ (faux Guacamole) ne changent pas");
            });
        }

        async Task Tasks_WhenNoProxmoxTargetOrForADeployedClient_ShouldKeepTheJournalOnlyBehaviourAndKnowTheClient()
        {
            var registry = new FakeMetzRegistry();
            var journalOnly = State(null, registry);
            var deploy = (int)journalOnly.AddTask(FakeSemaphoreState.MetzProject, Launch(DeployTemplate, new JsonObject { ["client_code"] = "gamma" }))["id"]!;
            var before = (int)journalOnly.AddTask(FakeSemaphoreState.MetzProject, Launch(RestartAppTemplate, new JsonObject { ["client_code"] = "gamma" }))["id"]!;
            registry.Add("gamma", "Gamma Conseil", "1.3.0", 216, [new FakeMetzClients.Vm(5160, "gamma-app-01", "app"), new FakeMetzClients.Vm(5161, "gamma-db-01", "db")]);
            var after = (int)journalOnly.AddTask(FakeSemaphoreState.MetzProject, Launch(RestartAppTemplate, new JsonObject { ["client_code"] = "gamma" }))["id"]!;
            await Task.Delay(400);

            Assert.Multiple(() =>
            {
                Assert.That(journalOnly.Runs.TryRead(out _), Is.False, "sans cible : journal seulement");
                Assert.That(Status(journalOnly, deploy), Is.EqualTo("success"));
                Assert.That(Output(journalOnly, deploy), Does.Contain("Cloner le template tpl-win2022-app").And.Contain("\"vmid\": 5160"));
                Assert.That(Status(journalOnly, before), Is.EqualTo("error"), "client inconnu avant son déploiement");
                Assert.That(Status(journalOnly, after), Is.EqualTo("success"), "registre lu à chaque tâche");
                Assert.That(Output(journalOnly, after), Does.Contain("ok: [gamma-app-01]"));
            });
        }

        void WithVlan_WhenNet0HasATagOrNot_ShouldSetTheClientVlan()
        {
            Assert.Multiple(() =>
            {
                Assert.That(FakeMetzProvisioner.WithVlan("virtio=BC:24:11:03:F0:01,bridge=vmbr0,firewall=1", 206),
                    Is.EqualTo("virtio=BC:24:11:03:F0:01,bridge=vmbr0,firewall=1,tag=206"));
                Assert.That(FakeMetzProvisioner.WithVlan("virtio=BC:24:11:03:F0:01,bridge=vmbr0,tag=20,firewall=1", 207),
                    Is.EqualTo("virtio=BC:24:11:03:F0:01,bridge=vmbr0,firewall=1,tag=207"));
                Assert.That(FakeMetzProvisioner.Resources("L"), Is.EqualTo((8, 32768)));
                Assert.That(FakeMetzProvisioner.Resources("XL"), Is.Null);
            });
        }
    }

    private static FakeSemaphoreState State(string? pveUrl, FakeMetzRegistry? registry = null) =>
        new(new FakeServicesOptions { SemaphoreStep = TimeSpan.FromMilliseconds(1), SemaphorePveUrl = pveUrl }, registry ?? new FakeMetzRegistry());

    private static JsonObject Launch(int template, JsonObject variables) =>
        new() { ["template_id"] = template, ["environment"] = variables.ToJsonString() };

    /// <summary>Waits (up to 10 s) for the state of the fake Semaphore, which follows the clock, to reach <paramref name="condition" />; fails otherwise.</summary>
    private static async Task WaitAsync(Func<bool> condition)
    {
        var limit = DateTime.UtcNow.AddSeconds(10);
        while (!condition() && DateTime.UtcNow < limit)
            await Task.Delay(10);
        Assert.That(condition(), Is.True, "l'état attendu du faux Semaphore n'est pas venu");
    }

    private static string? Status(FakeSemaphoreState state, int id) => (string?)state.Task(FakeSemaphoreState.MetzProject, id)!["status"];

    private static string Output(FakeSemaphoreState state, int id) =>
        string.Join("\n", state.Output(FakeSemaphoreState.MetzProject, id)!.Select(l => (string?)l!["output"]));
}
