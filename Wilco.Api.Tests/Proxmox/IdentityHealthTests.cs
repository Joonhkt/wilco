using System.Text.Json;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Tests.Proxmox;

/// <summary>Health and Proxmox identities: users of the "wilco" realm have neither password nor 2FA, they are never flagged.</summary>
[TestFixture]
public sealed class IdentityHealthTests
{
    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();

    [Test]
    public void UsersWithoutTwoFactor_WhenUsersBelongToRealmWilco_ShouldIgnoreThem()
    {
        var users = Json("""[{"userid":"root@pam","enable":1},{"userid":"jules@example.net@wilco","enable":1},{"userid":"wilco-systeme@wilco","enable":1}]""");
        var domains = Json("""[{"realm":"pam","type":"pam"},{"realm":"wilco","type":"openid"}]""");

        var missing = HostRules.UsersWithoutTwoFactor(users, Json("[]"), domains, null, DateTimeOffset.UnixEpoch);

        Assert.That(missing, Is.EqualTo(new[] { "root@pam" }));
    }

    [Test]
    public void UsersWithoutTwoFactor_WhenRealmWilcoIsNotListedAsOpenId_ShouldStillIgnoreIt()
    {
        var users = Json("""[{"userid":"jules@example.net@wilco","enable":1},{"userid":"admin@pve","enable":1}]""");
        var domains = Json("""[{"realm":"pve","type":"pve"}]""");

        Assert.That(HostRules.UsersWithoutTwoFactor(users, Json("[]"), domains, null, DateTimeOffset.UnixEpoch), Is.EqualTo(new[] { "admin@pve" }));
    }
}
