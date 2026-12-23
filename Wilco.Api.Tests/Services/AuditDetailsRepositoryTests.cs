using System.Text.RegularExpressions;
using System.Xml.Linq;
using Entities.Localization;
using Entities.Resources;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     Audit details read in the person's language: a new detail is written as a Messages key and values
///     (<see cref="AuditDetail" />), never as hard-coded French text; each key exists in both languages with the same values.
/// </summary>
[TestFixture]
public sealed partial class AuditDetailsRepositoryTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("AuditDetail_WhenKeysAreUsed_ShouldExistInEachLanguageWithTheSameValues", AuditDetail_WhenKeysAreUsed_ShouldExistInEachLanguageWithTheSameValues),
            ("AuditContext_WhenDetailsAreWritten_ShouldNeverBeHardCodedText", AuditContext_WhenDetailsAreWritten_ShouldNeverBeHardCodedText),
            ("Failed_WhenTheContextHasADetail_ShouldAppendTheReasonInEachLanguage", Failed_WhenTheContextHasADetail_ShouldAppendTheReasonInEachLanguage),
            ("Failed_WhenTheContextHasOnlyAWrittenText_ShouldAppendTheReasonToIt", Failed_WhenTheContextHasOnlyAWrittenText_ShouldAppendTheReasonToIt),
            ("Failed_WhenThereIsNoDetail_ShouldKeepTheReasonAlone", Failed_WhenThereIsNoDetail_ShouldKeepTheReasonAlone));

        // <summary>Each key written in a detail exists in French and in English, with the same values ({0}, {1}…) and without format
        // ("{0:N0}").</summary>
        void AuditDetail_WhenKeysAreUsed_ShouldExistInEachLanguageWithTheSameValues()
        {
            var root = RepositoryRoot();
            var french = Resources(Path.Combine(root, "Entities", "Resources", "Messages.resx"));
            var english = Resources(Path.Combine(root, "Entities", "Resources", "Messages.en.resx"));
            var keys = Files(root, "Wilco.Api", "*.cs").Concat(Files(root, "Entities", "*.cs"))
                .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}Migrations{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
                .SelectMany(f => KeysOf(File.ReadAllText(f)))
                .Distinct()
                .ToList();

            var problems = new List<string>();
            foreach (var key in keys)
            {
                if (!french.TryGetValue(key, out var fr) || !english.TryGetValue(key, out var en))
                {
                    problems.Add($"{key} : absente de Messages.resx ou de Messages.en.resx");
                    continue;
                }

                if (Values(fr) is var a && Values(en) is var b && !a.SequenceEqual(b))
                    problems.Add($"{key} : valeurs {{{string.Join(",", a)}}} en français, {{{string.Join(",", b)}}} en anglais");
                if (Format().IsMatch(fr) || Format().IsMatch(en))
                    problems.Add($"{key} : format de valeur ({{0:…}}) non permis, la valeur est déjà du texte");
            }

            Assert.Multiple(() =>
            {
                Assert.That(keys, Has.Count.GreaterThan(100), "les clés des détails sont bien relevées");
                Assert.That(problems, Is.Empty);
            });
        }

        // <summary>
        // Ratchet: no audit detail (<c>Details = …</c> of an <c>AuditContext</c>) is a hard-coded text, a <c>string.Format</c> or a
        // hand-written Messages text: <c>Detail = AuditDetail.Of(nameof(Messages.Xxx), valeurs)</c>. A detail computed further away (variable)
        // remains allowed until it is moved to keys.
        // </summary>
        void AuditContext_WhenDetailsAreWritten_ShouldNeverBeHardCodedText()
        {
            var root = RepositoryRoot();
            var hardCoded = Files(root, "Wilco.Api", "*.cs")
                .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}Migrations{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
                .Where(f => File.ReadAllText(f).Contains("AuditContext", StringComparison.Ordinal))
                .SelectMany(f => File.ReadAllLines(f).Select((line, i) => (File: f, Line: i + 1, Text: line)))
                .Where(l => !IsComment(l.Text) && HardCodedDetails().IsMatch(l.Text))
                .Select(l => $"{Path.GetRelativePath(root, l.File)}:{l.Line} : {l.Text.Trim()}")
                .ToList();

            Assert.That(hardCoded, Is.Empty, "détail d'audit en dur : Detail = AuditDetail.Of(nameof(Messages.Xxx), valeurs) (clé dans Messages.resx et Messages.en.resx)");
        }

        // <summary>A failure appends the reason to the action's detail, separated like a list of reasons, in each person's language.</summary>
        void Failed_WhenTheContextHasADetail_ShouldAppendTheReasonInEachLanguage()
        {
            var context = new AuditContext { Detail = AuditDetail.Of(nameof(Messages.Ceph_Pg_Audit), "rbd", 32, 64) };

            var failed = context.Failed("HTTP 500");

            Assert.Multiple(() =>
            {
                Assert.That(failed.Success, Is.False);
                Assert.That(failed.Detail!.Render(Languages.French), Is.EqualTo("pg_num de rbd : 32 → 64 ; HTTP 500"));
                Assert.That(failed.Detail!.Render(Languages.English), Is.EqualTo("pg_num of rbd: 32 → 64; HTTP 500"));
            });
        }

        void Failed_WhenTheContextHasOnlyAWrittenText_ShouldAppendTheReasonToIt()
        {
            var failed = new AuditContext { Details = "apt update" }.Failed("HTTP 500", TimeSpan.FromSeconds(2));

            Assert.Multiple(() =>
            {
                Assert.That(failed.Detail!.Render(Languages.French), Is.EqualTo("apt update ; HTTP 500"));
                Assert.That(failed.Duration, Is.EqualTo(TimeSpan.FromSeconds(2)));
            });
        }

        void Failed_WhenThereIsNoDetail_ShouldKeepTheReasonAlone() =>
            Assert.That(new AuditContext().Failed("HTTP 500").Detail!.Render(Languages.English), Is.EqualTo("HTTP 500"));
    }

    private static IEnumerable<string> KeysOf(string source)
    {
        foreach (Match start in DetailStart().Matches(source))
        {
            var end = source.IndexOf(';', start.Index);
            var span = source[start.Index..(end < 0 ? Math.Min(source.Length, start.Index + 400) : Math.Min(end, start.Index + 400))];
            foreach (Match key in NameOf().Matches(span))
                yield return key.Groups["key"].Value;
        }
    }

    private static Dictionary<string, string> Resources(string path) =>
        XDocument.Load(path).Root!.Elements("data").ToDictionary(e => (string)e.Attribute("name")!, e => (string)e.Element("value")!, StringComparer.Ordinal);

    private static List<string> Values(string text) =>
        [.. Placeholder().Matches(text).Select(m => m.Groups["index"].Value).Distinct().Order(StringComparer.Ordinal)];

    private static bool IsComment(string line) =>
        line.TrimStart() is var t && (t.StartsWith("//", StringComparison.Ordinal) || t.StartsWith('*') || t.StartsWith("///", StringComparison.Ordinal));

    private static IEnumerable<string> Files(string root, string folder, string pattern) =>
        Directory.GetFiles(Path.Combine(root, folder), pattern, SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                        && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal));

    [GeneratedRegex("""\bDetails = (\$|@)?"|\bDetails = string\.(Format|Create)\(|\bDetails = F\(|\bDetails = [^;]*\bMessages\.""")]
    private static partial Regex HardCodedDetails();

    [GeneratedRegex(@"AuditDetail\.(Of|Failure)\(")]
    private static partial Regex DetailStart();

    [GeneratedRegex(@"nameof\(Messages\.(?<key>[A-Za-z0-9_]+)\)")]
    private static partial Regex NameOf();

    [GeneratedRegex(@"\{(?<index>\d+)")]
    private static partial Regex Placeholder();

    [GeneratedRegex(@"\{\d+[,:]")]
    private static partial Regex Format();
}
