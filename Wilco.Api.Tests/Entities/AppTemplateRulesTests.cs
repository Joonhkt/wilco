using System.Diagnostics;
using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Pure core of application templates: parameter placement, hostile values quoted, shape of a template, single-use link.</summary>
[TestFixture]
public sealed class AppTemplateRulesTests
{
    private static readonly AppTemplateParameter _Version = new() { Name = "version", Type = AppParameterType.Version, Default = "2.4.1" };
    private static readonly AppTemplateParameter _Port = new() { Name = "port", Type = AppParameterType.Port, Default = "8080" };

    private static AppTemplateSaveRequest Request(string install, AppSourceKind source = AppSourceKind.Command, string sourceLine = "true", string url = "",
        string? sha = null, params AppTemplateParameter[] parameters) => new()
    {
        Key = "app-web", Name = "Application web", Source = source, SourceCommand = sourceLine, Url = url, Sha256 = sha, InstallCommand = install,
        Parameters = parameters.Length == 0 ? [_Version, _Port] : parameters
    };

    [TestCase("./install.sh --version {{version}} --port {{port}}", ExpectedResult = new[] { "version", "port" })]
    [TestCase("echo '{' && echo \"}}\" {{ version }}", ExpectedResult = new[] { "version" })]
    [TestCase("echo \\'{{version}}", ExpectedResult = new[] { "version" })]
    public string[] Placeholders_WhenOutsideQuotes_ShouldListNames(string line) => [.. AppTemplateRules.Placeholders(line).Names];

    [TestCase("echo '{{version}}'")]
    [TestCase("echo \"v={{version}}\"")]
    [TestCase("echo {{version")]
    [TestCase("echo {{Version}}")]
    [TestCase("echo \\{{version}}")]
    [TestCase("echo \"\\{{version}}\"")]
    public void Placeholders_WhenQuotedOrMalformed_ShouldRefuse(string line) =>
        Assert.That(AppTemplateRules.Placeholders(line).Problem, Is.Not.Null);

    [Test]
    public void Problems_WhenTemplateIsSound_ShouldBeEmpty() =>
        Assert.That(AppTemplateRules.Problems(Request("./install.sh {{version}} {{port}}"), false, false), Is.Empty);

    [Test]
    public void Problems_WhenPlaceholderUnknownOrQuotedOrKeyBad_ShouldRefuse()
    {
        Assert.Multiple(() =>
        {
            Assert.That(AppTemplateRules.Problems(Request("./install.sh {{nope}}"), false, false), Has.Some.Contain("nope"));
            Assert.That(AppTemplateRules.Problems(Request("./install.sh '{{port}}'"), false, false), Has.Some.Contain("{{port}}"));
            Assert.That(AppTemplateRules.Problems(Request("./install.sh") with { Key = "App Web" }, false, false), Is.Not.Empty);
            Assert.That(AppTemplateRules.Problems(Request("tar xzf {{fichier}}"), false, false), Has.Some.Contain("fichier"), "pas de fichier sans source fichier");
            Assert.That(AppTemplateRules.Problems(Request("tar xzf {{fichier}}", AppSourceKind.ServerFile), false, false), Is.Not.Empty, "fichier pas envoyé");
            Assert.That(AppTemplateRules.Problems(Request("tar xzf {{fichier}}", AppSourceKind.ServerFile), true, false), Is.Empty);
            Assert.That(AppTemplateRules.Problems(Request("./x\n./y"), false, false), Is.Not.Empty, "une seule ligne");
        });
    }

    [Test]
    public void Problems_WhenTheUrlCarriesAnAccount_ShouldRefuseIt() =>
        Assert.That(AppTemplateRules.Problems(Request("tar xzf {{fichier}}", AppSourceKind.Url, url: "https://user:secret@example.org/app.tgz"), false, false), Is.Not.Empty);

    [Test]
    public void Problems_WhenUrlIsHttp_ShouldNeedTheSettingAndTheSha()
    {
        var sha = new string('a', 64);
        Assert.Multiple(() =>
        {
            Assert.That(AppTemplateRules.Problems(Request("tar xzf {{fichier}}", AppSourceKind.Url, url: "https://example.org/app-{{version}}.tgz"), false, false), Is.Empty);
            Assert.That(AppTemplateRules.Problems(Request("tar xzf {{fichier}}", AppSourceKind.Url, url: "http://example.org/app.tgz", sha: sha), false, false), Is.Not.Empty);
            Assert.That(AppTemplateRules.Problems(Request("tar xzf {{fichier}}", AppSourceKind.Url, url: "http://example.org/app.tgz"), false, true), Is.Not.Empty);
            Assert.That(AppTemplateRules.Problems(Request("tar xzf {{fichier}}", AppSourceKind.Url, url: "http://example.org/app.tgz", sha: sha), false, true), Is.Empty);
            Assert.That(AppTemplateRules.Problems(Request("tar xzf {{fichier}}", AppSourceKind.Url, url: "file:///etc/passwd"), false, true), Is.Not.Empty);
        });
    }

    [TestCase(AppParameterType.Version, "2.4.1-rc1", true)]
    [TestCase(AppParameterType.Version, "2.4;reboot", false)]
    [TestCase(AppParameterType.Version, "-rf", false)]
    [TestCase(AppParameterType.Port, "8080", true)]
    [TestCase(AppParameterType.Port, "70000", false)]
    [TestCase(AppParameterType.Domain, "app.example.org", true)]
    [TestCase(AppParameterType.Domain, "app example", false)]
    [TestCase(AppParameterType.Version, "1.0\n", false)]
    public void ValueProblem_WhenTyped_ShouldFollowTheType(AppParameterType type, string value, bool ok) =>
        Assert.That(AppTemplateRules.ValueProblem(new AppTemplateParameter { Name = "p", Type = type }, value) is null, Is.EqualTo(ok));

    [Test]
    public void Resolve_WhenSecretIsGivenByTheCaller_ShouldRefuseAndUseTheStoredOne()
    {
        AppTemplateParameter[] parameters = [_Version, new() { Name = "jeton", Type = AppParameterType.Secret }];
        var (values, problems) = AppTemplateRules.Resolve(parameters, new Dictionary<string, string> { ["jeton"] = "pirate" },
            new Dictionary<string, string> { ["jeton"] = "s3cret" });
        Assert.Multiple(() =>
        {
            Assert.That(problems, Has.Count.EqualTo(1), "un secret ne vient jamais de la demande");
            Assert.That(values["jeton"], Is.EqualTo("s3cret"));
            Assert.That(values["version"], Is.EqualTo("2.4.1"), "défaut");
        });
    }

    private static readonly string[] _HostileValues = ["x;id;", "$(id)", "`id`", "'", "\"", "a\nid", "\\", "it's", "--help", "x' ; id ; '", "a\"b\\c $HOME"];

    /// <summary>Line shapes: value outside quotes, between double quotes, single quotes, inside a <c>$'texte'</c> (read differently by dash and bash), after a backslash.</summary>
    private static readonly string[] _LineForms = ["printf '%s|' {{x}}", "printf '%s|' \"{{x}}\"", "printf '%s|' '{{x}}'", "echo $'\\'' {{x}} \\'", "echo \\{{x}}"];

    private static readonly string[] _Shells = ["dash", "bash", "busybox"];

    [Test]
    public void InstallScript_WhenValueIsHostile_ShouldNeverRunItInAnyShell([ValueSource(nameof(_Shells))] string shell,
        [ValueSource(nameof(_LineForms))] string line, [ValueSource(nameof(_HostileValues))] string value)
    {
        var program = new[] { "/usr/bin/" + shell, "/bin/" + shell }.FirstOrDefault(File.Exists);
        if (program is null)
            Assert.Ignore(shell + " absent");
        var id = AppTemplateRules.NewWorkId();
        Directory.CreateDirectory(AppTemplateRules.WorkDirectory(id));
        try
        {
            var script = AppTemplateRules.InstallScript(id, line, new Dictionary<string, string> { ["x"] = value });
            var start = new ProcessStartInfo(program) { RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var argument in shell == "busybox" ? new[] { "sh", "-c", script } : ["-c", script])
                start.ArgumentList.Add(argument);
            using var process = Process.Start(start)!;
            var output = process.StandardOutput.ReadToEnd();
            process.StandardError.ReadToEnd();
            process.WaitForExit();
            Assert.Multiple(() =>
            {
                Assert.That(output, Does.Not.Contain("uid="), script);
                if (line == _LineForms[0])
                    Assert.That(output, Is.EqualTo(value + "|"), script);
            });
        }
        finally
        {
            Directory.Delete(AppTemplateRules.WorkDirectory(id), true);
        }
    }

    /// <summary>Contexts where bash reads a value again as an expression (arithmetic, extended test, index): refused at save and at launch.</summary>
    [TestCase("echo $(( {{x}} + 1 ))")]
    [TestCase("(( {{x}} > 0 )) && echo ok")]
    [TestCase("for ((i=0; i<{{x}}; i++)); do echo $i; done")]
    [TestCase("[[ {{x}} -gt 0 ]]")]
    [TestCase("let n={{x}}")]
    [TestCase("declare -i n={{x}}")]
    [TestCase("typeset -i n; n={{x}}")]
    [TestCase("echo ${s:{{x}}}")]
    [TestCase("echo ${s: 1:{{x}}}")]
    [TestCase("a[{{x}}]=1")]
    [TestCase("echo ${a[{{x}}]}")]
    [TestCase("echo $[{{x}}+1]")]
    [TestCase("echo $(( $(echo {{x}}) ))")]
    [TestCase("echo $(( ${{x}} + 1 ))")]
    [TestCase("[[ ${{x}} -eq 1 ]]")]
    [TestCase("\\let n={{x}}")]
    [TestCase("\\declare -i n={{x}}")]
    [TestCase("echo ${a[1 + {{x}}]}")]
    [TestCase("echo ${a[ {{x}} ]}")]
    [TestCase("unset 'a['{{x}}']'")]
    [TestCase("unset \"a[\"{{x}}\"]\"")]
    [TestCase("unset a\\[{{x}}\\]")]
    [TestCase("\"let\" n={{x}}")]
    [TestCase("l\\et n={{x}}")]
    [TestCase("le't' n={{x}}")]
    [TestCase("declare -\"i\" n={{x}}")]
    [TestCase("declare '-i' n={{x}}")]
    [TestCase("\"declare\" -i n={{x}}")]
    [TestCase("ty''peset -r -'i' n={{x}}")]
    [TestCase("true;\"let\" n={{x}}")]
    [TestCase("$\"let\" n={{x}}")]
    [TestCase("declare $\"-i\" n={{x}}")]
    public void Placeholders_WhenInsideAShellCalculation_ShouldRefuse(string line) =>
        Assert.That(AppTemplateRules.Placeholders(line).Problem, Is.EqualTo(string.Format(CultureInfo.InvariantCulture, Messages.AppTemplate_PlaceholderCalculation, "{{x}}")));

    [TestCase("[ {{x}} -gt 0 ] && echo ok")]
    [TestCase("test {{x}} -eq 1 || exit 1")]
    [TestCase("[[ -d /opt ]] && cp {{x}} /opt")]
    [TestCase("echo $((1 + 2)) {{x}}")]
    [TestCase("echo ${s:-{{x}}} ${s:+{{x}}}")]
    [TestCase("ls [ab]* && echo {{x}}")]
    [TestCase("./install --delete-old {{x}}")]
    [TestCase("echo \\${{x}}")]
    [TestCase("echo '[ok]' {{x}}")]
    [TestCase("echo 'a [b' {{x}}")]
    [TestCase("echo [abc {{x}}")]
    [TestCase("./setup --opt=[a {{x}}")]
    [TestCase("echo \"please let me\" && ./setup {{x}}")]
    [TestCase("echo 'let it be'; ./setup {{x}}")]
    [TestCase("\"declare\" -r n={{x}}")]
    [TestCase("\"./configure\" --prefix={{x}}")]
    [TestCase("echo 'lets' {{x}}")]
    public void Placeholders_WhenTheCalculationIsElsewhere_ShouldAccept(string line)
    {
        var (names, problem) = AppTemplateRules.Placeholders(line);
        Assert.Multiple(() =>
        {
            Assert.That(problem, Is.Null);
            Assert.That(names.Distinct(), Is.EqualTo(new[] { "x" }));
        });
    }

    private static readonly AppTemplateParameter _AnyText = new() { Name = "x", Type = AppParameterType.Text, Pattern = ".+" };

    [TestCase("a[$(id)]", false)]
    [TestCase("a[`id`]", false)]
    [TestCase("a[$HOME]+1", false)]
    [TestCase("x]$(id)[", false)]
    [TestCase("$(touch P)", false)]
    [TestCase("`touch P`", false)]
    [TestCase("${WILCO_P_Y@P}", false)]
    [TestCase("$HOME/app", false)]
    [TestCase("https://[2001:db8::1]:8443/app.tgz", true)]
    [TestCase("http://[::1]:8080/", true)]
    [TestCase("1.2.3-rc1", true)]
    [TestCase("/opt/app [test]", false)]
    [TestCase("[2001:db8::1]", true)]
    [TestCase("[2001:db8::1]:8443", true)]
    [TestCase("git+ssh://[2001:db8::1]/repo.git", true)]
    [TestCase("https://[::1]/a[b]", false)]
    [TestCase("i++://[::1]/", false)]
    [TestCase("a[WILCO_P_N=99999]", false)]
    [TestCase("0,WILCO_P_N=99999", false)]
    [TestCase("WILCO_P_TOKEN", false)]
    [TestCase("/opt/my app/data", true)]
    [TestCase("admin@example.org", true)]
    [TestCase("key=value", true)]
    [TestCase("a[b", false)]
    [TestCase("https://example.org/app.tgz?v=1&x=2#top", true)]
    [TestCase("a!", true)]
    [TestCase("[fe80::1%eth0]", true)]
    [TestCase("https://[fe80::1%25eth0]:8443/app.tgz", true)]
    [TestCase("[1%eth0]", false)]
    [TestCase("_", false)]
    [TestCase("1+_", false)]
    [TestCase("a_b", true)]
    public void ValueProblem_WhenAValueHoldsADollarOrABacktick_ShouldRefuse(string value, bool ok) =>
        Assert.That(AppTemplateRules.ValueProblem(_AnyText, value) is null, Is.EqualTo(ok));

    [TestCase("$(touch P)")]
    [TestCase("`touch P`")]
    public void ValueProblem_WhenAChoiceHoldsADollarOrABacktick_ShouldRefuseNamingTheParameter(string value) =>
        Assert.That(AppTemplateRules.ValueProblem(new AppTemplateParameter { Name = "mode", Type = AppParameterType.Choice, Choices = [value] }, value),
            Is.EqualTo(string.Format(CultureInfo.InvariantCulture, Messages.AppTemplate_ValueCharacters, "mode")));

    [TestCase("a[WILCO_P_N=99999]")]
    [TestCase("x]")]
    [TestCase("WILCO_P_N")]
    [TestCase("_")]
    public void ValueProblem_WhenAValueCouldNameAVariable_ShouldRefuseNamingTheParameter(string value) =>
        Assert.That(AppTemplateRules.ValueProblem(_AnyText, value), Is.EqualTo(string.Format(CultureInfo.InvariantCulture, Messages.AppTemplate_ValueName, "x")));

    [Test]
    public void Problems_WhenAChoiceCouldNameAVariable_ShouldRefuseAtSave() =>
        Assert.That(AppTemplateRules.Problems(Request("./install.sh {{mode}}", parameters: new AppTemplateParameter
            {
                Name = "mode", Type = AppParameterType.Choice, Choices = ["web", "a[WILCO_P_N=1]"]
            }), false, false),
            Does.Contain(string.Format(CultureInfo.InvariantCulture, Messages.AppTemplate_ValueName, "mode")));

    [TestCase("echo ${{x}}")]
    [TestCase("./setup --path=${{x}}")]
    public void Placeholders_WhenADollarIsRightBeforeTheParameter_ShouldRefuse(string line) =>
        Assert.That(AppTemplateRules.Placeholders(line).Problem, Is.EqualTo(string.Format(CultureInfo.InvariantCulture, Messages.AppTemplate_PlaceholderDollar, "{{x}}")));

    /// <summary>Why "${{x}}" is refused: bash reads "$"texte"" as a translated string (the $ disappears), dash and busybox keep the $.</summary>
    [Test]
    public void InstallScript_WhenADollarPrecedesTheReference_ShouldPrintDifferentlyByShell([ValueSource(nameof(_AllShells))] string shell) =>
        Assert.That(RunInShell(shell, "echo ${{x}}", "5").Output, Is.EqualTo(shell.StartsWith("bash", StringComparison.Ordinal) ? "5\n" : "$5\n"));

    [Test]
    public void Problems_WhenAChoiceHoldsADollar_ShouldRefuseAtSave() =>
        Assert.That(AppTemplateRules.Problems(Request("./install.sh {{mode}}", parameters: new AppTemplateParameter
            {
                Name = "mode", Type = AppParameterType.Choice, Choices = ["web", "$(id)"]
            }), false, false),
            Does.Contain(string.Format(CultureInfo.InvariantCulture, Messages.AppTemplate_ValueCharacters, "mode")));

    [TestCase("42", true)]
    [TestCase("-7", true)]
    [TestCase("+7", false)]
    [TestCase("123456789012345678", true)]
    [TestCase("1234567890123456789", false)]
    public void ValueProblem_WhenInteger_ShouldAcceptOnlyPlainDigits(string value, bool ok) =>
        Assert.That(AppTemplateRules.ValueProblem(new AppTemplateParameter { Name = "n", Type = AppParameterType.Integer }, value) is null, Is.EqualTo(ok));

    /// <summary>
    ///     Names and arithmetic where bash reads a value again: quotes or backslash around <c>a[</c> (the builtin reads the word again without
    ///     them), intermediate variable, arithmetic. Forced through (without the shape check), they never run an accepted value.
    /// </summary>
    private static readonly string[] _NameForms =
    [
        "unset \"a[\"{{x}}\"]\"", "unset 'a['{{x}}']'", "unset a\\[{{x}}\\]", "[ -v \"a[\"{{x}}\"]\" ]", "printf -v \"a[\"{{x}}\"]\" v",
        "declare \"a[\"{{x}}\"]=1\"", "typeset \"a[\"{{x}}\"]=1\"", "read \"a[\"{{x}}\"]\" < /dev/null", "declare -A m; unset \"m[\"{{x}}\"]\"",
        "k={{x}}; unset \"a[$k]\"", "k={{x}}; [ -v \"a[$k]\" ]", "k={{x}}; printf -v \"a[$k]\" v", "k={{x}}; declare -n r=\"a[$k]\"; echo $r",
        "echo $(( {{x}} + 1 ))", "[[ {{x}} -eq 0 ]]", "let n={{x}}", "s=abc; echo ${s:{{x}}}", "[ -v {{x}} ]", "printf -v {{x}} 1",
        "[ {{x}} -gt 0 ]", "echo $(( a[{{x}}] ))", "echo ${a[ {{x}} ]}", "echo \"$(( 1 + \"{{x}}\" ))\""
    ];

    /// <summary>Values that would run <c>touch P</c> under bash in one of these shapes: all refused at launch.</summary>
    private static readonly string[] _RunningValues = ["$(touch P)", "`touch P`", "a[$(touch P)]", "a[`touch P`]", "${WILCO_P_Y@P}", "a[$'\\x24'(touch P)]"];

    /// <summary>Accepted values that look the most like code: never run.</summary>
    private static readonly string[] _AcceptedValues =
        ["touch P", "-1+2,3", "~/P", "a=b,c=d", "50%", "key=value", "0", "http://[::1]:8080/", "[2001:db8::1]:8443",
         "1?2:3", "a&b", "#a", "!a", "app.tgz?v=1&x=2#top", "[fe80::1%eth0]"];

    private static readonly string[] _AllShells = ["dash", "bash", "bash --posix", "busybox"];

    [Test]
    public void ValueProblem_WhenTheValueWouldRunInABashName_ShouldRefuse([ValueSource(nameof(_RunningValues))] string value) =>
        Assert.That(AppTemplateRules.ValueProblem(_AnyText, value), Is.EqualTo(string.Format(CultureInfo.InvariantCulture, Messages.AppTemplate_ValueCharacters, "x")));

    [Test]
    public void InstallScript_WhenANameOrCalculationGetsAnAcceptedValue_ShouldRunTheLineAndNeverTheValue([ValueSource(nameof(_AllShells))] string shell,
        [ValueSource(nameof(_NameForms))] string form, [ValueSource(nameof(_AcceptedValues))] string value)
    {
        Assert.That(AppTemplateRules.ValueProblem(_AnyText, value), Is.Null);
        if (shell == "dash" && form.Contains("${s:", StringComparison.Ordinal))
            Assert.Ignore("dash refuse ${s:n} à la lecture du script (erreur de syntaxe) : rien à jouer");
        // Array defined for bash only (syntax refused by dash and busybox); the shape in a subshell: its failure does not stop the line.
        var line = (shell.StartsWith("bash", StringComparison.Ordinal) ? "a=(1); " : "") + "printf '%s|' {{x}}; ( " + form + " ) >/dev/null 2>&1; echo REACHED";
        var (output, ran, _) = RunInShell(shell, line, value);
        Assert.Multiple(() =>
        {
            Assert.That(output, Is.EqualTo(value + "|REACHED\n"), line);
            Assert.That(ran, Is.False, line);
        });
    }

    /// <summary>Values that try to write another parameter through a computed index: refused, or run without writing anything.</summary>
    private static readonly string[] _AssigningValues =
        ["a[WILCO_P_N=99999]", "0,WILCO_P_N=99999", "WILCO_P_N=99999", "a[b]+0,WILCO_P_N=99999", "0,N=99999", "http://[::1]:8080/", "[::1]",
         "W\"ILCO_P_N\"=99999", "0,W\"ILCO_P_N\"=99999", "WILCO\"\"_P_N=99999", "W'ILCO_P_N'=99999", "WILCO\\_P_N=99999", "1?0:N=99999"];

    /// <summary>Each shape that saving accepts, with each value that launching accepts: WILCO_P_N keeps its value, in every shell.</summary>
    [Test]
    public void InstallScript_WhenAnAcceptedFormGetsAnAcceptedValue_ShouldNeverAssignAnotherParameter([ValueSource(nameof(_AllShells))] string shell,
        [ValueSource(nameof(_NameForms))] string form, [ValueSource(nameof(_AssigningValues))] string value)
    {
        if (AppTemplateRules.Placeholders(form).Problem is not null || AppTemplateRules.ValueProblem(_AnyText, value) is not null)
            Assert.Pass("refusé à l'enregistrement ou au lancement");
        var line = "WILCO_P_N=7; " + (shell.StartsWith("bash", StringComparison.Ordinal) ? "a=(1); " : "") + "( " + form + " ) >/dev/null 2>&1; ( " + form +
                   " >/dev/null 2>&1; echo \"N=$WILCO_P_N\" ) 2>/dev/null; echo REACHED";
        Assert.That(RunInShell(shell, line, value).Output, Does.Not.Contain("99999").And.EndWith("REACHED\n"), line);
    }

    [Test]
    public void InstallScript_WhenAnIndexIsCalculated_ShouldShowTheAssignment() =>
        Assert.That(RunInShell("bash", "WILCO_P_N=7; a=(1); [ -v {{x}} ]; echo \"N=$WILCO_P_N\"", "a[WILCO_P_N=99999]").Output, Is.EqualTo("N=99999\n"));

    /// <summary>
    ///     Two accepted values glued together by the author (<c>WILCO_</c> then <c>P_N=99999</c>) form an assignment: each parameter is
    ///     read-only, the attempt fails and the parameter keeps its value, in every shell.
    /// </summary>
    [Test]
    public void InstallScript_WhenTwoValuesJoinIntoAnAssignment_ShouldKeepTheParameter([ValueSource(nameof(_AllShells))] string shell)
    {
        var bash = shell.StartsWith("bash", StringComparison.Ordinal);
        var forms = (bash ? new[] { "a=(1); unset \"a[$k]\"", "echo $((k)) >/dev/null", "let \"$k\"", "declare -i d; d=\"$k\"" } : [])
            .Concat(["eval \"$k\"", "export \"$k\"", "unset WILCO_P_N"]);
        var line = "k={{a}}{{b}}; " + string.Concat(forms.Select(f => "( " + f + "; echo \"N=\"{{n}} ) 2>/dev/null; ")) + "echo END";
        var values = new Dictionary<string, string> { ["a"] = "WILCO_", ["b"] = "P_N=99999", ["n"] = "7" };
        // Played before the group: a missing shell ignores the test, which is not allowed inside Assert.Multiple.
        var output = RunInShell(shell, line, values).Output;
        Assert.Multiple(() =>
        {
            Assert.That(values.Values.Select(v => AppTemplateRules.ValueProblem(_AnyText, v)), Is.All.Null);
            Assert.That(output, Does.Not.Contain("99999").And.Not.Contain("N=\n").And.EndWith("END\n"), line);
        });
    }

    /// <summary>VM in Swedish: the script switches to LC_ALL=C.UTF-8, bash quotes the faulty end between straight quotes, masked entirely.</summary>
    [Test]
    public void MaskOutput_WhenTheVmSpeaksAnotherLanguage_ShouldStillHideTheShortEnd()
    {
        const string secret = "Xyz9@ab";
        var error = RunInShell("bash", "pw={{x}}; echo $(( pw ))", new Dictionary<string, string> { ["x"] = secret },
            new Dictionary<string, string> { ["LANG"] = "sv_SE.UTF-8", ["LANGUAGE"] = "sv", ["LC_ALL"] = "sv_SE.UTF-8" }).Error;
        Assert.Multiple(() =>
        {
            Assert.That(error, Does.Contain("error token is \"@ab\""));
            Assert.That(AppTemplateRules.MaskOutput(error, [secret]), Does.Not.Contain("@ab"));
        });
    }

    /// <summary>bash quotes the end of a faulty expression ("error token is "@ssw0rd""): no 4-character piece of the secret remains.</summary>
    [Test]
    public void MaskOutput_WhenBashQuotesPartOfASecretInAnError_ShouldHideEveryFragment()
    {
        const string secret = "p@ssw0rd";
        var error = RunInShell("bash", "echo $(( {{x}} ))", secret).Error;
        var masked = AppTemplateRules.MaskOutput(error, [secret]);
        Assert.Multiple(() =>
        {
            Assert.That(error, Does.Contain("error token is \"@ssw0rd"));
            Assert.That(Enumerable.Range(0, secret.Length - 3).Select(k => secret.Substring(k, 4)).Where(masked.Contains), Is.Empty, masked);
        });
    }

    [TestCase("error token is \"@ssw0rd\"", "error token is \"••••\"")]
    [TestCase("error token is \"@xy\"", "error token is \"••••\"")]
    [TestCase("error token is \"d\"", "error token is \"••••\"")]
    [TestCase("error token is \"+1\"", "error token is \"+1\"")]
    [TestCase("(le symbole erroné est « @xy »)", "(le symbole erroné est « •••• »)")]
    [TestCase("9f3a77c0: value too great for base", "••••: value too great for base")]
    [TestCase("ssw and word ok", "ssw and word ok")]
    [TestCase("ssw0 then p@ss", "•••• then ••••")]
    public void MaskOutput_WhenAFragmentOfASecretAppears_ShouldHideIt(string text, string expected) =>
        Assert.That(AppTemplateRules.MaskOutput(text, ["p@ssw0rd", "9f3a77c0", "abc", "abcdefg@xy"]), Is.EqualTo(expected));

    /// <summary>End of a secret shorter than 4 characters quoted alone by bash, when the author reads a secret back in arithmetic: masked entirely.</summary>
    [Test]
    public void MaskOutput_WhenBashQuotesAShortEndOfASecret_ShouldHideTheWholeToken()
    {
        const string secret = "Xyz9@ab";
        var error = RunInShell("bash", "pw={{x}}; echo $(( pw ))", secret).Error;
        var masked = AppTemplateRules.MaskOutput(error, [secret]);
        Assert.Multiple(() =>
        {
            Assert.That(error, Does.Contain("error token is \"@ab\""));
            Assert.That(masked, Does.Contain("error token is \"" + AppTemplateRules.Mask + "\"").And.Not.Contain("@ab"), masked);
        });
    }

    [TestCase("it's")]
    [TestCase("a\"b")]
    [TestCase("a\\b")]
    [TestCase("W\"ILCO_P_N\"=99999")]
    [TestCase("x;y")]
    [TestCase("a|b")]
    [TestCase("<x>")]
    [TestCase("(x)")]
    [TestCase("{x}")]
    [TestCase("a*")]
    [TestCase("a^b")]
    [TestCase("a\tb")]
    [TestCase("a\nb")]
    [TestCase("café")]
    [TestCase("$(id)")]
    [TestCase("`id`")]
    public void ValueProblem_WhenACharacterIsOutsideTheAllowedList_ShouldRefuseNamingTheParameter(string value) =>
        Assert.That(AppTemplateRules.ValueProblem(_AnyText, value), Is.EqualTo(string.Format(CultureInfo.InvariantCulture, Messages.AppTemplate_ValueCharacters, "x")));

    [Test]
    public void Problems_WhenAChoiceHoldsAQuote_ShouldRefuseAtSave() =>
        Assert.That(AppTemplateRules.Problems(Request("./install.sh {{mode}}", parameters: new AppTemplateParameter
            {
                Name = "mode", Type = AppParameterType.Choice, Choices = ["web", "W\"ILCO_P_N\"=1"]
            }), false, false),
            Does.Contain(string.Format(CultureInfo.InvariantCulture, Messages.AppTemplate_ValueCharacters, "mode")));

    [Test]
    public void InstallScript_WhenTheValueRuleIsBypassed_ShouldShowTheCanary() =>
        Assert.That(RunInShell("bash", "a=(1); unset 'a['{{x}}']'", "$(touch P)").Ran, Is.True);

    private static readonly string[] _OrdinaryLines =
        ["printf '%s|' {{x}}", "./missing-tool {{x}} 2>/dev/null; printf '%s|' {{x}}", "v={{x}}; printf '%s|' \"$v\"", "[ -n {{x}} ] && printf '%s|' {{x}}"];

    private static readonly string[] _OrdinaryValues =
        ["https://[2001:db8::1]:8443/app.tgz", "[2001:db8::1]", "/opt/my app/data", "1.2.3-rc1", "admin@example.org", "key=value", "a b", "~/app", "50%", "a+b,c:d"];

    [Test]
    public void InstallScript_WhenOrdinaryValues_ShouldPrintThemLiterallyInEveryShell([ValueSource(nameof(_AllShells))] string shell,
        [ValueSource(nameof(_OrdinaryLines))] string line, [ValueSource(nameof(_OrdinaryValues))] string value)
    {
        Assert.Multiple(() =>
        {
            Assert.That(AppTemplateRules.Placeholders(line).Problem, Is.Null);
            Assert.That(AppTemplateRules.ValueProblem(_AnyText, value), Is.Null);
        });
        Assert.That(RunInShell(shell, line, value).Output, Is.EqualTo(value + "|"), line);
    }

    /// <summary>Install script rendered for {{x}} = value, run by the shell in the working folder; standard output and presence of the witness P.</summary>
    private static (string Output, bool Ran, string Error) RunInShell(string shell, string line, string value) =>
        RunInShell(shell, line, new Dictionary<string, string> { ["x"] = value });

    private static (string Output, bool Ran, string Error) RunInShell(string shell, string line, IReadOnlyDictionary<string, string> values,
        IReadOnlyDictionary<string, string>? environment = null)
    {
        var words = shell.Split(' ');
        var program = new[] { "/usr/bin/" + words[0], "/bin/" + words[0] }.FirstOrDefault(File.Exists);
        if (program is null)
            Assert.Ignore(shell + " absent");
        var id = AppTemplateRules.NewWorkId();
        var work = AppTemplateRules.WorkDirectory(id);
        Directory.CreateDirectory(work);
        try
        {
            var script = AppTemplateRules.InstallScript(id, line, values);
            var start = new ProcessStartInfo(program) { RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true };
            foreach (var (name, setting) in environment ?? new Dictionary<string, string>())
                start.Environment[name] = setting;
            foreach (var argument in words[0] == "busybox" ? new[] { "sh", "-c", script } : [.. words.Skip(1), "-c", script])
                start.ArgumentList.Add(argument);
            using var process = Process.Start(start)!;
            process.StandardInput.Close();
            var error = process.StandardError.ReadToEndAsync();
            var output = process.StandardOutput.ReadToEnd();
            error.Wait();
            process.WaitForExit();
            return (output, File.Exists(Path.Combine(work, "P")), error.Result);
        }
        finally
        {
            Directory.Delete(work, true);
        }
    }

    [TestCase("printf '%s|' \"{{x}}\"")]
    [TestCase("printf '%s|' '{{x}}'")]
    [TestCase("echo \\{{x}}")]
    [TestCase("echo $'{{x}}'")]
    public void Placeholders_WhenTheReferenceWouldNotBeReadAsWritten_ShouldRefuse(string line) =>
        Assert.That(AppTemplateRules.Placeholders(line).Problem, Is.Not.Null);

    [Test]
    public void InstallScript_WhenBuilt_ShouldDefineEachValueFirstAndReferToIt()
    {
        var script = AppTemplateRules.InstallScript("ab12", "./i.sh {{port}} --v={{version}} {{port}}", new Dictionary<string, string> { ["port"] = "80", ["version"] = "it's" });
        Assert.That(script, Is.EqualTo("unset LANGUAGE; export LC_ALL=C.UTF-8; WILCO_P_PORT='80'; readonly WILCO_P_PORT; WILCO_P_VERSION='it'\\''s'; readonly WILCO_P_VERSION; cd '/tmp/wilco-app-ab12' && ./i.sh \"${WILCO_P_PORT}\" --v=\"${WILCO_P_VERSION}\" \"${WILCO_P_PORT}\""));
    }

    [Test]
    public void MaskSecrets_WhenTheSecretIsDefinedInTheScript_ShouldHideTheDefinition()
    {
        var script = AppTemplateRules.InstallScript("ab12", "./login {{jeton}}", new Dictionary<string, string> { ["jeton"] = "s3cr'et" });
        Assert.That(AppTemplateRules.MaskSecrets(script, ["s3cr'et"]), Is.EqualTo("unset LANGUAGE; export LC_ALL=C.UTF-8; WILCO_P_JETON=••••; readonly WILCO_P_JETON; cd '/tmp/wilco-app-ab12' && ./login \"${WILCO_P_JETON}\""));
    }

    [Test]
    public void Scripts_WhenBuilt_ShouldWorkInTheirFolderCheckTheShaAndCleanUp()
    {
        var sha = new string('b', 64);
        var download = AppTemplateRules.DownloadScript("abc", "https://example.org/a b.tgz", "a_b.tgz", sha, false);
        Assert.Multiple(() =>
        {
            Assert.That(AppTemplateRules.CheckScript("abc"), Does.Contain("mkdir -m 700 '/tmp/wilco-app-abc'"));
            Assert.That(download, Does.Contain("--proto =https").And.Contain("sha256sum -c -").And.Contain("'https://example.org/a b.tgz'"));
            Assert.That(AppTemplateRules.CleanupScript("abc"), Is.EqualTo("rm -rf '/tmp/wilco-app-abc'"));
            Assert.That(AppTemplateRules.RenderUrl("https://e.org/app-{{version}}.tgz", new Dictionary<string, string> { ["version"] = "1 2" }),
                Is.EqualTo("https://e.org/app-1%202.tgz"));
            Assert.That(AppTemplateRules.SafeFileName("https://e.org/x/../app;rm.tgz?x=1"), Is.EqualTo("app_rm.tgz"));
        });
    }

    [Test]
    public void MaskSecrets_WhenSecretInText_ShouldHideItRawAndQuoted() =>
        Assert.That(AppTemplateRules.MaskSecrets("login 's3cret' then s3cret", ["s3cret"]), Is.EqualTo("login •••• then ••••"));

    [Test]
    public void MaskSecrets_WhenSecretIsEncodedInAnUrl_ShouldHideItToo() =>
        Assert.That(AppTemplateRules.MaskSecrets(AppTemplateRules.RenderUrl("https://e.org/dl?t={{jeton}}", new Dictionary<string, string> { ["jeton"] = "a+b/c=" }), ["a+b/c="]),
            Is.EqualTo("https://e.org/dl?t=••••"));

    [Test]
    public void Render_WhenAPlaceholderFollowsABackslash_ShouldLeaveItAsWritten() =>
        Assert.That(AppTemplateRules.Render("echo \"\\{{x}}\" {{x}}", new Dictionary<string, string> { ["x"] = "$(id)" }), Is.EqualTo("echo \"\\{{x}}\" \"${WILCO_P_X}\""));

    [Test]
    public void DownloadScript_WhenHttpsOnly_ShouldRefuseAPlainRedirectWithCurlToo() =>
        Assert.That(AppTemplateRules.DownloadScript("abc", "https://example.org/a.tgz", "a.tgz", null, false), Does.Contain("--proto =https --proto-redir =https"));

    [Test]
    public void LinkToken_WhenNew_ShouldBeLongRandomAndHashed()
    {
        var a = AppTemplateRules.NewLinkToken();
        var b = AppTemplateRules.NewLinkToken();
        Assert.Multiple(() =>
        {
            Assert.That(AppTemplateRules.IsLinkToken(a), Is.True);
            Assert.That(a, Is.Not.EqualTo(b));
            Assert.That(AppTemplateRules.HashToken(a), Has.Length.EqualTo(64).And.Not.Contain(a));
            Assert.That(AppTemplateRules.IsLinkToken("../../etc/passwd"), Is.False);
        });
    }

    [TestCase(AppTemplateWhere.Labo, true, DatacenterProtection.Production, true)]
    [TestCase(AppTemplateWhere.Labo, false, DatacenterProtection.Test, false)]
    [TestCase(AppTemplateWhere.Test, false, DatacenterProtection.Test, true)]
    [TestCase(AppTemplateWhere.Test, false, DatacenterProtection.Production, false)]
    [TestCase(AppTemplateWhere.All, false, DatacenterProtection.Production, true)]
    public void AllowsPlace_WhenWhereIsSet_ShouldFollowIt(AppTemplateWhere where, bool laboVm, DatacenterProtection protection, bool expected) =>
        Assert.That(AppTemplateRules.AllowsPlace(where, laboVm, protection), Is.EqualTo(expected));

    [TestCase(AppSourceKind.Command, null, "", true)]
    [TestCase(AppSourceKind.Command, null, "git clone https://example.org/app.git", false)]
    [TestCase(AppSourceKind.Url, null, "", false)]
    [TestCase(AppSourceKind.Url, "0000000000000000000000000000000000000000000000000000000000000000", "", true)]
    [TestCase(AppSourceKind.ServerFile, null, "", true)]
    public void IsVerified_WhenNothingIsFetchedOrTheShaIsSet_ShouldNotWarn(AppSourceKind source, string? sha256, string sourceCommand, bool expected) =>
        Assert.That(AppTemplateRules.IsVerified(source, sha256, sourceCommand), Is.EqualTo(expected));

    [TestCase(2, 2, AppElsewhere.Labo)]
    [TestCase(1, 0, AppElsewhere.Test)]
    [TestCase(3, 1, AppElsewhere.Both)]
    public void ElsewhereKind_WhenTemplatesAreKeptAway_ShouldNameTheRealLimitOfTheirPlace(int elsewhere, int laboOnly, AppElsewhere expected) =>
        Assert.That(AppTemplateRules.ElsewhereKind(elsewhere, laboOnly), Is.EqualTo(expected));
    [TestCase("echo $'a\\'{{version}}'")]
    [TestCase("echo $'{{version}}'")]
    public void Placeholders_WhenInsideAnsiCQuotes_ShouldRefuse(string line) =>
        Assert.That(AppTemplateRules.Placeholders(line).Problem, Is.Not.Null);

    [TestCase("")]
    [TestCase("   ")]
    public void CommandSourceScript_WhenTheSourceLineIsEmpty_ShouldStayValidShell(string rendered) =>
        Assert.That(AppTemplateRules.CommandSourceScript("ab12", rendered, new Dictionary<string, string>()), Is.EqualTo("cd '/tmp/wilco-app-ab12'"));

    [Test]
    public void VersionParameter_WhenItsValueCanPassTheStoredLength_ShouldBeRefusedAtSaveAndAtLaunch()
    {
        var text = new AppTemplateParameter { Name = "version", Type = AppParameterType.Text, Pattern = "[a-z.]+" };
        var choice = new AppTemplateParameter { Name = "version", Type = AppParameterType.Choice, Choices = [new string('a', 65)] };
        var secret = new AppTemplateParameter { Name = "version", Type = AppParameterType.Secret };

        Assert.Multiple(() =>
        {
            Assert.That(AppTemplateRules.ValueProblem(text, new string('a', 65)), Is.Not.Null);
            Assert.That(AppTemplateRules.ValueProblem(text, new string('a', 64)), Is.Null);
            Assert.That(AppTemplateRules.Problems(Request("./i.sh {{version}}", parameters: [choice]), false, false), Is.Not.Empty);
            Assert.That(AppTemplateRules.Problems(Request("./i.sh {{version}}", parameters: [secret]), false, false), Is.Not.Empty);
        });
    }

    [Test]
    public void UrlFileName_WhenTheLastSegmentHoldsASecret_ShouldNeverCarryIt()
    {
        var values = new Dictionary<string, string> { ["jeton"] = "ab+cd", ["version"] = "2.0" };

        Assert.Multiple(() =>
        {
            Assert.That(AppTemplateRules.UrlFileName("https://example.org/dl/{{jeton}}", values, ["jeton"]), Is.EqualTo("app.bin"));
            Assert.That(AppTemplateRules.UrlFileName("https://example.org/dl/app-{{version}}.tgz?k={{jeton}}", values, ["jeton"]), Is.EqualTo("app-2.0.tgz"));
        });
    }

    [TestCase(5, "AppInstall_DownloadProxy")]
    [TestCase(6, "AppInstall_DownloadHost")]
    [TestCase(7, "AppInstall_DownloadConnect")]
    [TestCase(22, "AppInstall_DownloadHttp")]
    [TestCase(28, "AppInstall_DownloadTimeout")]
    [TestCase(35, "AppInstall_DownloadTls")]
    [TestCase(60, "AppInstall_DownloadTls")]
    [TestCase(104, "AppInstall_DownloadNetwork")]
    [TestCase(105, "AppInstall_DownloadTls")]
    [TestCase(108, "AppInstall_DownloadHttp")]
    [TestCase(1, null)]
    [TestCase(4, null)]
    [TestCase(8, null)]
    [TestCase(null, null)]
    public void DownloadFailure_WhenTheToolExitsWithAKnownCode_ShouldExplainThatCodeOnly(int? exitCode, string? key) =>
        Assert.That(AppTemplateRules.DownloadFailure(exitCode), Is.EqualTo(key is null ? null : typeof(Messages).GetProperty(key)!.GetValue(null)));

    /// <summary>An address that holds a secret: given to curl or wget on their standard input, never among their arguments.</summary>
    [TestCase(true)]
    [TestCase(false)]
    public void DownloadScriptOfSecret_WhenRun_ShouldGiveTheAddressOnTheStandardInputOnly(bool curl)
    {
        if (!File.Exists("/bin/sh"))
            Assert.Ignore("/bin/sh absent");
        const string url = "https://example.org/a?t=S3cret";
        var script = AppTemplateRules.DownloadScriptOfSecret("ab12", url, "a", null, false);
        var fake = $"command() {{ return {(curl ? 0 : 1)}; }}; curl() {{ echo \"args $*\"; cat; }}; wget() {{ echo \"args $*\"; cat; }}; cd() {{ :; }}; " + script;
        using var process = Process.Start(new ProcessStartInfo("/bin/sh", ["-c", fake]) { RedirectStandardOutput = true })!;
        var lines = process.StandardOutput.ReadToEnd().TrimEnd().Split('\n');
        process.WaitForExit();
        Assert.Multiple(() =>
        {
            Assert.That(process.ExitCode, Is.Zero);
            Assert.That(lines[0], Does.StartWith("args ").And.Not.Contain("S3cret"));
            Assert.That(lines[1], Is.EqualTo(curl ? $"url = \"{url}\"" : url));
        });
    }

    [Test]
    public void UrlHasSecret_WhenRendered_ShouldTellOnlyAnAddressBuiltWithASecret()
    {
        var values = new Dictionary<string, string> { ["jeton"] = "abc", ["version"] = "1" };
        Assert.Multiple(() =>
        {
            Assert.That(AppTemplateRules.UrlHasSecret("https://e.org/a?t={{jeton}}", values, ["jeton"]), Is.True);
            Assert.That(AppTemplateRules.UrlHasSecret("https://e.org/a-{{version}}", values, ["jeton"]), Is.False);
        });
    }

    [TestCase("https://e.org/a", "./i.sh", AppSourceKind.Url, true)]
    [TestCase("https://autre.org/a", "./i.sh", AppSourceKind.Url, false)]
    [TestCase("https://e.org/a", "./autre.sh", AppSourceKind.Url, false)]
    [TestCase("https://e.org/a", "./i.sh", AppSourceKind.Command, false)]
    public void KeepsSecrets_WhenTheSourceOrACommandChanged_ShouldForgetThem(string url, string install, AppSourceKind source, bool kept) =>
        Assert.That(AppTemplateRules.KeepsSecrets(AppSourceKind.Url, "https://e.org/a", null, "./i.sh",
            new AppTemplateSaveRequest { Name = "x", Source = source, Url = url, InstallCommand = install }), Is.EqualTo(kept));

    [Test]
    public void DownloadScript_WhenWgetFails_ShouldShiftItsExitCode()
    {
        if (!File.Exists("/bin/sh"))
            Assert.Ignore("/bin/sh absent");
        var script = AppTemplateRules.DownloadScript("ab12", "https://example.org/a", "a", null, false);
        var fake = "command() { return 1; }; wget() { return 5; }; cd() { :; }; " + script;
        using var process = Process.Start(new ProcessStartInfo("/bin/sh", ["-c", fake]))!;
        process.WaitForExit();
        Assert.That(process.ExitCode, Is.EqualTo(AppTemplateRules.WgetExitOffset + 5));
    }

    [Test]
    public void Secrets_WhenTwoSecretParametersShareAName_ShouldReportAProblemNotThrow()
    {
        var rows = new[] { ("token", "a"), ("token", " b"), ("", "c"), (" ", "d") };
        IReadOnlyDictionary<string, string>? secrets = null;

        Assert.DoesNotThrow(() => secrets = AppTemplateRules.SecretValues(rows));
        var twin = new AppTemplateParameter { Name = "token", Type = AppParameterType.Secret };
        var problems = AppTemplateRules.Problems(Request("true", parameters: [twin, twin]), true, true);

        Assert.Multiple(() =>
        {
            Assert.That(secrets!["token"], Is.EqualTo(" b"), "la dernière saisie gagne");
            Assert.That(secrets.Keys, Is.EquivalentTo(new[] { "token", "" }), "noms vides regroupés aussi");
            Assert.That(problems, Is.Not.Empty, "le doublon est dit, Enregistrer reste grisé");
        });
    }
}
