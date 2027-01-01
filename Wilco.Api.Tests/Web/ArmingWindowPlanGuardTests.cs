using System.Text.RegularExpressions;

namespace Wilco.Api.Tests.Web;

/// <summary>
///     Production armed by passkey: a window that arms without saying what it signs keeps its button greyed out. Every target and every arming prompt of the
///     interface therefore carries its plan, or is listed here with its reason.
/// </summary>
[TestFixture]
public sealed partial class ArmingWindowPlanGuardTests
{
    /// <summary>Windows without a plan, and why.</summary>
    private static readonly Dictionary<string, string> _WithoutPlan = new(StringComparer.Ordinal)
    {
        ["ArmingControl.razor"] = "arms a datacenter without an action: the prompt says that the passkey signs the action",
        ["ClientArmingStatus.razor"] = "same, from the page of a client",
        ["LogsArmDialog.razor"] = "offers the datacenters armed by code only; those armed by passkey have their own line",
        ["ChangerCleCoeurDialog.razor"] = "its card only shows with the passkeys off; on, the change itself is signed",
        ["ModuleSigning.cs"] = "same, for a module that is linked or removed, and for a server that a module keeps",
        ["ActionPlannerFormPage.razor.cs"] = "the API refuses a schedule on a production PBS under passkey: nothing to sign for the PBS",
        ["ActionPlannerPage.razor"] = "same"
    };

    [Test]
    public void Windows_WhenTheyArm_ShouldSayWhatThePasskeySigns()
    {
        var root = Path.Combine(RepositoryFiles.RepositoryRoot(), "Wilco.Web");
        var missing = new List<string>();
        var targets = 0;
        foreach (var file in Directory.EnumerateFiles(root, "*.*", SearchOption.AllDirectories)
                     .Where(f => f.EndsWith(".razor", StringComparison.Ordinal) || f.EndsWith(".cs", StringComparison.Ordinal))
                     .Where(f => !f.Split(Path.DirectorySeparatorChar).Any(d => d is "obj" or "bin")))
        {
            var text = File.ReadAllText(file);
            var built = Targets(text).ToList();
            targets += built.Count;
            var bare = built.Concat(Prompts().Matches(text).Select(m => (m.Index, Text: m.Value)))
                .Where(t => !t.Text.Contains("Passkey", StringComparison.Ordinal) && !t.Text.Contains("ArmingRequired: false", StringComparison.Ordinal)
                            && !t.Text.Contains(" Plan=", StringComparison.Ordinal))
                .Select(t => $"{Path.GetFileName(file)}:{text[..t.Index].Count(c => c == '\n') + 1}");
            if (!_WithoutPlan.ContainsKey(Path.GetFileName(file)))
                missing.AddRange(bare);
            else
                Assert.That(bare, Is.Not.Empty, $"{Path.GetFileName(file)} a son plan : à retirer de la liste");
        }

        Assert.That(targets, Is.GreaterThan(200), "les cibles sont bien lues");
        Assert.That(missing, Is.Empty, "fenêtre d'armement sans plan : sous passkey, son bouton reste grisé");
    }

    /// <summary>Each target built in the source: <c>new OperationTarget(…)</c>, or <c>new(…)</c> in a member or a variable of that type.</summary>
    private static IEnumerable<(int Index, string Text)> Targets(string text)
    {
        var starts = Explicit().Matches(text).Select(m => m.Index + m.Length - 1).ToHashSet();
        foreach (Match member in Member().Matches(text))
        {
            var end = text.IndexOf(';', member.Index + member.Length);
            foreach (Match made in Short().Matches(text[..end], member.Index + member.Length))
                starts.Add(made.Index + made.Length - 1);
        }

        return starts.Select(start => (start, text[start..Closing(text, start)]));
    }

    private static int Closing(string text, int start)
    {
        var depth = 0;
        for (var i = start; ; i++)
        {
            depth += text[i] is '(' or '[' or '{' ? 1 : text[i] is ')' or ']' or '}' ? -1 : 0;
            if (depth == 0)
                return i + 1;
        }
    }

    [GeneratedRegex(@"new OperationTarget\(")]
    private static partial Regex Explicit();

    [GeneratedRegex(@"OperationTarget\??>?\??\s+\w+\s*(\([^;{}]*?\))?\s*=>?")]
    private static partial Regex Member();

    [GeneratedRegex(@"\bnew\(")]
    private static partial Regex Short();

    [GeneratedRegex(@"<ArmingCodePrompt\s[^<]*?/>", RegexOptions.Singleline)]
    private static partial Regex Prompts();
}
