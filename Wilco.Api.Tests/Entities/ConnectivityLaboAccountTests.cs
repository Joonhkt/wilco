using Entities.Constants;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>The state of the lab's datacenter, without the Infrastructure right, is only given to a Lab account.</summary>
[TestFixture]
public sealed class ConnectivityLaboAccountTests
{
    [Test]
    public void IsLaboAccount_WhenRightsAreLaboOnlyOrMixed_ShouldGiveTheLaboStateToLaboAccountsOnly()
    {
        var developer = FunctionCatalog.BuiltInRoles.Single(r => r.Id == Profiles.Developpeur).Functions;
        var support = FunctionCatalog.BuiltInRoles.Single(r => r.Id == Profiles.SupportClient).Functions;

        Assert.Multiple(() =>
        {
            Assert.That(ConnectivityRules.IsLaboAccount(developer), Is.True, "Développeur : Labo seul");
            Assert.That(ConnectivityRules.IsLaboAccount([Capabilities.LaboUse, Capabilities.LaboExtensions]), Is.True);
            Assert.That(ConnectivityRules.IsLaboAccount(support), Is.False, "Support : Clients et Labo, pas de pastille d'infrastructure");
            Assert.That(ConnectivityRules.IsLaboAccount([]), Is.False, "aucun droit");
        });
    }
}
