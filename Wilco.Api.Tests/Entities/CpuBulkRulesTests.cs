using Entities.Models;
using Entities.Services;
using Entities.Validation;

namespace Wilco.Api.Tests.Entities;

/// <summary>"Change the CPU" of several VMs: decision VM by VM, expected cases and Proxmox answers (hot-plug of vCPUs only).</summary>
[TestFixture]
public sealed class CpuBulkRulesTests
{
    private static CpuBulkFacts Vm(string status = "running", bool hotplug = false, int sockets = 1, int cores = 2, int? vcpus = null, string? lockName = null,
        bool template = false, bool ha = false, int nodeCores = 16, string cpu = "x86-64-v2-AES") =>
        new(101, "web-01", "pve1", status, template, lockName, ha, hotplug, cpu, new CpuShape(cpu, sockets, cores, vcpus), nodeCores);

    private static CpuBulkRequest Ask(string? type = null, int? sockets = null, int? cores = null, double? limit = null, int? units = null,
        CpuBulkMode mode = CpuBulkMode.HotIfPossible) =>
        new() { VmIds = [101], CpuType = type, Sockets = sockets, Cores = cores, CpuLimit = limit, CpuUnits = units, Mode = mode };

    [Test]
    public void Decide_WhenScenarios_ShouldMatchTheRulesAndProxmox() => Scenarios.Run(
        ("modèle refusé", () => Assert.That(CpuBulkRules.Decide(Vm(template: true), Ask(cores: 6)).Item.Outcome, Is.EqualTo(CpuBulkOutcome.Refused))),
        ("verrou de sauvegarde refusé avec sa raison", () =>
        {
            var d = CpuBulkRules.Decide(Vm(lockName: "backup"), Ask(cores: 6));
            Assert.That(d.Item.Outcome, Is.EqualTo(CpuBulkOutcome.Refused));
            Assert.That(d.Form, Is.Empty);
        }),
        ("plus de vCPU que le nœud : refusé", () => Assert.That(CpuBulkRules.Decide(Vm(nodeCores: 4), Ask(cores: 6)).Item.Outcome, Is.EqualTo(CpuBulkOutcome.Refused))),
        ("rien à changer : déjà ainsi", () => Assert.That(CpuBulkRules.Decide(Vm(cores: 6), Ask(cores: 6)).Item.Outcome, Is.EqualTo(CpuBulkOutcome.Unchanged))),
        ("VM arrêtée : au démarrage, cœurs écrits", () =>
        {
            var d = CpuBulkRules.Decide(Vm(status: "stopped"), Ask(cores: 6));
            Assert.That(d.Item.Outcome, Is.EqualTo(CpuBulkOutcome.AtStart));
            Assert.That(d.Form, Is.EquivalentTo(new Dictionary<string, string> { ["cores"] = "6" }));
        }),
        ("sans hot-plug : au redémarrage", () => Assert.That(CpuBulkRules.Decide(Vm(), Ask(cores: 6)).Item.Outcome, Is.EqualTo(CpuBulkOutcome.AtRestart))),
        ("baisse sans hot-plug : au redémarrage, pas refusée", () =>
            Assert.That(CpuBulkRules.Decide(Vm(cores: 8), Ask(cores: 6)).Item.Outcome, Is.EqualTo(CpuBulkOutcome.AtRestart))),
        ("hot-plug, sous le maximum actuel : vcpus à chaud", () =>
        {
            var d = CpuBulkRules.Decide(Vm(hotplug: true, sockets: 2, cores: 4), Ask(sockets: 1, cores: 6));
            Assert.That(d.Item.Outcome, Is.EqualTo(CpuBulkOutcome.Hot));
            Assert.That(d.Form["vcpus"], Is.EqualTo("6"));
        }),
        ("hot-plug, au-delà du maximum actuel : au redémarrage, vcpus posé retiré", () =>
        {
            var d = CpuBulkRules.Decide(Vm(hotplug: true, cores: 4, vcpus: 2), Ask(cores: 6));
            Assert.That(d.Item.Outcome, Is.EqualTo(CpuBulkOutcome.AtRestart));
            Assert.That(d.Form["delete"], Is.EqualTo("vcpus"));
            Assert.That(d.Form.ContainsKey("vcpus"), Is.False);
        }),
        ("limite et poids seuls : à chaud", () =>
        {
            var d = CpuBulkRules.Decide(Vm(), Ask(limit: 4, units: 200));
            Assert.That(d.Item.Outcome, Is.EqualTo(CpuBulkOutcome.Hot));
            Assert.That(d.Form, Is.EquivalentTo(new Dictionary<string, string> { ["cpulimit"] = "4", ["cpuunits"] = "200" }));
        }),
        ("type changé : flags gardés, au redémarrage", () =>
        {
            var d = CpuBulkRules.Decide(Vm(cpu: "x86-64-v2-AES,flags=+aes"), Ask(type: "x86-64-v3"));
            Assert.That(d.Item.Outcome, Is.EqualTo(CpuBulkOutcome.AtRestart));
            Assert.That(d.Form["cpu"], Does.StartWith("x86-64-v3").And.Contain("flags=+aes"));
        }),
        ("redémarrer maintenant : redémarrée, ou via la HA", () =>
        {
            Assert.That(CpuBulkRules.Decide(Vm(), Ask(cores: 6, mode: CpuBulkMode.RestartNow)).Item.Outcome, Is.EqualTo(CpuBulkOutcome.Restarted));
            Assert.That(CpuBulkRules.Decide(Vm(ha: true), Ask(cores: 6, mode: CpuBulkMode.RestartNow)).Reboots, Is.True);
            Assert.That(CpuBulkRules.Decide(Vm(ha: true), Ask(cores: 6, mode: CpuBulkMode.RestartNow)).Item.Outcome, Is.EqualTo(CpuBulkOutcome.ViaHa));
        }),
        ("redémarrer maintenant, limite seule : à chaud sans redémarrage", () =>
            Assert.That(CpuBulkRules.Decide(Vm(), Ask(limit: 2, mode: CpuBulkMode.RestartNow)).Reboots, Is.False)),
        ("config lue : défauts de Proxmox, hot-plug « 1 » sans cpu", () =>
        {
            Assert.That(CpuBulkRules.Shape(new Dictionary<string, string>()), Is.EqualTo(new CpuShape("kvm64", 1, 1)));
            Assert.That(CpuBulkRules.CpuHotplug("1"), Is.False);
            Assert.That(CpuBulkRules.CpuHotplug("network,disk,cpu"), Is.True);
        }),
        ("demande : sans réglage ou hors bornes, refusée", () =>
        {
            Assert.That(ProxmoxValidator.CpuBulk(Ask()), Is.Not.Null);
            Assert.That(ProxmoxValidator.CpuBulk(Ask(sockets: 5)), Is.Not.Null);
            Assert.That(ProxmoxValidator.CpuBulk(Ask(units: 0)), Is.Not.Null);
            Assert.That(ProxmoxValidator.CpuBulk(Ask(cores: 6)), Is.Null);
        }));
}
