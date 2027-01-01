using System.Buffers;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Entities.Models;
using Entities.Resources;
using Entities.Validation;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>
///     Pure core of application templates: shape of a template (key, lines, parameters, source), position of the <c>{{nom}}</c> (never inside
///     quotes), validation of a value by its type, rendering of the lines (each value in single quotes: a single word for the shell),
///     lines of the steps run in the VM, masking of secrets, token of the single-use link. Shared by the editor and the API (which revalidates).
/// </summary>
public static partial class AppTemplateRules
{
    public const int MaxNameLength = 64;
    public const int MaxDescriptionLength = 300;
    public const int MaxParameters = 8;
    public const int MaxLineBytes = 8 * 1024;
    public const int MaxTextValue = 200;
    public const int MaxUrlLength = 2000;

    /// <summary>Parameter whose value is the version kept in the installation history (64 characters at most).</summary>
    public const string VersionParameter = "version";

    public const int MaxVersionLength = 64;

    /// <summary>Reserved name: path of the uploaded or downloaded file in the working folder.</summary>
    public const string FileParameter = "fichier";

    /// <summary>Mask of a secret in the log, the audit and the output.</summary>
    public const string Mask = "••••";

    /// <summary>Prefix of the working folder in the VM (<c>/tmp/wilco-app-&lt;id&gt;</c>), deleted at the end.</summary>
    public const string WorkPrefix = "/tmp/wilco-app-";

    /// <summary>Exit codes of the Checks step: tool missing in the VM.</summary>
    public const int MissingSha256Exit = 41;

    public const int MissingDownloaderExit = 42;

    [GeneratedRegex("^[a-z0-9-]{2,40}$")]
    private static partial Regex KeyRegex();

    [GeneratedRegex("^[a-z][a-z0-9_]{0,31}$")]
    private static partial Regex NameRegex();

    [GeneratedRegex("^[0-9A-Za-z][0-9A-Za-z._+-]{0,63}$")]
    private static partial Regex VersionRegex();

    [GeneratedRegex("^(?=.{1,253}$)([A-Za-z0-9]([A-Za-z0-9-]{0,61}[A-Za-z0-9])?)(\\.[A-Za-z0-9]([A-Za-z0-9-]{0,61}[A-Za-z0-9])?)*$")]
    private static partial Regex DomainRegex();

    [GeneratedRegex("^[0-9a-f]{64}$")]
    private static partial Regex Sha256Regex();

    [GeneratedRegex("^[A-Za-z0-9_-]{43}$")]
    private static partial Regex TokenRegex();

    // Letters, digits and accents of all scripts: the name is always quoted in the shell scripts; separators, control and hidden characters (U+200B, U+202E) become "_".
    [GeneratedRegex(@"[^\p{L}\p{N}\p{M}._-]")]
    private static partial Regex UnsafeFileChars();

    public static bool IsKey(string? key) => key is not null && KeyRegex().IsMatch(key);

    public static bool IsSha256(string? value) => value is not null && Sha256Regex().IsMatch(value);

    /// <summary>
    ///     Safe source without a SHA-256 to verify: file uploaded to the server, or nothing to fetch (empty "command" source: only the
    ///     install command runs); an address is safe with a valid SHA-256.
    /// </summary>
    public static bool IsVerified(AppSourceKind source, string? sha256, string? sourceCommand) =>
        source == AppSourceKind.ServerFile || (source == AppSourceKind.Command && string.IsNullOrWhiteSpace(sourceCommand)) || IsSha256(sha256);

    /// <summary>
    ///     Names of the <c>{{nom}}</c> of a line, in order; or the reason for the refusal: a <c>{{</c> inside single quotes, double quotes or
    ///     <c>$'texte'</c> (the reference would not be read there as intended), not properly closed, or a malformed name; a <c>{{</c> in a context
    ///     where bash re-reads the value as an expression: <c>$(( ))</c>, <c>(( ))</c>, <c>$[ ]</c>, <c>[[ ]]</c>, index <c>a[ ]</c>,
    ///     <c>${x:n}</c>, after <c>let</c> or <c>declare -i</c>. <see cref="Render" /> never puts a value in the script text;
    ///     this check gives a readable message, the guarantee comes from <see cref="ValueProblem" />, which refuses any value with <c>$</c> or <c>`</c>.
    /// </summary>
    public static (IReadOnlyList<string> Names, string? Problem) Placeholders(string? line)
    {
        var names = new List<string>();
        if (string.IsNullOrEmpty(line))
            return (names, null);
        // Backslash before "{{": the quote parsing would skip it, the rendering would not; never allowed (Render leaves it as is).
        if (line.IndexOf("\\{{", StringComparison.Ordinal) is var escaped and >= 0)
            return (names, F(Messages.AppTemplate_PlaceholderEscaped, NameAt(line, escaped + 1)));
        // Start of let or declare -i: any parameter placed after it is evaluated by bash.
        var integer = IntegerStart(line);
        // Position of the "{{" that follows a "$" outside quotes: bash reads `$"texte"` as a translated string, dash and busybox keep the "$".
        var dollar = -1;
        // Contexts open outside quotes: A (( )), E $[ ], T [[ ]], S index [ ], O ${x:n} (evaluated by bash); p ( ), B ${ }.
        var open = new Stack<char>();
        var quote = '\0';
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (quote == '\'')
            {
                if (c == '\'')
                    quote = '\0';
                else if (c == '{' && At(line, i, "{{"))
                    return (names, F(Messages.AppTemplate_PlaceholderQuoted, NameAt(line, i)));
                else
                    QuotedBracket(c, open);
                continue;
            }

            // Shell $'texte' quotes: the backslash escapes the next character there, single quote included.
            if (quote == '$')
            {
                if (c == '\\')
                    i++;
                else if (c == '\'')
                    quote = '\0';
                else if (c == '{' && At(line, i, "{{"))
                    return (names, F(Messages.AppTemplate_PlaceholderQuoted, NameAt(line, i)));
                else
                    QuotedBracket(c, open);
                continue;
            }

            if (c == '\\')
            {
                if (++i < line.Length)
                    QuotedBracket(line[i], open);
                continue;
            }

            if (quote == '"')
            {
                if (c == '"')
                    quote = '\0';
                else if (c == '{' && At(line, i, "{{"))
                    return (names, F(Messages.AppTemplate_PlaceholderQuoted, NameAt(line, i)));
                // Inside double quotes, bash still evaluates $(( )), $[ ], ${x:n} and an index.
                else if (c == '$' || (c == ')' && At(line, i, "))")) || c == '}')
                    Context(line, ref i, open);
                else
                    QuotedBracket(c, open);
                continue;
            }

            if (c == '$' && At(line, i, "$'"))
            {
                quote = '$';
                i++;
                continue;
            }

            if (c is '\'' or '"')
            {
                quote = c;
                continue;
            }

            if (c == '$' && At(line, i, "${{"))
                dollar = i + 1;
            if (Context(line, ref i, open))
                continue;
            if (c != '{' || !At(line, i, "{{"))
                continue;
            if (i > integer || open.Any(k => k is 'A' or 'E' or 'T' or 'S' or 'O'))
                return (names, F(Messages.AppTemplate_PlaceholderCalculation, NameAt(line, i)));
            if (dollar == i)
                return (names, F(Messages.AppTemplate_PlaceholderDollar, NameAt(line, i)));
            var end = line.IndexOf("}}", i + 2, StringComparison.Ordinal);
            if (end < 0)
                return (names, Messages.AppTemplate_PlaceholderOpen);
            var name = line[(i + 2)..end].Trim();
            if (!NameRegex().IsMatch(name))
                return (names, F(Messages.AppTemplate_PlaceholderName, name));
            names.Add(name);
            i = end + 1;
        }

        return (names, null);

        // "[" inside quotes or after a backslash: bash can still read it as an index (unset 'a['{{x}}']').
        static void QuotedBracket(char c, Stack<char> open)
        {
            if (c == '[')
                open.Push('S');
            else if (c == ']' && open.TryPeek(out var top) && top == 'S')
                open.Pop();
        }

        // Words of the line read like bash, without quotes or backslashes ("let", $"let", l\et, declare -'i'), a space kept within a word
        // becoming "_"; position of the first let or declare -i (typeset, local, export, readonly), length of the line otherwise.
        static int IntegerStart(string text)
        {
            var words = new List<(int Start, string Word)>();
            var word = new StringBuilder();
            var start = -1;
            var inside = '\0';
            for (var i = 0; i <= text.Length; i++)
            {
                var c = i < text.Length ? text[i] : ' ';
                if (inside == '\0' && (char.IsWhiteSpace(c) || c is ';' or '|' or '&' or '(' or ')' or '<' or '>' or '`' or '{' or '}' or '!'))
                {
                    if (start >= 0)
                        words.Add((start, word.ToString()));
                    word.Clear();
                    start = -1;
                    continue;
                }

                if (start < 0)
                    start = i;
                if (inside == '\0' && c == '$' && At(text, i, "$'"))
                {
                    inside = '$';
                    i++;
                    continue;
                }

                // $"texte": translated string, read by bash as "texte" ($"let" gives let).
                if (inside == '\0' && c == '$' && At(text, i, "$\""))
                {
                    inside = '"';
                    i++;
                    continue;
                }

                if (inside == '\0' && c is '\'' or '"')
                    inside = c;
                else if (inside == c || (inside == '$' && c == '\''))
                    inside = '\0';
                else if (c == '\\' && inside != '\'' && i + 1 < text.Length)
                    word.Append(Separator(text[++i]));
                else
                    word.Append(Separator(c));
            }

            var joined = string.Join(' ', words.Select(w => w.Word)) + " ";
            var at = 0;
            foreach (var (first, read) in words)
            {
                if (IntegerCommandRegex().IsMatch(joined, at))
                    return first;
                at += read.Length + 1;
            }

            return text.Length;

            static char Separator(char c) => char.IsWhiteSpace(c) ? '_' : c;
        }

        static bool At(string text, int index, string what) => string.CompareOrdinal(text, index, what, 0, what.Length) == 0;

        // Opens or closes a context at the character at index (advances index on a two or three character token); true if the character was one.
        static bool Context(string text, ref int index, Stack<char> open)
        {
            var top = open.TryPeek(out var t) ? t : '\0';
            switch (text[index])
            {
                case '$' when At(text, index, "$(("):
                    open.Push('A');
                    index += 2;
                    return true;
                case '$' when At(text, index, "$["):
                    open.Push('E');
                    index++;
                    return true;
                // "${{x}}": refused further down (PlaceholderDollar), the parameter follows.
                case '$' when At(text, index, "${") && !At(text, index + 1, "{{"):
                    open.Push(OffsetAt(text, index + 2) ? 'O' : 'B');
                    index++;
                    return true;
                case '(':
                    open.Push(At(text, index, "((") ? 'A' : 'p');
                    index += open.Peek() == 'A' ? 1 : 0;
                    return true;
                case ')' when top == 'A' && At(text, index, "))"):
                    open.Pop();
                    index++;
                    return true;
                case ')' when top == 'p':
                case ']' when top is 'S' or 'E':
                case '}' when top is 'O' or 'B':
                    open.Pop();
                    return true;
                case '[' when At(text, index, "[["):
                    open.Push('T');
                    index++;
                    return true;
                // "[" followed by a blank: the test command, which does not evaluate; otherwise an index or a pattern.
                case '[' when top == 'B' || (index + 1 < text.Length && !char.IsWhiteSpace(text[index + 1])):
                    open.Push('S');
                    return true;
                case ']' when top == 'T' && At(text, index, "]]"):
                    open.Pop();
                    index++;
                    return true;
                // A "[" never closed within its word (literal glob): the blank or operator that ends the word closes it; not inside ${ } nor an
                // evaluation, where the index continues after the blank (${a[1 + x]}).
                case ' ' or '\t' or ';' or '&' or '|' or '<' or '>' when top == 'S' && open.FirstOrDefault(k => k != 'S') is not ('B' or 'O' or 'A' or 'E' or 'T'):
                    while (open.TryPeek(out var s) && s == 'S')
                        open.Pop();
                    return true;
                default:
                    return false;
            }
        }

        // ${nom:n} or ${nom: -n}: evaluated offset and length; ${nom:-x}, ${nom:=x}, ${nom:?x}, ${nom:+x} are not.
        static bool OffsetAt(string text, int index)
        {
            var k = index;
            if (k < text.Length && (char.IsAsciiLetter(text[k]) || text[k] == '_'))
                while (k < text.Length && (char.IsAsciiLetterOrDigit(text[k]) || text[k] == '_'))
                    k++;
            else if (k < text.Length && "0123456789@*#?$!-".Contains(text[k], StringComparison.Ordinal))
                k++;
            return k > index && k + 1 < text.Length && text[k] == ':' && !"-=?+".Contains(text[k + 1], StringComparison.Ordinal);
        }

        static string NameAt(string text, int index)
        {
            var end = text.IndexOf("}}", index + 2, StringComparison.Ordinal);
            return end < 0 ? text[index..] : text[index..(end + 2)];
        }
    }

    /// <summary>
    ///     Values of the secrets entered, by parameter name (without surrounding spaces). Two rows with the same name do not raise an exception:
    ///     the last one entered wins, and <see cref="Problems" /> reports the duplicate.
    /// </summary>
    public static IReadOnlyDictionary<string, string> SecretValues(IEnumerable<(string Name, string Value)> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, value) in rows)
            values[name.Trim()] = value;
        return values;
    }

    /// <summary>Reasons for refusing a template, empty if it can be saved. <paramref name="hasFile" />: a file is already on the server.</summary>
    public static IReadOnlyList<string> Problems(AppTemplateSaveRequest request, bool hasFile, bool httpAllowed)
    {
        ArgumentNullException.ThrowIfNull(request);
        var problems = new List<string>();
        if (!IsKey(request.Key))
            problems.Add(Messages.AppTemplate_KeyInvalid);
        if (string.IsNullOrWhiteSpace(request.Name) || request.Name.Length > MaxNameLength)
            problems.Add(F(Messages.AppTemplate_NameInvalid, MaxNameLength));
        else if (HiddenCharacters.In(request.Name))
            problems.Add(F(Messages.AppTemplate_TextHidden, Messages.AppTemplate_Field_Name));
        if ((request.Description ?? "").Length > MaxDescriptionLength)
            problems.Add(F(Messages.AppTemplate_DescriptionTooLong, MaxDescriptionLength));
        else if ((request.Description ?? "").Any(c => c is not ('\r' or '\n' or '\t') && HiddenCharacters.Is(c)))
            problems.Add(F(Messages.AppTemplate_TextHidden, Messages.AppTemplate_Field_Description));
        if (request.Parameters.Count > MaxParameters)
            problems.Add(F(Messages.AppTemplate_TooManyParameters, MaxParameters));

        var declared = new HashSet<string>(StringComparer.Ordinal);
        foreach (var parameter in request.Parameters)
        {
            if (!NameRegex().IsMatch(parameter.Name) || parameter.Name == FileParameter || !declared.Add(parameter.Name))
                problems.Add(F(Messages.AppTemplate_ParameterName, parameter.Name));
            else if (ParameterProblem(parameter) is { } problem)
                problems.Add(problem);
        }

        var known = new HashSet<string>(declared, StringComparer.Ordinal);
        if (request.Source != AppSourceKind.Command)
            known.Add(FileParameter);
        if (string.IsNullOrWhiteSpace(request.InstallCommand))
            problems.Add(Messages.AppTemplate_InstallEmpty);
        LineProblems(Messages.AppTemplate_Field_Install, request.InstallCommand, known, problems);

        switch (request.Source)
        {
            case AppSourceKind.Command:
                LineProblems(Messages.AppTemplate_Field_Source, request.SourceCommand, declared, problems);
                break;
            case AppSourceKind.Url:
                if (UrlProblem(request.Url, request.Sha256, httpAllowed, declared) is { } urlProblem)
                    problems.Add(urlProblem);
                break;
            case AppSourceKind.ServerFile:
                if (!hasFile)
                    problems.Add(Messages.AppTemplate_FileMissing);
                break;
        }

        if (!string.IsNullOrEmpty(request.Sha256) && !IsSha256(request.Sha256))
            problems.Add(Messages.AppTemplate_Sha256Invalid);
        return problems;
    }

    private static void LineProblems(string field, string? line, IReadOnlySet<string> known, List<string> problems)
    {
        if (Encoding.UTF8.GetByteCount(line ?? "") > MaxLineBytes)
            problems.Add(F(Messages.AppTemplate_LineTooLong, field, MaxLineBytes));
        if (HasControl(line, allowTab: true))
            problems.Add(F(Messages.AppTemplate_LineControl, field));
        else if ((line ?? "").Any(HiddenCharacters.Is))
            problems.Add(F(Messages.AppTemplate_TextHidden, field));
        var (names, problem) = Placeholders(line);
        if (problem is not null)
            problems.Add($"{field} : {problem}");
        foreach (var name in names.Where(n => !known.Contains(n)).Distinct(StringComparer.Ordinal))
            problems.Add(F(Messages.AppTemplate_PlaceholderUnknown, field, name));
    }

    private static string? UrlProblem(string? url, string? sha256, bool httpAllowed, IReadOnlySet<string> declared)
    {
        if (string.IsNullOrWhiteSpace(url) || url.Length > MaxUrlLength || HasControl(url, allowTab: false) || url.Any(HiddenCharacters.Is) || url.Contains(' ', StringComparison.Ordinal))
            return Messages.AppTemplate_UrlInvalid;
        var probe = PlaceholderRegex().Replace(url, "x");
        if (!Uri.TryCreate(probe, UriKind.Absolute, out var uri) || string.IsNullOrEmpty(uri.Host))
            return Messages.AppTemplate_UrlInvalid;
        // It would be shown to whoever reads the template, its installations and the audit.
        if (uri.UserInfo.Length > 0)
            return Messages.AppTemplate_UrlAccount;
        if (uri.Scheme == Uri.UriSchemeHttp ? !httpAllowed : uri.Scheme != Uri.UriSchemeHttps)
            return Messages.AppTemplate_UrlHttps;
        if (uri.Scheme == Uri.UriSchemeHttp && !IsSha256(sha256))
            return Messages.AppTemplate_UrlHttpNeedsSha;
        foreach (Match m in PlaceholderRegex().Matches(url))
        {
            if (!declared.Contains(m.Groups[1].Value.Trim()))
                return F(Messages.AppTemplate_PlaceholderUnknown, "URL", m.Groups[1].Value.Trim());
        }

        return null;
    }

    [GeneratedRegex(@"\{\{([^{}]*)\}\}")]
    private static partial Regex PlaceholderRegex();

    /// <summary>Parameter of a command line: never rendered behind a backslash (refused on save).</summary>
    [GeneratedRegex(@"(?<!\\)\{\{([^{}]*)\}\}")]
    private static partial Regex ShellPlaceholderRegex();

    /// <summary>Bash command that evaluates its arguments: <c>let</c>, or <c>declare</c>, <c>typeset</c>, <c>local</c>, <c>export</c>, <c>readonly</c> with the <c>-i</c> option.</summary>
    [GeneratedRegex(@"\G(?<![\w./-])\\?(let\s|(declare|typeset|local|export|readonly)\s+(-\w+\s+)*-\w*i)")]
    private static partial Regex IntegerCommandRegex();

    [GeneratedRegex("^-?[0-9]{1,18}$")]
    private static partial Regex IntegerRegex();

    private static string? ParameterProblem(AppTemplateParameter parameter)
    {
        switch (parameter.Type)
        {
            case AppParameterType.Choice when parameter.Choices.Count == 0 || parameter.Choices.Any(c => string.IsNullOrEmpty(c) || c.Length > MaxTextValue || HasControl(c, false) || c.Any(HiddenCharacters.Is)):
                return F(Messages.AppTemplate_ParameterChoices, parameter.Name);
            case AppParameterType.Integer when parameter is { Min: { } min, Max: { } max } && min > max:
                return F(Messages.AppTemplate_ParameterRange, parameter.Name);
            case AppParameterType.Text when string.IsNullOrEmpty(parameter.Pattern) || parameter.Pattern.Length > MaxTextValue || !IsRegex(parameter.Pattern):
                return F(Messages.AppTemplate_ParameterPattern, parameter.Name);
            case AppParameterType.Secret when !string.IsNullOrEmpty(parameter.Default):
                return F(Messages.AppTemplate_SecretDefault, parameter.Name);
            case AppParameterType.Secret when parameter.Name == VersionParameter:
                return Messages.AppTemplate_VersionSecret;
            case AppParameterType.Choice when parameter.Choices.Any(HasForbiddenCharacter):
                return F(Messages.AppTemplate_ValueCharacters, parameter.Name);
            case AppParameterType.Choice when parameter.Choices.Any(HasName):
                return F(Messages.AppTemplate_ValueName, parameter.Name);
            case AppParameterType.Choice when parameter.Name == VersionParameter && parameter.Choices.Any(c => c.Length > MaxVersionLength):
                return F(Messages.AppTemplate_ValueVersionLength, parameter.Name, MaxVersionLength);
        }

        return parameter.Type != AppParameterType.Secret && !string.IsNullOrEmpty(parameter.Default) && ValueProblem(parameter, parameter.Default) is { } problem
            ? problem
            : null;
    }

    private static bool IsRegex(string pattern)
    {
        try
        {
            _ = new Regex(pattern, RegexOptions.None, TimeSpan.FromMilliseconds(100));
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    /// <summary>
    ///     Only characters of a value given at launch: ASCII letters, digits, space, <c>. _ : / @ % + = , ~ - ? &amp; # !</c>, and
    ///     <c>[ ]</c>, which <see cref="HasName" /> limits to an IPv6 address. Without <c>$</c> or <c>`</c>, no re-read by bash runs anything
    ///     (<c>? &amp; # !</c> are only arithmetic operators there); without a quote or backslash, no re-read writes a split name
    ///     (<c>W"ILCO_P_N"=1</c> gives <c>WILCO_P_N</c>).
    /// </summary>
    private static readonly SearchValues<char> _ValueCharacters =
        SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789 ._:/@%+=,~-?&#![]");

    private static bool HasForbiddenCharacter(string value) => value.AsSpan().IndexOfAnyExcept(_ValueCharacters) >= 0;

    /// <summary>
    ///     "[", "]" or the variable prefix: bash re-reads a name or an index as an arithmetic expression, which can write a variable
    ///     (<c>a[WILCO_P_N=99999]</c>) or quote a secret in its error. Only exception: an IPv6 address in brackets, alone or in
    ///     a URL (<c>https://[2001:db8::1]:8443/app.tgz</c>), which an evaluation refuses at the ":" following the scheme, without writing anything;
    ///     its zone (<c>[fe80::1%eth0]</c>) only after a ":", where the evaluation has already stopped. Also the name <c>_</c> alone: bash stores
    ///     there the last argument of the previous command, sometimes a secret, which an expression by the author would read
    ///     (<c>v={{x}}; ./setup {{pass}}; echo $((v+1))</c>).
    /// </summary>
    private static bool HasName(string value) =>
        value.Contains(VariablePrefix, StringComparison.Ordinal) || LoneUnderscoreRegex().IsMatch(value)
        || (value.AsSpan().IndexOfAny('[', ']') >= 0 && !BracketedAddressRegex().IsMatch(value));

    [GeneratedRegex("(?<![A-Za-z0-9_])_(?![A-Za-z0-9_])")]
    private static partial Regex LoneUnderscoreRegex();

    [GeneratedRegex(@"^(?:[a-z][a-z0-9]*(?:\+[a-z][a-z0-9]*)?://\[(?:[0-9A-Fa-f:.]+|[0-9A-Fa-f.]*:[0-9A-Fa-f:.]*%[A-Za-z0-9._-]+)\](?::[0-9]{1,5})?(?:/[^\[\]]*)?|\[(?:[0-9A-Fa-f:.]+|[0-9A-Fa-f.]*:[0-9A-Fa-f:.]*%[A-Za-z0-9._-]+)\](?::[0-9]{1,5})?)$")]
    private static partial Regex BracketedAddressRegex();

    private static bool HasControl(string? text, bool allowTab) => text is not null && text.Any(c => char.IsControl(c) && !(allowTab && c == '\t'));

    /// <summary>Reason for refusing a value for this parameter, null if it passes. Any character outside <see cref="_ValueCharacters" /> is refused for every type.</summary>
    public static string? ValueProblem(AppTemplateParameter parameter, string? value)
    {
        ArgumentNullException.ThrowIfNull(parameter);
        if (string.IsNullOrEmpty(value))
            return F(Messages.AppTemplate_ValueMissing, parameter.Name);
        if (HasForbiddenCharacter(value))
            return F(Messages.AppTemplate_ValueCharacters, parameter.Name);
        if (HasName(value))
            return F(Messages.AppTemplate_ValueName, parameter.Name);
        if (parameter.Name == VersionParameter && value.Length > MaxVersionLength)
            return F(Messages.AppTemplate_ValueVersionLength, parameter.Name, MaxVersionLength);
        return parameter.Type switch
        {
            AppParameterType.Version when !VersionRegex().IsMatch(value) => F(Messages.AppTemplate_ValueVersion, parameter.Name),
            AppParameterType.Port when !int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var port) || port is < 1 or > 65535
                => F(Messages.AppTemplate_ValuePort, parameter.Name),
            AppParameterType.Domain when !DomainRegex().IsMatch(value) => F(Messages.AppTemplate_ValueDomain, parameter.Name),
            AppParameterType.Integer when !IntegerRegex().IsMatch(value) || !long.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n)
                                          || (parameter.Min is { } min && n < min) || (parameter.Max is { } max && n > max)
                => F(Messages.AppTemplate_ValueInteger, parameter.Name, parameter.Min?.ToString(CultureInfo.InvariantCulture) ?? "-", parameter.Max?.ToString(CultureInfo.InvariantCulture) ?? "-"),
            AppParameterType.Choice when !parameter.Choices.Contains(value, StringComparer.Ordinal) => F(Messages.AppTemplate_ValueChoice, parameter.Name),
            AppParameterType.Text when value.Length > MaxTextValue || !MatchesPattern(parameter.Pattern, value) => F(Messages.AppTemplate_ValueText, parameter.Name),
            _ => null
        };
    }

    private static bool MatchesPattern(string? pattern, string value)
    {
        if (string.IsNullOrEmpty(pattern))
            return false;
        try
        {
            return Regex.IsMatch(value, $"^(?:{pattern})$", RegexOptions.None, TimeSpan.FromMilliseconds(100));
        }
        catch (Exception e) when (e is ArgumentException or RegexMatchTimeoutException)
        {
            return false;
        }
    }

    /// <summary>
    ///     Values of a launch: those given (default otherwise), each validated; secrets come from {app}, never from the request.
    ///     Returns the values, or the reasons for the refusal.
    /// </summary>
    public static (IReadOnlyDictionary<string, string> Values, IReadOnlyList<string> Problems) Resolve(IReadOnlyList<AppTemplateParameter> parameters,
        IReadOnlyDictionary<string, string>? given, IReadOnlyDictionary<string, string> secrets)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        ArgumentNullException.ThrowIfNull(secrets);
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        var problems = new List<string>();
        foreach (var unknown in (given?.Keys ?? []).Where(k => parameters.All(p => p.Name != k || p.Type == AppParameterType.Secret)))
            problems.Add(F(Messages.AppTemplate_ValueUnknown, unknown));
        foreach (var parameter in parameters)
        {
            if (parameter.Type == AppParameterType.Secret)
            {
                if (secrets.TryGetValue(parameter.Name, out var secret) && secret.Length > 0)
                    values[parameter.Name] = secret;
                else
                    problems.Add(F(Messages.AppTemplate_SecretMissing, parameter.Name));
                continue;
            }

            var value = given?.GetValueOrDefault(parameter.Name) is { Length: > 0 } v ? v : parameter.Default;
            if (ValueProblem(parameter, value) is { } problem)
                problems.Add(problem);
            else
                values[parameter.Name] = value!;
        }

        return (values, problems);
    }

    /// <summary>Value in single quotes (<c>'</c> becomes <c>'\''</c>): always a single word for the shell.</summary>
    public static string Quote(string value) => "'" + (value ?? "").Replace("'", "'\\''", StringComparison.Ordinal) + "'";

    /// <summary>Prefix of the shell variables that carry the values (<c>{{port}}</c> becomes <c>"${WILCO_P_PORT}"</c>).</summary>
    public const string VariablePrefix = "WILCO_P_";

    /// <summary>Shell variable of a parameter: name in uppercase (letters, digits, underscores only).</summary>
    public static string Variable(string name) => VariablePrefix + (name ?? "").ToUpperInvariant();

    /// <summary>
    ///     Rendered line: each <c>{{nom}}</c> replaced with the reference <c>"${WILCO_P_NOM}"</c>, never with its value. dash, bash and busybox
    ///     do not re-read the result of an expansion as a command. bash re-reads it as an expression in an evaluation or a variable
    ///     name (including <c>unset 'a['{{x}}']'</c>, where it re-reads the word without its quotes), where <c>a[$(id)]</c> would run <c>id</c>:
    ///     without <c>$</c> or <c>`</c>, refused by <see cref="ValueProblem" />, no re-read runs anything. What remains is author code that itself
    ///     re-reads the value as code: <c>eval</c>, <c>trap</c>, <c>sh -c</c>, <c>${v@P}</c>.
    /// </summary>
    public static string Render(string line, IReadOnlyDictionary<string, string> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        return ShellPlaceholderRegex().Replace(line ?? "", m => values.ContainsKey(m.Groups[1].Value.Trim()) ? $"\"${{{Variable(m.Groups[1].Value.Trim())}}}\"" : m.Value);
    }

    /// <summary>
    ///     Definitions at the top of the script, one per parameter of the line: <c>WILCO_P_NOM='valeur'</c> in POSIX single quotes (read the same
    ///     way by dash, bash and busybox sh), then <c>readonly WILCO_P_NOM</c>: no form of the line, no value or sequence of values can
    ///     rewrite a parameter (the attempt fails; in an evaluation, bash stops the script).
    /// </summary>
    public static string Variables(string? line, IReadOnlyDictionary<string, string> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        var names = ShellPlaceholderRegex().Matches(line ?? "").Select(m => m.Groups[1].Value.Trim()).Where(values.ContainsKey).Distinct(StringComparer.Ordinal);
        return string.Concat(names.Select(n => $"{Variable(n)}={Quote(values[n])}; readonly {Variable(n)}; "));
    }

    /// <summary>Rendered URL: each value encoded (Uri.EscapeDataString); the whole URL is then passed quoted.</summary>
    public static string RenderUrl(string url, IReadOnlyDictionary<string, string> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        return PlaceholderRegex().Replace(url ?? "", m => values.TryGetValue(m.Groups[1].Value.Trim(), out var v) ? Uri.EscapeDataString(v) : m.Value);
    }

    /// <summary>Name of the file in the working folder: last segment of the URL (or name sent), safe characters only.</summary>
    public static string SafeFileName(string? name)
    {
        var last = (name ?? "").Split('?', '#')[0].TrimEnd('/');
        last = last[(last.LastIndexOf('/') + 1)..];
        var safe = UnsafeFileChars().Replace(last, "_").TrimStart('.', '-');
        return safe.Length is 0 or > 100 ? "app.bin" : safe;
    }

    public static string WorkDirectory(string id) => WorkPrefix + id;

    /// <summary>Checks in the VM: sha256sum and curl or wget present, then the working folder created with mode 700.</summary>
    public static string CheckScript(string id) =>
        $"command -v sha256sum >/dev/null 2>&1 || exit {MissingSha256Exit}; (command -v curl || command -v wget) >/dev/null 2>&1 || exit {MissingDownloaderExit}; " +
        $"rm -rf {Quote(WorkDirectory(id))} && mkdir -m 700 {Quote(WorkDirectory(id))} && echo ok";

    /// <summary>"Command line" source: run in the working folder; empty, nothing to fetch (only the <c>cd</c>).</summary>
    public static string CommandSourceScript(string id, string? line, IReadOnlyDictionary<string, string> values) =>
        string.IsNullOrWhiteSpace(line) ? $"cd {Quote(WorkDirectory(id))}" : InstallScript(id, line, values);

    /// <summary>
    ///     Source downloaded by the VM: curl (https only unless <paramref name="httpAllowed" />), otherwise wget; then checked with
    ///     <c>sha256sum -c</c> when the hash is known.
    /// </summary>
    public static string DownloadScript(string id, string url, string fileName, string? sha256, bool httpAllowed) =>
        Download(id, ("", Quote(url)), ("", Quote(url)), fileName, sha256, httpAllowed);

    /// <summary>
    ///     <see cref="DownloadScript" /> of an address that holds a secret: read by curl or wget on its standard input, never an argument ("ps"
    ///     in the VM). The wget of BusyBox cannot: it fails, and the address stays out of the command line.
    /// </summary>
    public static string DownloadScriptOfSecret(string id, string url, string fileName, string? sha256, bool httpAllowed)
    {
        ArgumentNullException.ThrowIfNull(url);
        var line = $"url = \"{url.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal)}\"";
        return Download(id, (Given(line), "-K -"), (Given(url), "-i -"), fileName, sha256, httpAllowed);

        // printf is a word of the shell: no process shows it.
        static string Given(string text) => $"printf '%s\\n' {Quote(text)} | ";
    }

    /// <summary>For curl then for wget: what comes before the command, and how the address is given to it.</summary>
    private static string Download(string id, (string Before, string Url) curl, (string Before, string Url) wget, string fileName, string? sha256, bool httpAllowed)
    {
        var file = Quote(fileName);
        var proto = httpAllowed ? "=https,http" : "=https";
        var httpsOnly = httpAllowed ? "" : " --https-only";
        var fetch = $"cd {Quote(WorkDirectory(id))} && {{ if command -v curl >/dev/null 2>&1; then {curl.Before}curl -fsSL --proto {proto} --proto-redir {proto} -o {file} {curl.Url}; " +
                    $"else {wget.Before}wget -q{httpsOnly} -O {file} {wget.Url} || exit $(({WgetExitOffset} + $?)); fi; }}";
        return IsSha256(sha256) ? $"{fetch} && echo {Quote($"{sha256}  {fileName}")} | sha256sum -c -" : fetch;
    }

    /// <summary>Does the address hold a secret, once rendered?</summary>
    public static bool UrlHasSecret(string url, IReadOnlyDictionary<string, string> values, IEnumerable<string> secretNames) =>
        RenderUrl(url, values) != RenderUrl(url, Without(values, secretNames));

    private static Dictionary<string, string> Without(IReadOnlyDictionary<string, string> values, IEnumerable<string> secretNames)
    {
        var without = new Dictionary<string, string>(values, StringComparer.Ordinal);
        foreach (var secret in secretNames)
            without[secret] = "";
        return without;
    }

    /// <summary>
    ///     Are the secrets kept by a template still given to what they were typed for? No once its source or one of its command lines changed:
    ///     whoever changes it would otherwise receive them without knowing them.
    /// </summary>
    public static bool KeepsSecrets(AppSourceKind source, string? url, string? sourceCommand, string? installCommand, AppTemplateSaveRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return source == request.Source
               && (source != AppSourceKind.Url || string.Equals(url ?? "", request.Url ?? "", StringComparison.Ordinal))
               && (source != AppSourceKind.Command || string.Equals(sourceCommand ?? "", request.SourceCommand ?? "", StringComparison.Ordinal))
               && string.Equals(installCommand ?? "", request.InstallCommand ?? "", StringComparison.Ordinal);
    }

    /// <summary>
    ///     Installation: <c>LANGUAGE</c> removed (on an old glibc it overrides C.UTF-8) then <c>LC_ALL=C.UTF-8</c> (shell errors in English, in
    ///     straight quotes, which <see cref="MaskOutput" /> can read), the values defined at the top, then the rendered line run in the working
    ///     folder.
    /// </summary>
    public static string InstallScript(string id, string line, IReadOnlyDictionary<string, string> values) =>
        $"unset LANGUAGE; export LC_ALL=C.UTF-8; {Variables(line, values)}cd {Quote(WorkDirectory(id))} && {Render(line, values)}";

    /// <summary>Cleanup, always run: the working folder deleted.</summary>
    public static string CleanupScript(string id) => $"rm -rf {Quote(WorkDirectory(id))}";

    /// <summary>Text where each secret (raw, quoted, or URL-encoded) is replaced with <see cref="Mask" />.</summary>
    public static string MaskSecrets(string? text, IEnumerable<string> secrets)
    {
        var result = text ?? "";
        foreach (var secret in secrets.Where(s => s.Length > 0).OrderByDescending(s => s.Length))
            result = result.Replace(Quote(secret), Mask, StringComparison.Ordinal).Replace(secret, Mask, StringComparison.Ordinal)
                .Replace(Uri.EscapeDataString(secret), Mask, StringComparison.Ordinal);
        return result;
    }

    /// <summary>Length of the smallest secret fragment masked by <see cref="MaskOutput" />.</summary>
    public const int MinSecretFragment = 4;

    /// <summary>
    ///     Output or error of a step: <see cref="MaskSecrets" />, then any fragment of at least <see cref="MinSecretFragment" /> characters
    ///     of a secret (bash quotes the end of a faulty expression: `error token is "@ssw0rd"`); each run of covered characters becomes a
    ///     single <see cref="Mask" />. An ordinary word that shares 4 characters with a secret is masked too. A quoted text
    ///     that starts with a shorter ending of a secret (<c>error token is "@ab"</c>, <c>le symbole erroné est « @ab »</c>) is masked entirely:
    ///     nothing of the secret gets out (the install script runs under <c>LC_ALL=C.UTF-8</c>, straight quotes).
    /// </summary>
    public static string MaskOutput(string? text, IEnumerable<string> secrets)
    {
        ArgumentNullException.ThrowIfNull(secrets);
        var list = secrets.ToList();
        var result = QuotedTextRegex().Replace(MaskSecrets(text, list), m =>
        {
            var quoted = m.Groups[1].Value.Trim();
            return quoted.Length > 0 && list.Any(secret => StartsWithEndOf(quoted, secret)) ? m.Value.Replace(quoted, Mask, StringComparison.Ordinal) : m.Value;
        });
        var fragments = new HashSet<string>(StringComparer.Ordinal);
        foreach (var secret in list)
            for (var k = 0; k + MinSecretFragment <= secret.Length; k++)
                fragments.Add(secret.Substring(k, MinSecretFragment));
        if (fragments.Count == 0 || result.Length < MinSecretFragment)
            return result;
        var lookup = fragments.GetAlternateLookup<ReadOnlySpan<char>>();
        var hidden = new bool[result.Length];
        var any = false;
        for (var i = 0; i + MinSecretFragment <= result.Length; i++)
        {
            if (!lookup.Contains(result.AsSpan(i, MinSecretFragment)))
                continue;
            Array.Fill(hidden, true, i, MinSecretFragment);
            any = true;
        }

        if (!any)
            return result;
        var masked = new StringBuilder(result.Length);
        for (var i = 0; i < result.Length; i++)
            if (!hidden[i])
                masked.Append(result[i]);
            else if (i == 0 || !hidden[i - 1])
                masked.Append(Mask);
        return masked.ToString();
    }

    /// <summary>Text starting with the last 1 to 3 characters of the secret (a longer ending is a masked fragment).</summary>
    private static bool StartsWithEndOf(string text, string secret)
    {
        for (var k = 1; k < MinSecretFragment && k <= secret.Length && k <= text.Length; k++)
            if (text.StartsWith(secret[^k..], StringComparison.Ordinal))
                return true;
        return false;
    }

    /// <summary>Quoted text in a message: bash quotes the end of a faulty expression there, in the language of the VM.</summary>
    [GeneratedRegex("[\"“«„]([^\"“”«»„\n]+)[\"”»“]")]
    private static partial Regex QuotedTextRegex();

    /// <summary>
    ///     Name of the downloaded file: last segment of the rendered URL; "app.bin" when that name depends on a secret (once made safe, it no
    ///     longer looks like the secret that <see cref="MaskSecrets" /> can mask).
    /// </summary>
    public static string UrlFileName(string url, IReadOnlyDictionary<string, string> values, IEnumerable<string> secretNames)
    {
        ArgumentNullException.ThrowIfNull(values);
        var name = SafeFileName(RenderUrl(url, values));
        return name == SafeFileName(RenderUrl(url, Without(values, secretNames))) ? name : "app.bin";
    }

    /// <summary>Offset added to the wget exit code in the download script: its codes are not confused with those of curl.</summary>
    public const int WgetExitOffset = 100;

    /// <summary>
    ///     Explanation of a download failure from its exit code. curl: 5 proxy not found, 6 address not found, 7 connection
    ///     impossible, 22 HTTP error, 28 timeout, 35, 51, 60, 77, 83 https refused. wget (offset by <see cref="WgetExitOffset" />): 4 network,
    ///     5 https refused, 8 server error. null for any other code.
    /// </summary>
    public static string? DownloadFailure(int? exitCode) => exitCode switch
    {
        5 => Messages.AppInstall_DownloadProxy,
        6 => Messages.AppInstall_DownloadHost,
        7 => Messages.AppInstall_DownloadConnect,
        22 or WgetExitOffset + 8 => Messages.AppInstall_DownloadHttp,
        28 => Messages.AppInstall_DownloadTimeout,
        35 or 51 or 60 or 77 or 83 or WgetExitOffset + 5 => Messages.AppInstall_DownloadTls,
        WgetExitOffset + 4 => Messages.AppInstall_DownloadNetwork,
        _ => null
    };

    /// <summary>Version shown for a launch: the value of the "version" parameter, otherwise the revision.</summary>
    public static string VersionOf(IReadOnlyDictionary<string, string> values, int revision) =>
        values.TryGetValue("version", out var v) ? v : F(Messages.AppTemplate_Revision, revision);

    /// <summary>Is the template open to this person (Everyone, them, or one of their groups)?</summary>
    public static bool OpenTo(bool everyone, IReadOnlyCollection<string> users, IReadOnlyCollection<string> groups, IReadOnlyCollection<string> userNames, IReadOnlyCollection<string> userGroups) =>
        everyone || users.Any(u => userNames.Contains(u, StringComparer.OrdinalIgnoreCase)) || groups.Any(g => userGroups.Contains(g, StringComparer.OrdinalIgnoreCase));

    /// <summary>Can the template be run on this VM: Lab (VM of a Lab environment), Test (Lab or test datacenter), All?</summary>
    public static bool AllowsPlace(AppTemplateWhere where, bool laboVm, DatacenterProtection protection) => where switch
    {
        AppTemplateWhere.Labo => laboVm,
        AppTemplateWhere.Test => laboVm || protection == DatacenterProtection.Test,
        _ => true
    };

    /// <summary>Why open templates are left out: all reserved for Lab VMs, all for the Lab and test datacenters, or both.</summary>
    public static AppElsewhere ElsewhereKind(int elsewhere, int laboOnly) =>
        laboOnly >= elsewhere ? AppElsewhere.Labo : laboOnly <= 0 ? AppElsewhere.Test : AppElsewhere.Both;

    /// <summary>Token of a single-use link: 32 random bytes in URL base64 (43 characters).</summary>
    public static string NewLinkToken() => Base64Url(RandomNumberGenerator.GetBytes(32));

    public static bool IsLinkToken(string? token) => token is not null && TokenRegex().IsMatch(token);

    /// <summary>Hash kept in the database instead of the token (SHA-256, hexadecimal).</summary>
    public static string HashToken(string token) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token ?? "")));

    /// <summary>Salt of a line to sign: 16 random bytes in hexadecimal.</summary>
    public static string NewSalt() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));

    /// <summary>
    ///     Line preceded by its salt (the shell's empty command <c>:</c>, no effect): its hash cannot be found from the displayed
    ///     line and a guessed secret.
    /// </summary>
    public static string Salted(string script, string salt) => $": {salt}; {script}";

    /// <summary>Short random identifier of the working folder.</summary>
    public static string NewWorkId() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(6));

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
