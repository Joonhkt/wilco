extern alias WilcoWeb;

using System.Text.RegularExpressions;
using Entities.Interfaces;
using Entities.Models;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;
using WilcoWeb::Wilco.Pages.Account;
using WilcoWeb::Wilco.Services;
using WilcoWeb::Wilco.Shared.Components.Proxmox;

namespace Wilco.Api.Tests.Web;

/// <summary>
///     Arming and passkeys rendered for real (HtmlRenderer): arming code pasted with spaces or line breaks, out-of-range duration of a
///     mandate, renaming a passkey without a name.
/// </summary>
[TestFixture]
public sealed class QualificationArmementRenderTests
{
    private static readonly ArmingChallengeDto _Challenge = new()
    {
        Required = true, ChallengeId = "c1", Code = "7460", ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(2)
    };

    [Test]
    public async Task CodeInput_WhenRendered_ShouldNotCutAPastedCodeWithMaxLength()
    {
        var api = Api();
        await using var prompt = await CreatePromptAsync(api);

        Assert.That(prompt.Html, Does.Not.Contain("maxlength"), "maxlength coupe « 7 4 6 0 » collé avant que la saisie soit nettoyée");
    }

    [TestCase("7 4 6 0")]
    [TestCase("7\n4\n6\n0")]
    [TestCase(" 7460 ")]
    public async Task OnInputAsync_WhenCodeIsPastedWithSeparators_ShouldArmWithTheDigits(string pasted)
    {
        var api = Api();
        await using var prompt = await CreatePromptAsync(api);

        await prompt.InvokeAsync("OnInputAsync", pasted);

        await api.Received(1).ArmAsync("dc1", Arg.Is<ArmRequest?>(r => r != null && r.Code == "7460" && r.ChallengeId == "c1"), Arg.Any<CancellationToken>());
    }

    [TestCase("0")]
    [TestCase("-5")]
    [TestCase("99999999")]
    [TestCase("1.5")]
    [TestCase("")]
    public async Task MandateDays_WhenOutsideTheRange_ShouldSayTheRangeAndHideTheDate(string typed)
    {
        await using var dialog = await CreateMandateDialogAsync();
        await dialog.InvokeAsync("OnDaysInput", typed);

        Assert.Multiple(() =>
        {
            Assert.That(dialog.Html, Does.Contain("Durée de 1 à 90 jours"));
            Assert.That(dialog.Html, Does.Not.Contain("jusqu'au"), "la date d'un ancien nombre ne reste pas affichée");
        });
    }

    [Test]
    public async Task MandateDays_WhenValid_ShouldShowTheDateAndNoRangeMessage()
    {
        await using var dialog = await CreateMandateDialogAsync();
        await dialog.InvokeAsync("OnDaysInput", "45");

        Assert.Multiple(() =>
        {
            Assert.That(dialog.Html, Does.Contain("jusqu'au"));
            Assert.That(dialog.Html, Does.Not.Contain("Durée de 1 à"));
        });
    }

    [Test]
    public async Task RenameKey_WhenEnterWithBlankName_ShouldSayANameIsRequired()
    {
        var api = Substitute.For<IProxmoxApiClient>();
        api.GetMyPasskeysAsync(Arg.Any<CancellationToken>()).Returns(ApiResponse<PasskeysDto>.Ok(new PasskeysDto
        {
            Items = [new PasskeyDto { Id = "k1", Name = "Clé du poste", AddedAt = DateTimeOffset.UnixEpoch }], Available = true
        }));
        await using var block = await ComponentHarness<MyPasskeysBlock>.CreateAsync(Services(api));
        var passkey = block.Field<PasskeysDto>("_Data")!.Items[0];
        await block.InvokeAsync("StartRename", passkey);
        block.SetField("_NewName", "   ");

        await block.InvokeAsync("OnRenameKeyAsync", new Microsoft.AspNetCore.Components.Web.KeyboardEventArgs { Key = "Enter" }, passkey);

        Assert.Multiple(() =>
        {
            Assert.That(block.Html, Does.Contain("Le nom est requis."));
        });
        await api.DidNotReceive().RenameMyPasskeyAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Test]
    public async Task StartRename_WhenThePencilIsClicked_ShouldFocusTheNameField()
    {
        var api = Substitute.For<IProxmoxApiClient>();
        api.GetMyPasskeysAsync(Arg.Any<CancellationToken>()).Returns(ApiResponse<PasskeysDto>.Ok(new PasskeysDto
        {
            Items = [new PasskeyDto { Id = "k1", Name = "Clé du poste", AddedAt = DateTimeOffset.UnixEpoch }], Available = true
        }));
        await using var block = await ComponentHarness<MyPasskeysBlock>.CreateAsync(Services(api));
        var passkey = block.Field<PasskeysDto>("_Data")!.Items[0];

        await block.InvokeAsync("StartRename", passkey);

        Assert.That(block.Field<bool>("_FocusRename"), Is.True, "le clic demande le focus ; le champ le prend après son rendu (E2E : MesPasskeysTests)");
    }

    [Test]
    public void PasskeysBlockStyle_WhenSubLineIsLong_ShouldWrapInsteadOfCuttingWithAnEllipsis()
    {
        var css = File.ReadAllText(Path.Combine(RepoRoot(), "Wilco.Web", "Pages", "Account", "MyPasskeysBlock.razor.css"));

        Assert.That(Regex.IsMatch(css, @"\.acct-row-text small\s*\{[^}]*white-space:\s*normal"), Is.True);
    }

    private static IProxmoxApiClient Api()
    {
        var api = Substitute.For<IProxmoxApiClient>();
        api.GetArmingChallengeAsync("dc1", Arg.Any<CancellationToken>()).Returns(ApiResponse<ArmingChallengeDto>.Ok(_Challenge));
        api.ArmAsync(Arg.Any<string>(), Arg.Any<ArmRequest?>(), Arg.Any<CancellationToken>())
            .Returns(ApiResponse<ArmingStatusDto>.Ok(new ArmingStatusDto { IsArmed = true, ArmedUntil = DateTimeOffset.UtcNow.AddMinutes(30) }));
        return api;
    }

    private static ServiceProvider Services(IProxmoxApiClient api) => new ServiceCollection()
        .AddSingleton(api).AddSingleton(new PublicSettingsState(api)).AddSingleton(Substitute.For<IJSRuntime>()).AddSingleton<IToastService>(new ToastService())
        .AddSingleton<IDialogService>(new DialogService()).AddSingleton<NavigationManager>(new TestNavigation())
        .BuildServiceProvider();

    private static Task<ComponentHarness<ArmingCodePrompt>> CreatePromptAsync(IProxmoxApiClient api) =>
        ComponentHarness<ArmingCodePrompt>.CreateAsync(Services(api), new Dictionary<string, object> { ["Id"] = "dc1" });

    private static async Task<ComponentHarness<ApiTokenMandateDialog>> CreateMandateDialogAsync()
    {
        var dialog = await ComponentHarness<ApiTokenMandateDialog>.CreateAsync(Services(Substitute.For<IProxmoxApiClient>()));
        await dialog.InvokeAsync("OpenAsync", new ApiTokenMandateListDto
        {
            TokenId = 1, TokenName = "cle", DefaultDays = 30, MaxDays = 90,
            Gestures = [new ApiTokenMandateGestureDto("1113", "Redémarrer", true)], Groups = [new ApiTokenMandateGroupDto("g1", "Groupe")]
        }, null, null);
        return dialog;
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Wilco.slnx")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Wilco.slnx introuvable");
    }

    private sealed class TestNavigation : NavigationManager
    {
        public TestNavigation() => Initialize("http://localhost/", "http://localhost/");

        protected override void NavigateToCore(string uri, NavigationOptions options)
        {
        }
    }
}
