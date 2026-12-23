using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Wilco.Api.Auth;
using Wilco.Api.Mcp;

namespace Wilco.Api.Tests.Entities;

/// <summary>Rights of an API token: normalization, domains, intersection with the person, complete catalog table.</summary>
[TestFixture]
public sealed class ApiTokenScopesTests
{
    [Test]
    public void Normalize_WhenWriteIsGiven_ShouldKeepOnlyTheWriteThatOpensTheRead() =>
        Assert.Multiple(() =>
        {
            Assert.That(ApiTokenScopes.Normalize(["vms:r", "vms:w", "tool.ha:w"]), Is.EqualTo("tool.ha:w,vms:w"));
            Assert.That(ApiTokenScopes.Allows(["vms:w"], "vms", ApiTokenLevel.Read), Is.True);
        });

    [Test]
    public void Normalize_WhenGrantIsUnknownOrEmpty_ShouldReturnNull() =>
        Assert.Multiple(() =>
        {
            Assert.That(ApiTokenScopes.Normalize(["vms:x"]), Is.Null);
            Assert.That(ApiTokenScopes.Normalize(["tool.inconnu:w"]), Is.Null);
            Assert.That(ApiTokenScopes.Normalize([]), Is.Null);
        });

    [Test]
    public void Normalize_WhenWriteAllIsGiven_ShouldAbsorbTheRest() =>
        Assert.That(ApiTokenScopes.Normalize(["vms:r", ApiTokenScopes.WriteAll]), Is.EqualTo(ApiTokenScopes.WriteAll));

    [Test]
    public void Allows_WhenTokenIsFromBefore_ShouldAllowEverything() =>
        Assert.That(ApiTokenScopes.Allows(null, "rights", ApiTokenLevel.Write), Is.True);

    [Test]
    public void Allows_WhenReadAll_ShouldReadEverythingAndWriteNothing() =>
        Assert.Multiple(() =>
        {
            string[] grants = [ApiTokenScopes.ReadAll];
            Assert.That(ApiTokenScopes.Domains.Where(d => !ApiTokenScopes.IsExplicit(d)).All(d => ApiTokenScopes.Allows(grants, d, ApiTokenLevel.Read)), Is.True);
            Assert.That(ApiTokenScopes.Domains.Any(d => ApiTokenScopes.Allows(grants, d, ApiTokenLevel.Write)), Is.False);
            Assert.That(ApiTokenScopes.Allows(grants, ApiTokenScopes.Tools, ApiTokenLevel.Read, ToolIds.Ha), Is.False, "aperçu d'un outil");
            Assert.That(ApiTokenScopes.Allows(grants, ApiTokenScopes.Self, ApiTokenLevel.Write), Is.False);
        });

    [Test]
    public void Allows_WhenOneToolIsGiven_ShouldOpenOnlyThatTool() =>
        Assert.Multiple(() =>
        {
            string[] grants = ["tool.ha:w"];
            Assert.That(ApiTokenScopes.Allows(grants, ApiTokenScopes.Tools, ApiTokenLevel.Write, ToolIds.Ha), Is.True);
            Assert.That(ApiTokenScopes.Allows(grants, ApiTokenScopes.Tools, ApiTokenLevel.Write, ToolIds.Evacuate), Is.False);
            Assert.That(ApiTokenScopes.Allows(grants, "vms", ApiTokenLevel.Write), Is.False);
        });

    [TestCase("CloudInitController", "vms", TestName = "DomainOfController_WhenCloudInit_ShouldBeVmsSinceItSetsTheVmPasswordAndKeys")]
    [TestCase("AiCommandController", "commands", TestName = "DomainOfController_WhenAiCommand_ShouldBeCommandsSinceItRunsACommandInAVm")]
    [TestCase("HelperScriptController", "nodes", TestName = "DomainOfController_WhenHelperScript_ShouldBeNodesSinceItRunsARootScriptOnANode")]
    public void DomainOfController_WhenTheControllerRunsAsRoot_ShouldBeInTheDomainOfItsTarget(string controller, string domain) =>
        Assert.That(ApiTokenScopes.DomainOfController(controller), Is.EqualTo(domain));

    [TestCase("LogsController", "nodes", TestName = "DomainOfController_WhenLogs_ShouldBeNodesSinceItReadsTheLogsOfNodesAndVms")]
    [TestCase("LogAlertsController", "settings", TestName = "DomainOfController_WhenLogAlerts_ShouldBeSettingsLikeTheNotificationRules")]
    public void DomainOfController_WhenTheControllerIsTheLogsPage_ShouldBeInTheDomainOfItsRights(string controller, string domain) =>
        Assert.That(ApiTokenScopes.DomainOfController(controller), Is.EqualTo(domain));

    [Test]
    public void AllowsAction_WhenTokenLacksTheLogsDomains_ShouldRefuseTheLogsPage() =>
        Assert.Multiple(() =>
        {
            var read = typeof(Wilco.Api.Controllers.LogsController).GetMethod(nameof(Wilco.Api.Controllers.LogsController.ReadAsync))!;
            var create = typeof(Wilco.Api.Controllers.LogAlertsController).GetMethod(nameof(Wilco.Api.Controllers.LogAlertsController.CreateAsync))!;
            Assert.That(ApiTokenScopeMap.AllowsAction(["vms:w", "tasks:r"], typeof(Wilco.Api.Controllers.LogsController), read, null), Is.False, "lecture : ni nodes ni *:r");
            Assert.That(ApiTokenScopeMap.AllowsAction(["nodes:r"], typeof(Wilco.Api.Controllers.LogsController), read, null), Is.True);
            Assert.That(ApiTokenScopeMap.AllowsAction([ApiTokenScopes.ReadAll], typeof(Wilco.Api.Controllers.LogAlertsController), create, null), Is.False, "création d'alerte : écriture");
            Assert.That(ApiTokenScopeMap.AllowsAction(["nodes:w"], typeof(Wilco.Api.Controllers.LogAlertsController), create, null), Is.False, "pas le domaine settings");
            Assert.That(ApiTokenScopeMap.AllowsAction(["settings:w"], typeof(Wilco.Api.Controllers.LogAlertsController), create, null), Is.True);
        });

    [Test]
    public void Controllers_WhenListed_ShouldAllBelongToADomain()
    {
        var missing = ApiTokenScopeMap.Controllers.Where(c => ApiTokenScopes.DomainOfController(c.Name) is null).Select(c => c.Name).ToList();
        Assert.That(missing, Is.Empty, "contrôleur sans domaine : l'ajouter à ApiTokenScopes");
    }

    [Test]
    public void Catalog_WhenMapped_ShouldAttachEveryFunctionToADomain()
    {
        var mapped = ApiTokenScopeMap.Table.Where(p => ApiTokenScopes.Domains.Contains(p.Key.Domain)).SelectMany(p => p.Value).ToHashSet();
        var missing = FunctionCatalog.All.Select(f => f.Id).Where(f => !mapped.Contains(f)).ToList();
        Assert.That(missing, Is.Empty, "fonction du catalogue sans domaine");
    }

    [Test]
    public void AllowedFunctions_WhenReadAll_ShouldHoldNoWritingFunction()
    {
        var allowed = ApiTokenScopeMap.AllowedFunctions([ApiTokenScopes.ReadAll])!;
        var writing = FunctionCatalog.All.Where(f => f.Writes).Select(f => f.Id).Where(allowed.Contains).ToList();
        Assert.Multiple(() =>
        {
            Assert.That(writing, Is.Empty);
            Assert.That(allowed, Does.Contain(Capabilities.Infrastructure));
            Assert.That(ApiTokenScopeMap.AllowedFunctions(null), Is.Null, "jeton d'avant : toutes");
        });
    }

    [Test]
    public void LimitedTo_WhenPersonAndTokenDiffer_ShouldKeepOnlyTheirIntersection()
    {
        var person = new EffectiveAccessDto
        {
            PrincipalId = "p",
            Grants = [new AccessGrant(Capabilities.Infrastructure, ScopeType.All, null, null), new AccessGrant(Capabilities.VmPower, ScopeType.All, null, null)]
        };
        var limited = AccessRules.LimitedTo(person, ApiTokenScopeMap.AllowedFunctions([ApiTokenScopes.ReadAll, "clients:r"])!);
        Assert.That(limited.Grants.Select(g => g.Capability), Is.EquivalentTo(new[] { Capabilities.Infrastructure }),
            "VmPower : la personne l'a, pas le jeton ; clients : le jeton l'a, pas la personne");
    }

    [Test]
    public void Beyond_WhenPersonLacksTheFunctions_ShouldListTheGrant()
    {
        HashSet<string> person = [Capabilities.Infrastructure];
        var beyond = ApiTokenScopes.Beyond(["vms:r", "vms:w", "clients:r"], person, ApiTokenScopeMap.Table);
        Assert.Multiple(() =>
        {
            Assert.That(beyond, Is.EquivalentTo(new[] { "vms:w", "clients:r" }));
            Assert.That(ApiTokenScopes.Beyond([ApiTokenScopes.WriteAll], person, ApiTokenScopeMap.Table), Is.Empty, "écriture de tout : ce que la personne peut");
            Assert.That(ApiTokenScopes.Available(person, ApiTokenScopeMap.Table), Does.Contain("vms:r").And.Not.Contain("vms:w"));
        });
    }

    [Test]
    public void Visible_WhenTokenReadsOnly_ShouldHideWritingTools() =>
        Assert.Multiple(() =>
        {
            string[] roles = [.. FunctionCatalog.All.Select(f => f.Role), UserRoles.DevOps];
            Assert.That(McpToolVisibility.Visible("start_guest", roles, [ApiTokenScopes.ReadAll]), Is.False);
            Assert.That(McpToolVisibility.Visible("start_guest", roles, ["vms:w"]), Is.EqualTo(McpToolVisibility.Visible("start_guest", roles)));
        });

    [Test]
    public void OpensCommands_WhenTokenLacksCommandsGrant_ShouldRefuseGuestLogs() =>
        Assert.Multiple(() =>
        {
            Assert.That(ApiTokenScopes.OpensCommands(false, null), Is.True);
            Assert.That(ApiTokenScopes.OpensCommands(true, [ApiTokenScopes.WriteAll]), Is.False);
            Assert.That(ApiTokenScopes.OpensCommands(true, null), Is.False);
            Assert.That(ApiTokenScopes.OpensCommands(true, ["nodes:w", ApiTokenScopes.CommandsGrant]), Is.True);
        });
}
