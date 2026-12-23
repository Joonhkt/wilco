using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Texts of the MCP reads of the Clients area: facts, cut lists, never a secret, a token or an invitation.</summary>
[TestFixture]
public sealed class InfraMcpRulesLectClientsTests
{
    private sealed record Sample
    {
        public string Code { get; init; } = "";
        public string InvitationLink { get; init; } = "";
        public string PortalToken { get; init; } = "";
        public string ClientPassword { get; init; } = "";
        public string PortalSecret { get; init; } = "";
        public string RulesJson { get; init; } = "";
        public IReadOnlyList<string> Members { get; init; } = [];
    }

    [Test]
    public void ClientsText_WhenTheAnswerCarriesTokensInvitationsPasswordsOrRulesJson_ShouldNeverShowThem()
    {
        var text = InfraMcpRules.ClientsText(new Sample
        {
            Code = "acme", InvitationLink = "https://portail/invitation/abc123", PortalToken = "tok-777", ClientPassword = "hunter2", PortalSecret = "s3cr3t",
            RulesJson = "{\"vm_id_base\":1000}", Members = ["a@x.example"]
        }, 10);

        Assert.Multiple(() =>
        {
            Assert.That(text, Does.Contain("acme").And.Contain("a@x.example"));
            Assert.That(text, Does.Not.Contain("abc123").And.Not.Contain("tok-777").And.Not.Contain("hunter2").And.Not.Contain("s3cr3t").And.Not.Contain("vm_id_base"));
        });
    }

    [Test]
    public void ClientsText_WhenTheDeploymentSetupCarriesTheRawRules_ShouldShowTheRulesButNotTheJson()
    {
        var setup = new ClientDeploySetupDto
        {
            SemaphoreConfigured = true, RulesJson = "{\"secret_marker\":\"zzz\"}", Rules = new ClientDeployRules { VmIdBase = 4000, VmIdStep = 10, PoolPattern = "{code}" }
        };

        var text = InfraMcpRules.ClientsText(setup, 10);

        Assert.Multiple(() =>
        {
            Assert.That(text, Does.Contain("4000"));
            Assert.That(text, Does.Not.Contain("zzz").And.Not.Contain("secret_marker"));
        });
    }

    [Test]
    public void ClientsText_WhenAListIsEmptyOrOverTheLimit_ShouldSayNoneOrCutAtTheLimit()
    {
        var clients = new[] { new ClientChoiceDto("a", "A", null, true), new ClientChoiceDto("b", "B", null, true), new ClientChoiceDto("c", "C", null, true) };

        var empty = InfraMcpRules.ClientsText(Array.Empty<ClientChoiceDto>(), 10);
        var cut = InfraMcpRules.ClientsText(clients, 2);

        Assert.Multiple(() =>
        {
            Assert.That(empty, Is.EqualTo(Messages.Mcp_List_Empty));
            Assert.That(cut, Does.Contain("Code : a").And.Contain("Code : b").And.Not.Contain("Code : c"));
            Assert.That(cut, Does.Contain(string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Mcp_List_More, 1)));
        });
    }

    [Test]
    public void ClientRunText_WhenTheOutputWritesSecrets_ShouldMaskThemAndKeepTheLastLines()
    {
        var at = new DateTimeOffset(2026, 11, 13, 10, 0, 0, TimeSpan.Zero);
        var detail = new ClientRunDetailDto
        {
            Run = new ClientRunDto { Id = 7, ClientCode = "acme", Label = "Relancer", Values = [new ClientRunValue("pwd", "Mot de passe", "••••••")] },
            Output =
            [
                new SemaphoreOutputLine { Time = at, Output = "premiere ligne" },
                new SemaphoreOutputLine { Time = at, Output = "connexion avec password: hunter2 et token=abcdef123" },
                new SemaphoreOutputLine { Time = at, Output = "GET https://admin:motdepasse@hote/api" },
                new SemaphoreOutputLine { Time = at, Output = "Authorization: Bearer eyJhbGciOi.payload" }
            ]
        };

        var text = InfraMcpRules.ClientRunText(detail, 3);

        Assert.Multiple(() =>
        {
            Assert.That(text, Does.Contain("acme").And.Contain("Relancer").And.Contain("password: ***").And.Contain("token=***").And.Contain("https://admin:***@hote/api"));
            Assert.That(text, Does.Not.Contain("hunter2").And.Not.Contain("abcdef123").And.Not.Contain("motdepasse").And.Not.Contain("eyJhbGciOi"));
            Assert.That(text, Does.Not.Contain("premiere ligne"), "au plus limit lignes, les dernières");
        });
    }

    [Test]
    public void MaskClientOutput_WhenTheLineHoldsNoSecret_ShouldKeepItAsIs()
    {
        Assert.Multiple(() =>
        {
            Assert.That(InfraMcpRules.MaskClientOutput("TASK [restart service] ok=3 changed=1"), Is.EqualTo("TASK [restart service] ok=3 changed=1"));
            Assert.That(InfraMcpRules.MaskClientOutput(null), Is.Empty);
            Assert.That(InfraMcpRules.MaskClientOutput("\"api_key\": \"AAA111\", \"n\": 2"), Does.Not.Contain("AAA111"));
        });
    }

    [Test]
    public void ParseClientValues_WhenAnEntryHasNoName_ShouldSayWhichOneWithoutRepeatingItsText()
    {
        var ok = InfraMcpRules.ParseClientValues(["Query_Id=4012", "mdp=a=b"], out var none);
        InfraMcpRules.ParseClientValues(["query=1", "valeur-secrete-sans-nom"], out var problem);

        Assert.Multiple(() =>
        {
            Assert.That(none, Is.Null);
            Assert.That(ok["query_id"], Is.EqualTo("4012"), "nom sans tenir compte de la casse");
            Assert.That(ok["mdp"], Is.EqualTo("a=b"), "la valeur peut contenir un signe égal");
            Assert.That(problem, Does.Contain("2").And.Not.Contain("valeur-secrete"));
        });
    }

    [Test]
    public void IsHiddenClientField_WhenTheNameSaysASecretATokenOrAnInvitation_ShouldHideIt()
    {
        Assert.Multiple(() =>
        {
            foreach (var name in new[] { "Password", "TokenId", "InvitationUrl", "ApiSecret", "RulesJson", "PrivateKey" })
                Assert.That(InfraMcpRules.IsHiddenClientField(name), Is.True, name);
            foreach (var name in new[] { "Code", "Name", "Pool", "DatacenterName", "Links" })
                Assert.That(InfraMcpRules.IsHiddenClientField(name), Is.False, name);
        });
    }
}
