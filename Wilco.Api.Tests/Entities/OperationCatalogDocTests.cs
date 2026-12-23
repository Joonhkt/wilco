using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     Catalog guard: each code of docs/numeros.md, for each of its objects, reads with its own
///     label (Tasks of the page, Operation No. page), never that of another family ("Arm" for a detached disk).
/// </summary>
[TestFixture]
public sealed partial class OperationCatalogDocTests
{
    /// <summary>Objects named in full in the "Machines" table.</summary>
    private static readonly Dictionary<string, int[]> _Named = new(StringComparer.Ordinal)
    {
        ["VM"] = [OperationObjects.Vm], ["LXC"] = [OperationObjects.Lxc], ["conteneur Docker"] = [13], ["pile Docker"] = [15],
        ["conteneur et pile Docker"] = [13, 15], ["modèle"] = [14], ["hôte Docker"] = [16], ["modèle d'application"] = [17]
    };

    /// <summary>
    ///     Codes reviewed one by one whose word in the doc differs from the family's without changing the action ("add" for create, "remove"
    ///     for delete, "snapshot: take" for creating a snapshot…). A wrong code has no place here: it takes its own label.
    /// </summary>
    private const string Reviewed =
        "11:25 12:25 11:41 12:41 11:42 12:42 11:43 12:43 11:97 12:97 13:97 31:97 21:31 21:71 21:73 21:77 21:78 21:98 22:78 23:15 23:21 23:71 23:73 " +
        "23:82 23:84 23:85 23:91 23:92 23:93 31:33 31:71 31:73 32:73 32:81 33:34 33:36 33:37 33:39 33:62 33:71 33:73 34:22 34:72 34:75 " +
        "42:71 42:73 42:75 44:71 44:73 51:93 53:41 53:42 53:43 53:91 94:32 94:35 94:36 94:71 94:73 94:75 94:76 94:86 94:97 95:71 95:73 " +
        "96:71 96:73 96:75 97:79 98:79 99:71 99:73 99:75 99:76";

    /// <summary>Action scheduler (21 · 81 to 86): own labels.</summary>
    private const string OwnedByAnotherLot = "21:81 21:82 21:83 21:84 21:85 21:86";

    [Test]
    public void FunctionLabel_WhenEveryCodeOfTheCatalogDoc_ShouldBeItsOwnGesture()
    {
        var rows = DocRows();
        var skipped = (Reviewed + " " + OwnedByAnotherLot).Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
        Assert.That(rows, Has.Count.GreaterThan(300), "tables « Toutes les fonctions » de docs/numeros.md lues");
        var wrong = new List<string>();
        foreach (var ((obj, function), texts) in rows.OrderBy(r => r.Key))
        {
            var code = new OperationCode(obj, function);
            if (OperationCatalog.FunctionLabel(code) is not { } label || skipped.Contains($"{obj}:{function}"))
                continue;
            var words = Fold(label).Split([' ', '\'', '(', ')'], StringSplitOptions.RemoveEmptyEntries).Where(w => w.Length >= 4).ToArray();
            if (!texts.Any(t => words.All(w => Fold(t).Contains(w, StringComparison.Ordinal))))
                wrong.Add($"{obj}:{function} « {label} » ≠ « {texts[0][..Math.Min(70, texts[0].Length)]} »");
        }

        Assert.That(wrong, Is.Empty, "Libellé d'une autre famille : ajouter le code à OperationCatalog_OwnGestures (Messages.resx et .en)\n" + string.Join("\n", wrong));
    }

    [Test]
    public void ToastMessage_WhenTheGestureHasItsOwnLabel_ShouldKeepTheUsualMessage()
    {
        // 11 · 94 detach a disk: never "Arming of app1 started".
        Assert.That(OperationCatalog.ToastMessage("Détacher — app1", "11941.26B-3", OperationCatalog.Moment.Launched), Is.Null);
    }

    /// <summary>(object, code) → texts of the doc; a text = the action of its row, preceded by the context of the row ("replication …: ").</summary>
    private static Dictionary<(int, int), List<string>> DocRows()
    {
        var doc = File.ReadAllText(DocPath());
        var section = doc[doc.IndexOf("## Toutes les fonctions", StringComparison.Ordinal)..];
        var rows = new Dictionary<(int, int), List<string>>();
        foreach (var line in section.Split('\n'))
        {
            if (!CodeRow().IsMatch(line))
                continue;
            var cells = line.Trim().Trim('|').Split(" | ").Select(c => c.Trim()).ToArray();
            var codes = cells[0].Split(" · ").Select(c => int.Parse(c, CultureInfo.InvariantCulture)).ToArray();
            var texts = SplitTopLevel(cells[1]);
            var context = texts[0].IndexOf(" : ", StringComparison.Ordinal) is var colon and > 0 ? texts[0][..colon] + " " : "";
            if (texts.Count != codes.Length)
                texts = [.. codes.Select(_ => cells[1])];
            foreach (var obj in Objects(cells[^1]))
                for (var i = 0; i < codes.Length; i++)
                {
                    if (!rows.TryGetValue((obj, codes[i]), out var list))
                        rows[(obj, codes[i])] = list = [];
                    list.Add(i == 0 ? texts[i] : context + texts[i]);
                }
        }

        return rows;
    }

    private static IEnumerable<int> Objects(string cell)
    {
        var head = ParenthesisPart().Replace(cell, "").Split(';')[0];
        foreach (var part in head.Split(',').Select(p => p.Trim()).Where(p => p.Length > 0))
            if (int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out var number))
                yield return number;
            else if (_Named.TryGetValue(part, out var named))
                foreach (var n in named)
                    yield return n;
            else
                Assert.Fail($"Objet inconnu dans docs/numeros.md : « {part} »");
    }

    /// <summary>The actions of a cell separated by "·" outside parentheses.</summary>
    private static List<string> SplitTopLevel(string text)
    {
        var parts = new List<string>();
        var current = new StringBuilder();
        var depth = 0;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c is '(' or '[')
                depth++;
            else if (c is ')' or ']')
                depth--;
            if (depth == 0 && string.CompareOrdinal(text, i, " · ", 0, 3) == 0)
            {
                parts.Add(current.ToString());
                current.Clear();
                i += 2;
                continue;
            }

            current.Append(c);
        }

        parts.Add(current.ToString());
        return parts;
    }

    private static string Fold(string text)
    {
        var builder = new StringBuilder();
        foreach (var c in text.ToLowerInvariant().Normalize(NormalizationForm.FormD))
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                builder.Append(c);
        return builder.ToString();
    }

    private static string DocPath()
    {
        for (var dir = new DirectoryInfo(TestContext.CurrentContext.TestDirectory); dir is not null; dir = dir.Parent)
        {
            var path = Path.Combine(dir.FullName, "docs", "numeros.md");
            if (File.Exists(path) && File.Exists(Path.Combine(dir.FullName, "Wilco.slnx")))
                return path;
        }

        Assert.Fail("docs/numeros.md introuvable au-dessus du dossier des tests.");
        return "";
    }

    [GeneratedRegex(@"^\| \d")]
    private static partial Regex CodeRow();

    [GeneratedRegex(@"\(.*?\)")]
    private static partial Regex ParenthesisPart();
}
