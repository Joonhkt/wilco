using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Matching of imported accounts by Login, export password rule.</summary>
[TestFixture]
public sealed class ConfigurationImportUserMapTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("UserIdMap_WhenALoginExistsUnderAnotherId_ShouldMapTheFileIdToTheLocalOne", UserIdMap_WhenALoginExistsUnderAnotherId_ShouldMapTheFileIdToTheLocalOne),
            ("PasswordValid_WhenShorterThanTheSetting_ShouldRefuse (null, 8, false)", () => PasswordValid_WhenShorterThanTheSetting_ShouldRefuse(null, 8, false)),
            ("""PasswordValid_WhenShorterThanTheSetting_ShouldRefuse ("1234567", 8, false)""", () => PasswordValid_WhenShorterThanTheSetting_ShouldRefuse("1234567", 8, false)),
            ("""PasswordValid_WhenShorterThanTheSetting_ShouldRefuse ("12345678", 8, true)""", () => PasswordValid_WhenShorterThanTheSetting_ShouldRefuse("12345678", 8, true)),
            ("""PasswordValid_WhenShorterThanTheSetting_ShouldRefuse ("12345678", 12, false)""", () => PasswordValid_WhenShorterThanTheSetting_ShouldRefuse("12345678", 12, false)));

        void UserIdMap_WhenALoginExistsUnderAnotherId_ShouldMapTheFileIdToTheLocalOne()
        {
            var map = ConfigurationImportRules.UserIdMap([("f1", "Admin"), ("f2", "neuf"), ("l3", "stable")], [("l1", "admin"), ("l3", "stable")]);

            Assert.Multiple(() =>
            {
                Assert.That(map, Has.Count.EqualTo(1));
                Assert.That(map["f1"], Is.EqualTo("l1"), "casse du login ignorée");
            });
        }

        void PasswordValid_WhenShorterThanTheSetting_ShouldRefuse(string? password, int minLength, bool expected) =>
            Assert.That(ConfigurationImportRules.PasswordValid(password, minLength), Is.EqualTo(expected));
    }
}
