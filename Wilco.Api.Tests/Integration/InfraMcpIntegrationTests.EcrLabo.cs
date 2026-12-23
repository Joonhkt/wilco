using System.Net.Http.Json;
using Entities.Constants;
using Entities.Models;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     MCP tools "Writes: Lab" against the fake Proxmox: Lab administration (settings, access, templates, quotas) acts
///     like the screen, a wrong retyped name is refused before any call, and each refusal (right, unknown environment or request) leaves a
///     "MCP outil" trace. The actions of an environment that start a job are those of the Lab service, covered by its own tests.
/// </summary>
public sealed partial class InfraMcpIntegrationTests
{
    [Test]
    public async Task LaboAdminWrites_WhenAllowedOrNot_ShouldActKeepWhatIsLeftOutAndAudit()
    {
        await using var mcp = await ConnectAsync(_Token);
        await using var reader = await ConnectAsync(_ReaderToken);
        await SeedLaboAsync();

        var settings = await TextAsync(mcp, "save_lab_admin_settings", new() { ["reminderDays"] = 5 });
        var access = await TextAsync(mcp, "add_lab_admin_template_access", new() { ["templateVmId"] = 9002, ["principalType"] = "Everyone" });
        var created = await TextAsync(mcp, "create_lab_admin_model", new() { ["name"] = "Modèle MCP", ["vms"] = new[] { "9002:Serveur" }, ["profiles"] = new[] { Profiles.Developpeur } });
        var model = (await _Client.GetDataAsync<IReadOnlyList<LaboModelDto>>("/api/labo/admin/models")).Single(m => m.Name == "Modèle MCP");
        var updated = await TextAsync(mcp, "update_lab_admin_model", new() { ["id"] = model.Id, ["description"] = "changé" });
        var unknownRole = await mcp.CallToolAsync("update_lab_admin_model", new Dictionary<string, object?> { ["id"] = model.Id, ["profiles"] = new[] { "role-inconnu" } });
        var quota = await TextAsync(mcp, "save_lab_admin_quotas", new() { ["profile"] = Profiles.Developpeur, ["maxDays"] = 12 });
        var refused = await reader.CallToolAsync("save_lab_admin_settings", new Dictionary<string, object?> { ["reminderDays"] = 9 });

        var after = await _Client.GetDataAsync<LaboSettingsDto>("/api/labo/admin/settings");
        var models = await _Client.GetDataAsync<IReadOnlyList<LaboModelDto>>("/api/labo/admin/models");
        var quotas = await _Client.GetDataAsync<IReadOnlyList<LaboQuotaDto>>("/api/labo/admin/quotas");
        var audit = await AuditAsync();
        Assert.Multiple(() =>
        {
            Assert.That(settings, Does.Contain("Réglages du labo : fait."));
            Assert.That((after.ReminderDays, after.Pool, after.DatacenterId), Is.EqualTo((5, "labo-mcp", _Test.Id)), "rappel changé, pool et datacenter gardés");
            Assert.That(access, Does.Contain("9002 : fait."));
            Assert.That(created, Does.Contain("Modèle d'environnement Modèle MCP : fait."));
            Assert.That(updated, Does.Contain(": fait."));
            Assert.That(models.Single(m => m.Id == model.Id), Has.Property(nameof(LaboModelDto.Description)).EqualTo("changé").And.Property(nameof(LaboModelDto.Name)).EqualTo("Modèle MCP"));
            Assert.That(Text(unknownRole), Does.Contain("role-inconnu"), "rôle inconnu refusé comme par l'API");
            Assert.That(quota, Does.Contain(": fait."));
            Assert.That(quotas.Single(q => q.Profile == Profiles.Developpeur), Has.Property(nameof(LaboQuotaDto.MaxDays)).EqualTo(12));
            Assert.That(refused.IsError, Is.True);
            Assert.That(audit.Any(a => a.Action is AuditActions.AccessDenied or AuditActions.ParameterRefused && a.EntityId == "MCP save_lab_admin_settings"), Is.True);
        });
    }

    [Test]
    public async Task LaboAdminDestructive_WhenConfirmNameIsWrongOrMissing_ShouldRefuseBeforeAnyCall()
    {
        await using var mcp = await ConnectAsync(_Token);
        await SeedLaboAsync();
        await _Client.PostAsJsonAsync("/api/labo/admin/templates", new LaboTemplateRequest { VmId = 9003 }, ApiFactory.Json);
        await _Client.PostAsJsonAsync("/api/labo/admin/template-access", new LaboTemplateAccessRequest { TemplateVmId = 9003, PrincipalType = LaboPrincipalType.Everyone }, ApiFactory.Json);
        var template = (await _Client.GetDataAsync<IReadOnlyList<LaboTemplateDto>>("/api/labo/admin/templates")).Single(t => t.VmId == 9003);
        var line = (await _Client.GetDataAsync<LaboTemplateAccessPageDto>("/api/labo/admin/template-access")).Lines.Single(l => l.TemplateVmId == 9003);
        var model = await _Client.PostDataAsync<LaboModelDto>("/api/labo/admin/models", new LaboModelRequest { Name = "À supprimer MCP", Vms = [new LaboModelVm { TemplateVmId = 9002, Role = "x" }] });

        var wrong = new[]
        {
            await mcp.CallToolAsync("remove_lab_admin_template_access", new Dictionary<string, object?> { ["id"] = line.Id, ["confirmName"] = "autre" }),
            await mcp.CallToolAsync("remove_lab_admin_template", new Dictionary<string, object?> { ["id"] = template.Id, ["confirmName"] = "autre" }),
            await mcp.CallToolAsync("delete_lab_admin_model", new Dictionary<string, object?> { ["id"] = model.Id, ["confirmName"] = "autre" }),
            await mcp.CallToolAsync("delete_lab_admin_model", new Dictionary<string, object?> { ["id"] = model.Id })
        };
        var keptModels = await _Client.GetDataAsync<IReadOnlyList<LaboModelDto>>("/api/labo/admin/models");
        var keptLines = (await _Client.GetDataAsync<LaboTemplateAccessPageDto>("/api/labo/admin/template-access")).Lines;
        var done = new[]
        {
            await TextAsync(mcp, "remove_lab_admin_template_access", new() { ["id"] = line.Id, ["confirmName"] = template.Name }),
            await TextAsync(mcp, "remove_lab_admin_template", new() { ["id"] = template.Id, ["confirmName"] = template.Name }),
            await TextAsync(mcp, "delete_lab_admin_model", new() { ["id"] = model.Id, ["confirmName"] = model.Name })
        };

        Assert.Multiple(() =>
        {
            Assert.That(wrong.Take(3).Select(Text), Has.All.Contain("Non confirmé"));
            Assert.That(wrong[3].IsError, Is.True);
            Assert.That(keptModels.Any(m => m.Id == model.Id) && keptLines.Any(l => l.Id == line.Id), Is.True, "rien n'est supprimé sans le bon nom");
            Assert.That(done, Has.All.Contain(": fait."));
        });
    }

    [Test]
    public async Task LaboEnvironmentAndExtensionWrites_WhenUnknownOrNotAllowed_ShouldRefuseAndAudit()
    {
        await using var mcp = await ConnectAsync(_Token);
        await using var reader = await ConnectAsync(_ReaderToken);
        await using var lab = await ConnectAsync(_LaboToken);

        var unknown = await mcp.CallToolAsync("set_lab_note", new Dictionary<string, object?> { ["environment"] = "inconnu", ["note"] = "x" });
        var reset = await mcp.CallToolAsync("reset_lab", new Dictionary<string, object?> { ["environment"] = "inconnu", ["confirmName"] = "x" });
        var wrongSnapshot = await mcp.CallToolAsync("restore_lab_snapshot", new Dictionary<string, object?> { ["environment"] = "inconnu", ["name"] = "avant", ["confirmName"] = "apres" });
        var noName = await mcp.CallToolAsync("delete_lab_snapshot", new Dictionary<string, object?> { ["environment"] = "inconnu", ["name"] = "avant" });
        var grant = await mcp.CallToolAsync("grant_lab_extension", new Dictionary<string, object?> { ["id"] = 987654 });
        var noRole = await reader.CallToolAsync("reset_lab", new Dictionary<string, object?> { ["environment"] = "inconnu", ["confirmName"] = "x" });
        var labTools = (await lab.ListToolsAsync()).Select(t => t.Name).ToList();

        var audit = await AuditAsync();
        Assert.Multiple(() =>
        {
            Assert.That(new[] { unknown, reset, grant, noRole }.Select(r => r.IsError), Has.All.True);
            Assert.That(Text(wrongSnapshot), Does.Contain("Non confirmé"), "nom du snapshot faux : refusé avant tout appel");
            Assert.That(noName.IsError, Is.True);
            foreach (var tool in new[] { "set_lab_note", "reset_lab", "grant_lab_extension", "restore_lab_snapshot" })
                Assert.That(audit.Any(a => a.Action is AuditActions.AccessDenied or AuditActions.ParameterRefused && a.EntityId == $"MCP {tool}"), Is.True, $"refus de {tool} tracé");
            Assert.That(labTools, Does.Contain("reset_lab").And.Contain("set_lab_options").And.Not.Contain("save_lab_admin_settings").And.Not.Contain("grant_lab_extension"),
                "le rôle du labo voit les gestes d'un environnement, pas l'administration");
        });
    }

    /// <summary>Lab configured on the test datacenter with the templates of the fake cluster, like the administration screen.</summary>
    private async Task SeedLaboAsync()
    {
        using var settings = await _Client.PutAsJsonAsync("/api/labo/admin/settings", new LaboSettingsDto { DatacenterId = _Test.Id, Pool = "labo-mcp" }, ApiFactory.Json);
        using var template = await _Client.PostAsJsonAsync("/api/labo/admin/templates", new LaboTemplateRequest { VmId = 9002 }, ApiFactory.Json);
        Assert.That(settings.IsSuccessStatusCode, Is.True, "labo réglé");
    }
}
