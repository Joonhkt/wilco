extern alias WilcoWeb;

using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Entities.Models;
using WilcoWeb::Wilco.Pages.Infrastructure;

namespace Wilco.Api.Tests.Web;

/// <summary>
///     Shared components and scripts (token wizard, language, view as, bell, PBS key, input windows, terminal, inventory
///     handle): no bUnit here, the guard reads the source of each action, the core without a service is executed.
/// </summary>
[TestFixture]
public sealed partial class SharedComponentsGuardTests
{
    private static string Web(params string[] path) => ReadSource(Path.Combine([RepositoryRoot(), "Wilco.Web", .. path])).ReplaceLineEndings("\n");

    private static string Method(string source, string signature)
    {
        var start = source.IndexOf(signature, StringComparison.Ordinal);
        Assert.That(start, Is.GreaterThanOrEqualTo(0), signature);
        var next = source.IndexOf("\n    private ", start + signature.Length, StringComparison.Ordinal);
        var next2 = source.IndexOf("\n    public ", start + signature.Length, StringComparison.Ordinal);
        var next3 = source.IndexOf("\n    protected ", start + signature.Length, StringComparison.Ordinal);
        return source[start..new[] { next, next2, next3, source.Length }.Where(i => i > 0).Min()];
    }

    private static string Function(string script, string signature)
    {
        var start = script.IndexOf(signature, StringComparison.Ordinal);
        Assert.That(start, Is.GreaterThanOrEqualTo(0), signature);
        var end = script.IndexOf("\n}\n", start, StringComparison.Ordinal);
        return script[start..(end < 0 ? script.Length : end)];
    }

    // Changing the URL after "Token created" kept the token created for the old address.
    [Test]
    public void ChangerLUrlInvalideLeJetonCree()
    {
        var dialog = (DatacenterFormDialog)RuntimeHelpers.GetUninitializedObject(typeof(DatacenterFormDialog));
        object? Get(string name) => Field(name).GetValue(dialog);
        FieldInfo Field(string name) => typeof(DatacenterFormDialog).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!;
        var created = new TokenBootstrapResult { Status = TokenBootstrapStatus.Created, TokenId = "wilco" };
        Field("_Bootstrap").SetValue(dialog, created);
        Field("_TokenSecret").SetValue(dialog, "secret");
        Field("_ApiUrl").SetValue(dialog, "https://198.51.100.10:8006");
        var drop = typeof(DatacenterFormDialog).GetMethod("DropTokenOfOtherUrl", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.That(drop, Is.Not.Null, "DropTokenOfOtherUrl");
        Field("_BootstrapUrl").SetValue(dialog, "https://198.51.100.10:8006");

        drop!.Invoke(dialog, []);
        Assert.That(Get("_Bootstrap"), Is.SameAs(created), "même adresse : le jeton créé reste");

        Field("_ApiUrl").SetValue(dialog, " https://198.51.100.11:8006 ");
        drop.Invoke(dialog, []);
        Assert.Multiple(() =>
        {
            Assert.That(Get("_Bootstrap"), Is.Null, "autre adresse : le jeton créé est oublié");
            Assert.That(Get("_TokenSecret"), Is.EqualTo(""));
        });
    }

    [Test]
    public void ChangerLUrlInvalideLeJetonCree_WhenNextIsPressed_ShouldDropItFirst()
    {
        var source = Web("Pages", "Infrastructure", "DatacenterFormDialog.razor");

        Assert.Multiple(() =>
        {
            Assert.That(Method(source, "private async Task NextAsync()"), Does.Contain("DropTokenOfOtherUrl();"));
            Assert.That(Method(source, "private async Task CreateTokenAsync()"), Does.Contain("_BootstrapUrl = settings.ApiUrl;"), "l'adresse du jeton créé est retenue");
        });
    }

    // The language session marker was never cleared.
    [Test]
    public void MarqueurEffaceQuandLaLangueCorrespond()
    {
        var sync = Web("Shared", "Components", "Layout", "LanguageSync.razor");
        var match = sync.IndexOf("wanted == Languages.Normalize", StringComparison.Ordinal);
        var remove = sync.IndexOf("sessionStorage.removeItem", StringComparison.Ordinal);
        var read = sync.IndexOf("sessionStorage.getItem", StringComparison.Ordinal);

        Assert.That(remove, Is.GreaterThan(match).And.LessThan(read), "le marqueur s'efface dans la branche « langue déjà la bonne », avant la lecture du marqueur");
    }

    // An action that fails says so.
    [Test]
    public void StopViewAs_WhenApiFails_ShouldWarn()
    {
        var body = Method(Web("Shared", "MainLayout.razor"), "private async Task StopViewAsAsync()");

        Assert.That(body, Does.Contain("var response = await _Api.StopViewAsAsync(target);").And.Contain("_Toasts.ShowWarning("));
    }

    [Test]
    public void MarkRead_WhenApiFails_ShouldShowErrorToast()
    {
        var bell = Web("Shared", "Components", "Layout", "NotificationBell.razor");

        Assert.Multiple(() =>
        {
            Assert.That(Method(bell, "private async Task MarkAsync(BellItemDto item)"), Does.Contain("_Toasts.ShowError(response.Error"));
            Assert.That(Method(bell, "private async Task ReadAllAsync()"), Does.Contain("_Toasts.ShowError(response.Error"));
        });
    }

    [Test]
    public void UpdateScript_WhenTheHostEndpointIsGone_ShouldSayIt()
    {
        var body = Method(Web("Pages", "Integrations", "NodeSshCard.razor"), "private async Task UpdateScriptAsync(NodeSshHostDto host)");
        var gone = body[body.IndexOf("EndpointOf(host.DatacenterId)", StringComparison.Ordinal)..body.IndexOf("ConfirmAsync", StringComparison.Ordinal)];

        Assert.That(gone, Does.Contain("_Toasts.Show"));
    }

    [Test]
    public void Pick_WhenFileOver16Kb_ShouldShowMessage()
    {
        var picker = Web("Pages", "Datacenters", "PbsEncryptionPicker.razor");

        Assert.Multiple(() =>
        {
            Assert.That(Method(picker, "private async Task ReadFileAsync(InputFileChangeEventArgs e)"), Does.Contain("_FileError = T(\"Fichier trop gros"));
            Assert.That(picker, Does.Contain("@if (_FileError is not null)"));
        });
    }

    // The "File too large" refusal stayed displayed after changing the pill (None, then "Send a key" again).
    [Test]
    public void Choose_WhenTheKeySourceChanges_ShouldClearTheFileError()
    {
        var picker = Web("Pages", "Datacenters", "PbsEncryptionPicker.razor");

        Assert.That(Method(picker, "private Task ChooseAsync(PbsEncryptionMode mode)"), Does.Contain("_FileError = null;"));
    }

    // The "Esc again" hint stayed in French in the windows that did not carry their own text.
    [Test]
    public void IndiceEchapEstTraduitEnAnglais()
    {
        var missing = Directory.EnumerateFiles(Path.Combine(RepositoryRoot(), "Wilco.Web"), "*.razor", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .SelectMany(f => Regex.Matches(File.ReadAllText(f), "<dialog [^>]*>").Select(m => (File: f, Tag: m.Value)))
            .Where(d => Regex.IsMatch(d.Tag, "class=\"[^\"]*(form-dialog|detail-dialog)") && !Regex.IsMatch(d.Tag, "class=\"[^\"]*(arming-dialog|task-log-dialog|job-detail-dialog)") && !d.Tag.Contains("data-esc-text", StringComparison.Ordinal))
            .Select(d => Path.GetRelativePath(RepositoryRoot(), d.File))
            .ToList();
        var script = ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", "wwwroot", "js", "dialog-helper.js"));

        Assert.Multiple(() =>
        {
            Assert.That(missing, Is.Empty, "fenêtre de saisie sans data-esc-text=\"@T(...)\"");
            Assert.That(script, Does.Contain("dialog.dataset.escText ||"));
        });
    }

    // A window without aria-label or aria-labelledby had no accessible name: the title of its header names it on opening.
    [Test]
    public void DialogHelper_WhenShowingAnUnnamedDialog_ShouldNameItFromItsHeaderTitle()
    {
        var script = Web("wwwroot", "js", "dialog-helper.js");
        var show = Function(script, "    showModal: function (dialog) {");

        Assert.Multiple(() =>
        {
            Assert.That(Function(script, "function nameFromTitle(dialog) {"), Does.Contain("setAttribute('aria-labelledby'").And.Contain(".dialog-header h3"));
            Assert.That(show.IndexOf("nameFromTitle(dialog);", StringComparison.Ordinal), Is.GreaterThanOrEqualTo(0).And.LessThan(show.IndexOf("dialog.showModal();", StringComparison.Ordinal)));
        });
    }

    // Esc twice closed the encryption key screen before the key was noted down.
    [Test]
    public void KeyScreen_WhenEscapeIsPressedTwice_ShouldNotClose()
    {
        var script = ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", "wwwroot", "js", "dialog-helper.js"));
        var armed = Web("Shared", "Components", "Dialog", "ArmedDialog.razor");
        var lockAt = script.IndexOf("dialog.dataset.escLock === '1'", StringComparison.Ordinal);
        var dirtyAt = script.IndexOf("dialog.dataset.dirty === '1' && guardsUnsaved", StringComparison.Ordinal);

        Assert.Multiple(() =>
        {
            Assert.That(lockAt, Is.GreaterThan(0).And.LessThan(dirtyAt), "le verrou passe avant la règle « saisie en cours »");
            Assert.That(script[lockAt..dirtyAt], Does.Contain("e.preventDefault()"));
            Assert.That(script, Does.Contain("e.key === 'Escape' && dialog.dataset.escLock === '1'"), "Chromium : le keydown Échap est annulé aussi, sans quoi le 2e Échap ferme sans « cancel » annulable");
            Assert.That(armed, Does.Contain("data-esc-lock=\"@(CloseCross ? null : \"1\")\""));
        });
    }

    // Terminal closed while xterm was loading: the pending opening must give up.
    [Test]
    public void TerminalClose_WhenXtermIsStillLoading_ShouldAbortTheOpening()
    {
        var script = ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", "wwwroot", "js", "docker-terminal.js")).ReplaceLineEndings("\n");
        var close = Function(script, "export function close(element, silent)");

        Assert.That(close.IndexOf("opening.set(element, (opening.get(element) || 0) + 1);", StringComparison.Ordinal), Is.GreaterThan(0).And.LessThan(close.IndexOf("sessions.get(element)", StringComparison.Ordinal)),
            "le compteur d'ouverture avance avant la sortie « pas de session »");
    }

    // Abandoned opening: the caller is told and records the shell session as abandoned.
    [Test]
    public void TerminalOpen_WhenTheOpeningIsAbandoned_ShouldTellTheCaller()
    {
        var script = ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", "wwwroot", "js", "docker-terminal.js")).ReplaceLineEndings("\n");
        var open = Function(script, "export async function open(element, sessionId");
        var dialog = Web("Pages", "Datacenters", "NodeShellDialog.razor");

        Assert.Multiple(() =>
        {
            Assert.That(open, Does.Contain("return false;").And.Contain("return true;"));
            Assert.That(dialog, Does.Contain("InvokeAsync<bool>(\"open\"").And.Contain("AbandonNodeShellAsync(DatacenterId, Node, session.SessionId)"));
            Assert.That(dialog.IndexOf("InvokeAsync<bool>(\"open\"", StringComparison.Ordinal), Is.LessThan(dialog.LastIndexOf("AbandonNodeShellAsync", StringComparison.Ordinal)));
        });
    }

    // "Very large": the handle counted measurements in screen pixels as CSS pixels.
    [Test]
    public void SplitResize_WhenTheInterfaceIsZoomed_ShouldConvertScreenAndStylePixels()
    {
        var script = ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", "wwwroot", "js", "split-resize.js")).ReplaceLineEndings("\n");

        Assert.Multiple(() =>
        {
            Assert.That(script, Does.Contain("wilcoScale.px(px)"));
            Assert.That(script, Does.Contain("wilcoScale.current()"));
            Assert.That(script, Does.Not.Contain("Math.round(px) + 'px'"));
        });
    }
}
