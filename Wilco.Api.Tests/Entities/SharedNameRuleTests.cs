using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Validation;
using Wilco.Connecteur.Zone.Passkeys;

namespace Wilco.Api.Tests.Entities;

/// <summary>Shared rule "typed name without control character or writing direction change" and the families of names that follow it.</summary>
[TestFixture]
public sealed class SharedNameRuleTests
{
    private const string Bidi = "Prod‮ved";

    [TestCase("Équipe réseau", true)]
    [TestCase("👩‍💻 dev", true)]
    [TestCase("a\tb", false)]
    [TestCase(Bidi, false)]
    [TestCase("x⁦y", false)]
    [TestCase("x​y", false)]
    public void NameError_WhenNameIsChecked_ShouldRefuseControlAndBidiOnly(string name, bool accepted) =>
        Assert.That(HiddenCharacters.NameError(name), accepted ? Is.Null : Is.EqualTo(Messages.Validation_NameHiddenCharacters));

    [Test]
    public void RightsNames_WhenTheyCarryABidiOverride_ShouldBeRefused() =>
        Assert.Multiple(() =>
        {
            Assert.That(RightsValidator.GroupName(Bidi), Is.EqualTo(Messages.Validation_NameHiddenCharacters));
            Assert.That(RightsValidator.DisplayName(Bidi), Is.EqualTo(Messages.Validation_NameHiddenCharacters));
            Assert.That(RightsValidator.Role(new RoleUpsertRequest { Name = Bidi, Functions = [Capabilities.RightsManage] }),
                Is.EqualTo(Messages.Validation_NameHiddenCharacters));
            Assert.That(RightsValidator.ObjectGroup(new ObjectGroupUpsertRequest { Name = Bidi }), Is.EqualTo(Messages.Validation_NameHiddenCharacters));
        });

    [Test]
    public void Passkey_WhenNamedWithABidiOverride_ShouldKeepItAsASpace() =>
        Assert.That(ServicePasskeys.Nom("Clé‮ du bureau"), Is.EqualTo("Clé  du bureau"));
}
