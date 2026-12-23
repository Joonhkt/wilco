using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>"Where to receive each alert" grid: choices are reread only for another role, not on every render.</summary>
[TestFixture]
public sealed class NotificationGridRulesTests
{
    [Test]
    public void ParametersSet_WhenRoleUnchanged_ShouldNotReload() =>
        Assert.Multiple(() =>
        {
            Assert.That(NotificationGridRules.NeedsLoad(loaded: false, null, null), Is.True, "première lecture");
            Assert.That(NotificationGridRules.NeedsLoad(loaded: true, null, null), Is.False, "Mon compte : un nouveau rendu de la page ne relit rien");
            Assert.That(NotificationGridRules.NeedsLoad(loaded: true, "AdminInfra", "AdminInfra"), Is.False);
            Assert.That(NotificationGridRules.NeedsLoad(loaded: true, "AdminInfra", "Support"), Is.True, "autre rôle : relu");
            Assert.That(NotificationGridRules.NeedsLoad(loaded: true, null, "Support"), Is.True);
        });
}
