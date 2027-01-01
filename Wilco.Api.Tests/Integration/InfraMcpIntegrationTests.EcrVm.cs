using Entities.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Data;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     MCP write tools on a VM and for moves. On a test datacenter the tool acts and the audit keeps the action number;
///     in production it does nothing and returns the arming link (its own action); without the right it is refused and the refusal audited; a
///     destructive action without the retyped name is refused before any call (neither service nor arming request).
/// </summary>
public sealed partial class InfraMcpIntegrationTests
{
    [Test]
    public async Task GuestsWrites_WhenTestDatacenterProductionOrNoRight_ShouldActAskTheLinkOrRefuseAndAudit()
    {
        await using var mcp = await ConnectAsync(_Token);
        await using var reader = await ConnectAsync(_ReaderToken);
        // Note, tags, autostart and firewall change neither the state nor the lock of the VM: it is not taken from the tests that need it.
        var vm = (await GuestsAsync(null))[^2];

        var notes = await TextAsync(mcp, "set_guest_notes", Vm(_Test, vm.VmId, ("notes", "Note écrite par MCP")));
        var tags = await TextAsync(mcp, "set_guest_tags", Vm(_Test, vm.VmId, ("tags", new[] { "mcp" })));
        var onboot = await TextAsync(mcp, "set_guest_onboot", Vm(_Test, vm.VmId, ("enabled", true)));
        var firewall = await TextAsync(mcp, "set_guest_firewall", Vm(_Test, vm.VmId, ("enabled", false)));
        var asked = await TextAsync(mcp, "set_guest_notes", Vm(_Production, vm.VmId, ("notes", "prod")));
        var request = await PendingAsync(_Production.Id);
        var askedHa = await TextAsync(mcp, "set_guest_ha", Vm(_Production, vm.VmId));
        var refused = await reader.CallToolAsync("set_guest_notes", Vm(_Test, vm.VmId, ("notes", "lecteur")));

        var audit = await AuditAsync();
        var vmId = vm.VmId.ToString(System.Globalization.CultureInfo.InvariantCulture);
        Assert.Multiple(() =>
        {
            Assert.That(notes, Does.StartWith("Note de").And.Contain("lancé"));
            Assert.That(tags, Does.StartWith("Tags de"));
            Assert.That(onboot, Does.StartWith("Démarrage auto de"));
            Assert.That(firewall, Does.StartWith("Pare-feu de"));
            Assert.That(audit.Any(a => a.DatacenterId == _Test.Id && a.Action == AuditActions.GuestNotes && a.EntityId == vmId
                                       && a.OperationNumber!.StartsWith("1158", StringComparison.Ordinal)), Is.True, "audit sous le n° de l'écran (note : 1158)");
            Assert.That(audit.Any(a => a.DatacenterId == _Test.Id && a.Action == AuditActions.GuestTags && a.EntityId == vmId), Is.True);
            Assert.That(asked, Does.StartWith("Rien n'est fait").And.Contain($"/arming/{_Production.Id}/{request.Id}").And.Contain("Modifier la note de"));
            Assert.That(request.Gestures, Is.EqualTo(global::Entities.Services.TokenArmingRules.Notes), "son propre geste, pas « ressources »");
            Assert.That(askedHa, Does.StartWith("Rien n'est fait"));
            Assert.That(refused.IsError, Is.True);
            Assert.That(Text(refused), Does.Contain("Droit manquant"));
            Assert.That(audit.Any(a => a.Action is AuditActions.AccessDenied or AuditActions.ParameterRefused && a.EntityId == "MCP set_guest_notes"), Is.True, "refus audité");
        });
    }

    [Test]
    public async Task GuestsDestructive_WhenConfirmNameIsWrongOrMissing_ShouldRefuseBeforeAnyCall()
    {
        await using var mcp = await ConnectAsync(_Token);
        // Refused before any call: the VM is not touched, it is not taken from the other tests.
        var vm = (await GuestsAsync(null))[^1];
        var before = await ArmingRequestsAsync(_Production.Id);

        var disk = await mcp.CallToolAsync("remove_guest_disk", Vm(_Production, vm.VmId, ("disk", "scsi0"), ("confirmName", "scsi1")));
        var diskMissing = await mcp.CallToolAsync("remove_guest_disk", Vm(_Production, vm.VmId, ("disk", "scsi0")));
        var nic = await mcp.CallToolAsync("remove_guest_network", Vm(_Production, vm.VmId, ("nic", "net0"), ("confirmName", "net1")));
        var rule = await mcp.CallToolAsync("delete_guest_firewall_rule", Vm(_Production, vm.VmId, ("pos", 0), ("digest", "d"), ("confirmName", "pas-elle")));
        var ha = await mcp.CallToolAsync("remove_guest_ha", Vm(_Production, vm.VmId, ("confirmName", "pas-elle")));
        var haMissing = await mcp.CallToolAsync("remove_guest_ha", Vm(_Production, vm.VmId));

        var after = await ArmingRequestsAsync(_Production.Id);
        var audit = await AuditAsync();
        Assert.Multiple(() =>
        {
            foreach (var result in new[] { disk, diskMissing, nic, rule, ha, haMissing })
                Assert.That(result.IsError, Is.True, Text(result));
            Assert.That(Text(disk), Does.Contain("Non confirmé").And.Contain("scsi0"));
            Assert.That(Text(nic), Does.Contain("Non confirmé").And.Contain("net0"));
            Assert.That(Text(rule), Does.Contain("Non confirmé"));
            Assert.That(Text(ha), Does.Contain("Non confirmé"));
            Assert.That(Text(diskMissing), Does.Contain("confirmName"), "paramètre exigé nommé");
            Assert.That(after, Is.EqualTo(before), "aucune demande d'armement pour un geste non confirmé");
            Assert.That(audit.Any(a => a.Action is AuditActions.RemoveDisk or AuditActions.NetworkRemove or AuditActions.HaRemove
                                       && a.EntityId == vm.VmId.ToString(System.Globalization.CultureInfo.InvariantCulture)), Is.False, "rien n'est lancé");
        });
    }

    [Test]
    public async Task RelocationsWrites_WhenTestDatacenterProductionOrNoRight_ShouldActAskTheLinkOrRefuseAndAudit()
    {
        await using var mcp = await ConnectAsync(_Token);
        await using var reader = await ConnectAsync(_ReaderToken);
        // "Keep" does not touch the VM, "Roll back" stops at the arming link: VMs of the fake cluster without taking them from the other tests.
        var all = await GuestsAsync(null);
        var (original, copy) = (all[^1], all[^2]);
        var id = await KeptRelocationAsync(original, copy.VmId);

        var kept = await TextAsync(mcp, "keep_relocation", new Dictionary<string, object?> { ["relocationId"] = id });
        var asked = await TextAsync(mcp, "return_relocation", new Dictionary<string, object?> { ["relocationId"] = id });
        var request = await PendingAsync(_Production.Id);
        var refused = await reader.CallToolAsync("keep_relocation", new Dictionary<string, object?> { ["relocationId"] = id });
        var unknown = await mcp.CallToolAsync("keep_relocation", new Dictionary<string, object?> { ["relocationId"] = id + 1000 });

        var audit = await AuditAsync();
        Assert.Multiple(() =>
        {
            Assert.That(kept, Does.StartWith($"{original.Name} ({original.VmId})").And.Contain("gardée arrêtée"));
            Assert.That(audit.Any(a => a.DatacenterId == _Test.Id && a.Action == AuditActions.Relocate
                                       && a.EntityId == original.VmId.ToString(System.Globalization.CultureInfo.InvariantCulture)), Is.True, "« Garder » audité comme l'écran");
            Assert.That(asked, Does.StartWith("Rien n'est fait").And.Contain($"/arming/{_Production.Id}/{request.Id}"), "la copie s'arrête en production");
            Assert.That(request.Gestures, Is.EqualTo("stop"));
            Assert.That(refused.IsError, Is.True);
            Assert.That(unknown.IsError, Is.True);
            Assert.That(Text(unknown), Does.Contain("get_relocation_kept"));
        });
    }

    [Test]
    public async Task RelocationsDestructive_WhenConfirmNameIsWrongOrMissing_ShouldRefuseBeforeAnyCall()
    {
        await using var mcp = await ConnectAsync(_Token);
        var original = (await GuestsAsync(null))[^1];
        var id = await KeptRelocationAsync(original, original.VmId, keptOnProduction: true);
        var before = await ArmingRequestsAsync(_Production.Id);

        var wrong = await mcp.CallToolAsync("delete_relocation_kept", new Dictionary<string, object?> { ["relocationId"] = id, ["confirmName"] = "pas-elle" });
        var missing = await mcp.CallToolAsync("delete_relocation_kept", new Dictionary<string, object?> { ["relocationId"] = id });

        await using var db = await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync();
        var row = await db.Relocations.AsNoTracking().SingleAsync(r => r.Id == id);
        var after = await ArmingRequestsAsync(_Production.Id);
        Assert.Multiple(() =>
        {
            Assert.That(wrong.IsError, Is.True);
            Assert.That(Text(wrong), Does.Contain("Non confirmé"));
            Assert.That(missing.IsError, Is.True);
            Assert.That(Text(missing), Does.Contain("confirmName"));
            Assert.That(row.State, Is.EqualTo(RelocationState.Done), "l'originale reste gardée");
            Assert.That(after, Is.EqualTo(before), "aucune demande d'armement");
        });
    }

    /// <summary>Finished move whose original is kept stopped (at the source, test; or at the destination, production).</summary>
    private async Task<long> KeptRelocationAsync(GuestSummary original, int arrivalVmId, bool keptOnProduction = false)
    {
        await using var db = await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync();
        var row = new RelocationRow
        {
            UserId = "dev-user", SourceId = keptOnProduction ? _Production.Id : _Test.Id, SourceName = keptOnProduction ? _Production.Name : _Test.Name,
            VmId = original.VmId, TargetVmId = arrivalVmId, Name = original.Name, Type = GuestType.Qemu,
            DestinationId = keptOnProduction ? _Test.Id : _Production.Id, DestinationName = keptOnProduction ? _Test.Name : _Production.Name,
            State = RelocationState.Done, StartedAt = DateTimeOffset.UtcNow.AddDays(-1), FinishedAt = DateTimeOffset.UtcNow.AddHours(-1), KeptOnSource = true
        };
        db.Relocations.Add(row);
        await db.SaveChangesAsync();
        return row.Id;
    }

    private async Task<int> ArmingRequestsAsync(string datacenterId)
    {
        await using var db = await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync();
        return await db.TokenArmingRequests.AsNoTracking().CountAsync(r => r.DatacenterId == datacenterId);
    }
}
