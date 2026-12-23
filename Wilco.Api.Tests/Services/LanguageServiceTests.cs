using Entities.Localization;
using Entities.Resources;
using Entities.Settings;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>Language of each person (My account): choice saved with their address, default language, language of mail recipients.</summary>
[TestFixture]
public sealed class LanguageServiceTests
{
    private static readonly AppUser _User = new("alice", "alice", [], null, null) { MailAddress = "Alice@Example.com" };

    private IUserLanguageStore _Store = null!;
    private ISettingsService _Settings = null!;
    private LanguageService _Service = null!;

    [SetUp]
    public void SetUp()
    {
        _Store = Substitute.For<IUserLanguageStore>();
        _Settings = Substitute.For<ISettingsService>();
        _Settings.GetText(InterfaceSettings.Language).Returns(Languages.French);
        _Service = new LanguageService(_Store, _Settings);
    }

    [Test]
    public async Task AllRules()
    {
        await Scenarios.RunEachAsync(
            SetUp,
            null,
            ("ForRecipientsAsync_WhenSomeChose_ShouldGiveTheirLanguageAndTheDefaultToOthers", ForRecipientsAsync_WhenSomeChose_ShouldGiveTheirLanguageAndTheDefaultToOthers),
            ("SetAsync_WhenUnknownLanguage_ShouldRefuseWithoutStoring", SetAsync_WhenUnknownLanguage_ShouldRefuseWithoutStoring),
            ("GetAsync_WhenNothingChosen_ShouldFollowTheDefaultLanguage", GetAsync_WhenNothingChosen_ShouldFollowTheDefaultLanguage),
            ("SetAsync_WhenEnglishChosen_ShouldStoreItWithTheMailAddress", SetAsync_WhenEnglishChosen_ShouldStoreItWithTheMailAddress),
            ("SetAsync_WhenEmpty_ShouldForgetTheChoice", SetAsync_WhenEmpty_ShouldForgetTheChoice),
            ("""NormalizeEmail_WhenAddressGiven_ShouldTrimAndLowerIt (" Bob@Example.COM ", "bob@example.com")""", () => { NormalizeEmail_WhenAddressGiven_ShouldTrimAndLowerIt(" Bob@Example.COM ", "bob@example.com"); return Task.CompletedTask; }),
            ("""NormalizeEmail_WhenAddressGiven_ShouldTrimAndLowerIt ("  ", null)""", () => { NormalizeEmail_WhenAddressGiven_ShouldTrimAndLowerIt("  ", null); return Task.CompletedTask; }),
            ("NormalizeEmail_WhenAddressGiven_ShouldTrimAndLowerIt (null, null)", () => { NormalizeEmail_WhenAddressGiven_ShouldTrimAndLowerIt(null, null); return Task.CompletedTask; }));

        async Task ForRecipientsAsync_WhenSomeChose_ShouldGiveTheirLanguageAndTheDefaultToOthers()
        {
            _Store.ByEmailAsync(Arg.Any<IEnumerable<string>>(), Arg.Any<CancellationToken>())
                .Returns(new Dictionary<string, string> { ["bob@example.com"] = "en" });

            var languages = await _Service.ForRecipientsAsync(["Bob@Example.com", "carla@example.com", " ", "bob@example.com"], CancellationToken.None);

            Assert.That(languages, Is.EquivalentTo(new Dictionary<string, string> { ["bob@example.com"] = "en", ["carla@example.com"] = "fr" }));
        }

        async Task SetAsync_WhenUnknownLanguage_ShouldRefuseWithoutStoring()
        {
            var error = await Assert.ThrowsAsync<ApiException>(() => _Service.SetAsync(_User, "de", CancellationToken.None));

            Assert.That(error?.Message, Is.EqualTo(Messages.Account_Language_Unknown));
            await _Store.DidNotReceiveWithAnyArgs().SetAsync(default!, default, default, default);
        }

        async Task GetAsync_WhenNothingChosen_ShouldFollowTheDefaultLanguage()
        {
            _Settings.GetText(InterfaceSettings.Language).Returns(Languages.English);

            var language = await _Service.GetAsync(_User, CancellationToken.None);

            Assert.That(language is { Chosen: null, Default: "en", Effective: "en" }, Is.True);
        }

        async Task SetAsync_WhenEnglishChosen_ShouldStoreItWithTheMailAddress()
        {
            var language = await _Service.SetAsync(_User, " EN ", CancellationToken.None);

            Assert.That(language is { Chosen: "en", Default: "fr", Effective: "en" }, Is.True);
            await _Store.Received(1).SetAsync("alice", "Alice@Example.com", "en", Arg.Any<CancellationToken>());
        }

        async Task SetAsync_WhenEmpty_ShouldForgetTheChoice()
        {
            var language = await _Service.SetAsync(_User, "", CancellationToken.None);

            Assert.That(language is { Chosen: null, Effective: "fr" }, Is.True);
            await _Store.Received(1).SetAsync(Arg.Is("alice"), Arg.Any<string?>(), Arg.Is<string?>(l => l == null), Arg.Any<CancellationToken>());
        }

        void NormalizeEmail_WhenAddressGiven_ShouldTrimAndLowerIt(string? email, string? expected) =>
            Assert.That(UserLanguageStore.NormalizeEmail(email), Is.EqualTo(expected));
    }
}
