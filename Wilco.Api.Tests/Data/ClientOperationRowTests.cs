using Entities.Models;
using Wilco.Api.Data;

namespace Wilco.Api.Tests.Data;

/// <summary>Operation of the catalogue as it is given back: nothing of the value of a secret, even when an old row still holds some.</summary>
[TestFixture]
public sealed class ClientOperationRowTests
{
    [Test]
    public void ToDto_WhenASecretStillHasChoicesAndADefault_ShouldGiveNeitherBack()
    {
        var row = new ClientOperationRow
        {
            Parameters =
            [
                new ClientOperationParameter { Name = "jeton", Label = "Jeton", Type = ClientParameterType.Secret, DefaultValue = "t0ken", Choices = [new() { Label = "Un", Value = "t0ken" }] },
                new ClientOperationParameter { Name = "taille", Label = "Taille", Type = ClientParameterType.Choice, DefaultValue = "s", Choices = [new() { Label = "Petite", Value = "s" }] }
            ]
        };

        var parameters = row.ToDto().Parameters;

        Assert.Multiple(() =>
        {
            Assert.That(parameters[0] is { DefaultValue: null, Choices.Count: 0 }, Is.True);
            Assert.That(parameters[1] is { DefaultValue: "s", Choices.Count: 1 }, Is.True);
        });
    }
}
