using Entities.Resources;
using Wilco.Api.Controllers;
using Wilco.Api.Mcp;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     Token refusal of an action reused by an MCP tool: as with the API filter, the controller's one counts too, and
///     "writes only" lets a read through.
/// </summary>
[TestFixture]
public sealed class McpMirrorAttributeTests
{
    [Test]
    public void NotByToken_WhenOnlyTheClassCarriesIt_ShouldRefuseTheTool()
    {
        var mirror = new McpMirrorAttribute(typeof(RightsController), nameof(RightsController.CreateUserAsync));

        Assert.That(mirror.NotByToken, Is.True);
    }

    [Test]
    public void NotByToken_WhenTheClassSaysWritesOnlyAndTheActionReads_ShouldAllowTheTool()
    {
        var mirror = new McpMirrorAttribute(typeof(RightsController), nameof(RightsController.GetGroupsAsync));

        Assert.Multiple(() =>
        {
            Assert.That(mirror.NotByToken, Is.False);
            Assert.That(mirror.TokenRefusal, Is.Null);
        });
    }

    [Test]
    public void NotByToken_WhenTheClassSaysWritesOnlyAndTheActionWrites_ShouldRefuseWithTheClassMessage()
    {
        var rights = new McpMirrorAttribute(typeof(RightsController), nameof(RightsController.DeleteUserAsync));
        var tokens = new McpMirrorAttribute(typeof(ApiTokensController), nameof(ApiTokensController.CreateAsync));

        Assert.Multiple(() =>
        {
            Assert.That(rights.TokenRefusal?.Refusal, Is.EqualTo(Messages.Error_ApiToken_NoAccounts));
            Assert.That(tokens.TokenRefusal?.Refusal, Is.EqualTo(Messages.Error_ApiToken_ViaToken));
        });
    }
}
