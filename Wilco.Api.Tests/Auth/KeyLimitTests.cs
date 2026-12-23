using System.Text.RegularExpressions;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Auth;
using Wilco.Api.Hubs;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Auth;

/// <summary>Limit of an API/MCP key: a single enforcement point, reused by every recomputation after the request.</summary>
[TestFixture]
public sealed partial class KeyLimitTests
{
    private static readonly EffectiveAccessDto _Everything = new()
    {
        PrincipalId = "p", Grants = [new AccessGrant(Capabilities.Infrastructure, ScopeType.All, null, null)]
    };

    private static readonly EffectiveAccessDto _Narrowed = new()
    {
        PrincipalId = "p", Grants = [new AccessGrant(Capabilities.Infrastructure, ScopeType.Pool, "dc1/dev", "dev")]
    };

    private static IAccessResolver Resolver()
    {
        var resolver = Substitute.For<IAccessResolver>();
        resolver.ResolveAsync("p", "p", Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>())
            .Returns(_Everything);
        resolver.ForKeyAsync(_Everything, Arg.Any<KeyLimit>(), Arg.Any<CancellationToken>()).Returns(_Narrowed);
        return resolver;
    }

    [Test]
    public async Task HubGroups_WhenRightsChangeForAKeyConnection_ShouldStayWithinTheKeyGroups()
    {
        var hub = Substitute.For<IHubContext<ProxmoxHub, IProxmoxHubClient>>();
        var groups = Substitute.For<IGroupManager>();
        hub.Groups.Returns(groups);
        await using var services = new ServiceCollection().AddSingleton(Resolver()).BuildServiceProvider();
        using var perimeters = new HubPerimeters(hub, services, NullLogger<HubPerimeters>.Instance);
        perimeters.Track("c1", new AccessInputs("p", "p", [], [], new KeyLimit(null, "dev")), []);

        await perimeters.RefreshAsync();

        await groups.Received(1).AddToGroupAsync("c1", ProxmoxHub.DatacenterSignalGroup("dc1"), Arg.Any<CancellationToken>());
        await groups.DidNotReceive().AddToGroupAsync("c1", ProxmoxHub.InfrastructureGroup, Arg.Any<CancellationToken>());
    }

    [Test]
    public async Task ResolveAsync_WhenTheInputsCarryNoKey_ShouldNeverNarrow()
    {
        var resolver = Resolver();

        var access = await resolver.ResolveAsync(new AccessInputs("p", "p", [], []), CancellationToken.None);

        Assert.That(access, Is.SameAs(_Everything));
        await resolver.DidNotReceive().ForKeyAsync(Arg.Any<EffectiveAccessDto>(), Arg.Any<KeyLimit>(), Arg.Any<CancellationToken>());
    }

    [Test]
    public void Of_WhenTheKeyHasNeitherRightsNorGroups_ShouldBeNoLimit()
    {
        Assert.Multiple(() =>
        {
            Assert.That(KeyLimit.Of(null, null), Is.Null);
            Assert.That(KeyLimit.Of(" ", " , "), Is.Null);
            Assert.That(KeyLimit.Of(null, "web,dev")?.Groups(), Is.EqualTo(new[] { "dev", "web" }));
            Assert.That(KeyLimit.Of(ApiTokenScopes.ReadAll, null)?.Functions(), Is.Not.Null);
        });
    }

    [Test]
    public void Key_WhenTheKeyIsNarrowed_ShouldNameItsGroupsAndWhatIsClosed()
    {
        var text = InfraMcpRules.Key(null, [("dev", "Dev"), ("gone", null)], _Narrowed.Grants);
        var everywhere = InfraMcpRules.Key(ApiTokenScopes.ReadAll, null, _Everything.Grants);
        // get_object_group_holders: who holds each group; a group given to nobody says so.
        var holders = InfraMcpRules.GroupHolders(new Dictionary<string, IReadOnlyList<ObjectHolderDto>>
        {
            ["dev"] = [new ObjectHolderDto { Kind = ObjectHolderKind.Person, Id = "user:1", Name = "Zoé", Role = "Opérateur", ViaGroupId = "dev", ViaGroupName = "Dev" }],
            ["vide"] = []
        }, 10);

        Assert.Multiple(() =>
        {
            Assert.That(holders, Does.Contain("dev").And.Contain("Zoé").And.Contain("Opérateur").And.Contain(Messages.Mcp_List_Empty));
            Assert.That(text, Does.Contain("Dev").And.Contain("gone").And.Contain(Messages.Mcp_Key_Closed));
            Assert.That(text, Does.Contain("- " + FunctionCatalog.Find(Capabilities.Infrastructure)!.Label + " :"), "la fonction de l'écran");
            Assert.That(everywhere, Does.Contain(Messages.Mcp_Key_Everywhere).And.Not.Contain(Messages.Mcp_Key_Closed));
        });
    }

    [GeneratedRegex(@"AccessRules\.(LimitedTo|NarrowedTo)\(|ResolveAsync\(\s*(\w+(\.\w+)*)\.PrincipalId,\s*\2\.DisplayName,\s*\2\.TokenRoles")]
    private static partial Regex KeyLimitBypass();

    /// <summary>
    ///     Guard: a key's limit is applied at a single point, and a recomputation of the rights of a past request
    ///     goes through its inputs (which carry the key), never through the person's four fields alone.
    /// </summary>
    [Test]
    public void KeyLimit_WhenAppliedOutsideForKey_ShouldFail()
    {
        var root = Path.Combine(RepositoryRoot(), "Wilco.Api");
        var allowed = Path.Combine(root, "Auth", "AccessInputs.cs");
        var found = Directory.GetFiles(root, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal) && f != allowed)
            .SelectMany(f => KeyLimitBypass().Matches(File.ReadAllText(f)).Select(m => $"{Path.GetRelativePath(root, f)}: {m.Value}"))
            .ToList();

        Assert.That(found, Is.Empty, "limite d'une clé à appliquer par AccessRules.ForKey (IAccessResolver.ForKeyAsync) ou ResolveAsync(inputs)");
    }
}
