using System.Text.RegularExpressions;

namespace Wilco.Api.Tests.Services;

/// <summary>Guards for defects of the infrastructure forms that can be read in the markup and the style sheets.</summary>
[TestFixture]
public sealed partial class InfrastructureFormsMarkupTests
{
    /// <summary>Security: ISOs without a datacenter seen in full, nothing read (no error, no spinner); mandate without a requested code, title
    /// without "code".</summary>
    [Test]
    public void IsoPageAndMandate_WhenNoWholeDatacenterOrNoCode_ShouldNotLoadNorTitleACode()
    {
        var iso = Read("Wilco.Web", "Pages", "Isos", "IsoPage.razor");
        var mandate = Read("Wilco.Web", "Pages", "Account", "ApiTokenMandateDialog.razor");
        Assert.Multiple(() =>
        {
            Assert.That(iso, Does.Contain("if (string.IsNullOrEmpty(Dc) || !_Access.ReadsWholeDatacenter(Dc))"), "ISO lues seulement sur un datacenter entier");
            Assert.That(mandate, Does.Contain("_Challenge?.Challenge is { Required: true } ? T(\"Confirmer avec votre code\") : T(\"Confirmer le mandat\")"));
        });
    }

    [Test]
    public void FirewallPortAndIsoName_WhenTyped_ShouldBeCheckedWhileTyping()
    {
        // Validation as you type: port 99999 and name "a b" refused as you type, not at click time or when leaving the field.
        var rule = Read("Wilco.Web", "Pages", "Vms", "GuestFirewallRuleDialog.razor");
        var iso = Read("Wilco.Web", "Pages", "Isos", "IsoPage.razor");
        var port = PortInput().Match(rule).Value;
        var name = IsoNameInput().Match(iso).Value;
        Assert.Multiple(() =>
        {
            Assert.That(port, Does.Contain("@bind:event=\"oninput\"").And.Contain("is-invalid"), "port lu à la frappe, rouge");
            Assert.That(rule, Does.Contain("FirewallValidator.Ports(_Dport, _Proto)").And.Contain("PortError is not null"), "message du validateur, Ajouter grisé");
            Assert.That(name, Does.Contain("@bind:event=\"oninput\""), "nom d'ISO lu à la frappe");
        });
    }

    [Test]
    public void InfrastructureButtons_WhenMeasured_ShouldAllTakeTheButtonHeight()
    {
        // Button height: Test the connection 44 px, Check rights 36 px, New datacenter 46 px → one height, --btn-h.
        var page = Read("Wilco.Web", "Pages", "Infrastructure", "Infrastructure.razor.css");
        var card = Read("Wilco.Web", "Pages", "Infrastructure", "EndpointCard.razor.css");
        var common = Read("Wilco.Web", "wwwroot", "css", "proxmox.css");
        Assert.Multiple(() =>
        {
            Assert.That(Block(page, ".infra-new {"), Does.Contain("height: var(--btn-h)"));
            Assert.That(Block(card, ".infra-card-test {"), Does.Contain("height: var(--btn-h)"));
            Assert.That(Block(common, ".infra-card-rights {"), Does.Contain("height: var(--btn-h)"));
        });
    }

    [Test]
    public void CloneGrid_WhenAHintSitsUnderStorage_ShouldKeepTheNodeListUnderItsLabel()
    {
        Assert.That(Block(Read("Wilco.Web", "Pages", "Vms", "GuestCloneDialog.razor.css"), ".clone-grid {"), Does.Contain("align-items: start"));
    }

    [Test]
    public void FirewallWords_WhenShown_ShouldSayAcceptEverywhere()
    {
        // A single word for ACCEPT: "accept" (rule, options, policy), never "allow".
        var options = Read("Wilco.Web", "Pages", "Vms", "GuestFirewallOptionsDialog.razor");
        var tab = Read("Wilco.Web", "Pages", "Vms", "GuestFirewallTab.razor");
        Assert.Multiple(() =>
        {
            Assert.That(options, Does.Contain("new(\"ACCEPT\", T(\"accepter\"))").And.Not.Contain("T(\"permettre\")"));
            Assert.That(tab, Does.Not.Contain("T(\"permise\")"));
        });
    }

    [GeneratedRegex(@"<input(?:(?!/>).)*@bind=""_Dport""(?:(?!/>).)*/>")]
    private static partial Regex PortInput();

    [GeneratedRegex(@"<input id=""iso-new""(?:(?!/>).)*/>")]
    private static partial Regex IsoNameInput();

    private static string Block(string css, string selector)
    {
        var start = css.IndexOf(selector, StringComparison.Ordinal);
        Assert.That(start, Is.GreaterThanOrEqualTo(0), selector + " absent");
        return css[start..css.IndexOf('}', start)];
    }

    private static string Read(params string[] parts)
    {
        for (var dir = new DirectoryInfo(TestContext.CurrentContext.TestDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "Wilco.slnx")))
                return File.ReadAllText(Path.Combine([dir.FullName, .. parts]));
        Assert.Fail("racine du dépôt introuvable");
        return "";
    }
}
