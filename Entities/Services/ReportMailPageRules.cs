using System.Text.RegularExpressions;
using Entities.Models;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>Calculations of the Report mail page (mail objects, drag and drop, keywords, description texts): pure core, the page only keeps the
/// state and the markup.</summary>
public static class ReportMailPageRules
{
    /// <summary>Period of an object (day, week, month), in the language; the context distinguishes "month" from the duration.</summary>
    public static string PeriodLabel(ReportPeriod period) => period switch
    {
        ReportPeriod.Day => T("jour@@période"),
        ReportPeriod.Week => T("semaine@@période"),
        _ => T("mois@@période")
    };

    /// <summary>"Chaque lundi" / "Every Monday": the day translated, in lowercase only in French.</summary>
    public static string EveryDay(string dayLabel) => T("Chaque {0}", IsEnglish ? T(dayLabel) : T(dayLabel).ToLowerInvariant());

    /// <summary>Identifier of a mail object: eight characters.</summary>
    public static string NewId() => Guid.NewGuid().ToString("N")[..8];

    public static string? PaletteHint(ReportBlockKind kind) => kind switch
    {
        ReportBlockKind.Rings => T("mots-clés"),
        ReportBlockKind.AboveThreshold => "80 %",
        ReportBlockKind.ToSee => T("santé"),
        ReportBlockKind.Text => T("avec mots-clés"),
        ReportBlockKind.Button => T("lien"),
        _ => null
    };

    /// <summary>New object from the palette: default rings for rings, sample text for texts.</summary>
    public static ReportBlockDto NewBlock(ReportBlockKind kind, string id) => new()
    {
        Id = id, Kind = kind,
        Rings = kind == ReportBlockKind.Rings ? ReportMailRender.DefaultLayout.Blocks.First(b => b.Kind == ReportBlockKind.Rings).Rings : [],
        Text = kind switch
        {
            ReportBlockKind.Text => T("Cette semaine : {{points_a_voir}} points à voir, {{paquets}} paquets en attente."),
            ReportBlockKind.Html => "<p style=\"margin:0\">{{recommandation}}</p>",
            _ => null
        }
    };

    /// <summary>Label of an object in the list: its title, otherwise its name ("Au-dessus de 80 %" for the threshold).</summary>
    public static string Label(ReportBlockDto block) => block.Kind switch
    {
        ReportBlockKind.AboveThreshold when string.IsNullOrWhiteSpace(block.Title) => T("Au-dessus de {0} %", block.Threshold),
        _ when !string.IsNullOrWhiteSpace(block.Title) => block.Title,
        _ => ReportMailRender.Name(block.Kind)
    };

    public static string DefaultTitle(ReportBlockDto block) =>
        block.Kind == ReportBlockKind.AboveThreshold ? T("Au-dessus de {0} %", block.Threshold) : ReportMailRender.Name(block.Kind);

    /// <summary>Description of an object under its label; <paramref name="hasPublicUrl" />: the public address of the application is set (null as
    /// long as the configuration is not read).</summary>
    public static string Describe(ReportBlockDto block, bool? hasPublicUrl) => block.Kind switch
    {
        ReportBlockKind.Title => T("titre, période, datacenters, PBS et VM"),
        ReportBlockKind.Recommendation => T("écrite par l'IA d'après les chiffres (sans clé : la règle la plus urgente)"),
        ReportBlockKind.AboveThreshold => T("un carré par nœud qui a dépassé {0} % (CPU ou RAM), à son pic", block.Threshold),
        ReportBlockKind.ToSee => T("points critiques et avertissements de la Santé"),
        ReportBlockKind.Hungry => block.ByDatacenter
            ? T("{0} VM par datacenter, triées par {1}, sur {2}", block.Count, SortName(block.Sort), PeriodName(block.Period))
            : T("{0} VM en tout, triées par {1}, sur {2}", block.Count, SortName(block.Sort), PeriodName(block.Period)),
        ReportBlockKind.Backups => T("réussies, avertissements, non lancées, VM sans sauvegarde"),
        ReportBlockKind.ToDo => T("stockage bientôt plein, paquets, certificats, labo"),
        ReportBlockKind.UsageByDatacenter => T("CPU, RAM et stockage de chaque datacenter, sur {0}", PeriodName(block.Period)),
        ReportBlockKind.Capacity => T("axes en manque ou sans tendance connue, par datacenter"),
        ReportBlockKind.Changes => T("écarts depuis le rapport précédent"),
        ReportBlockKind.Text or ReportBlockKind.Html => Cut(block.Text),
        ReportBlockKind.Button when hasPublicUrl == false => T("pas de bouton ni de lien : adresse publique de {app} non réglée"),
        ReportBlockKind.Button => string.IsNullOrWhiteSpace(block.Url) ? T("vers l'accueil de {app}") : T("vers {0}", block.Url),
        _ => ""
    };

    public static string SortName(ReportSort sort) => sort switch { ReportSort.Cpu => "CPU", ReportSort.Disk => T("disque"), _ => "RAM" };

    public static string PeriodName(ReportPeriod period) => period switch { ReportPeriod.Day => T("la journée"), ReportPeriod.Month => T("le mois"), _ => T("la semaine") };

    /// <summary>Text cut at 90 characters ("(more)" after it), "empty" if there is none.</summary>
    public static string Cut(string? text) => string.IsNullOrWhiteSpace(text) ? T("vide") : text.Length <= 90 ? text : text[..90] + T(" (suite)");

    /// <summary>Tint of a ring: "n" without a value read, "g" if higher is better, "b" otherwise.</summary>
    public static string RingCss(IEnumerable<ReportKeywordValueDto> values, string keyword) => values.FirstOrDefault(v => v.Name == keyword) switch
    {
        { Fraction: null } or null => "n",
        { HigherIsBetter: true } => "g",
        _ => "b"
    };

    /// <summary>Offered keywords: the provided ones, then the created ones, without duplicates.</summary>
    public static IEnumerable<string> KeywordNames(IEnumerable<ReportKeywordDto> keywords) =>
        ReportKeywordRules.Provided.Select(p => p.Name).Concat(keywords.Select(k => k.Name)).Distinct();

    /// <summary>Values to show: those read, and a created keyword not yet read again without a value.</summary>
    public static IEnumerable<ReportKeywordValueDto> ShownValues(IReadOnlyList<ReportKeywordValueDto> values, IEnumerable<ReportKeywordDto> keywords) =>
        values.Concat(keywords.Where(k => values.All(v => v.Name != k.Name))
            .Select(k => new ReportKeywordValueDto { Name = k.Name, Description = "—", Text = "—" }));

    /// <summary>First free name "mot_cle_N" among the existing names.</summary>
    public static string NextKeywordName(IEnumerable<string> existing)
    {
        var names = existing.ToHashSet(StringComparer.Ordinal);
        var n = 1;
        while (names.Contains($"mot_cle_{n}"))
            n++;
        return $"mot_cle_{n}";
    }

    /// <summary>Datacenters of the mail read from the "a,b,c" setting (empty ones ignored).</summary>
    public static IReadOnlyList<string> SplitIds(string value) => [.. value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];

    /// <summary>Identifier added if missing, removed if already there.</summary>
    public static IReadOnlyList<string> Toggled(IReadOnlyList<string> ids, string id) => ids.Contains(id) ? [.. ids.Where(d => d != id)] : [.. ids, id];

    /// <summary>"All" without a choice, otherwise the names of the chosen datacenters.</summary>
    public static string DatacentersText(IReadOnlyList<string> chosen, IEnumerable<ReportPlaceDto> places) =>
        chosen.Count == 0 ? T("Tous") : string.Join(", ", places.Where(p => chosen.Contains(p.Id)).Select(p => p.Name));

    /// <summary>Object dragged to the given position (between objects): new object from the palette or a move; returns the index to select, null if
    /// nothing moves.</summary>
    public static int? DropAt(List<ReportBlockDto> blocks, ReportBlockKind? dragKind, int? dragIndex, int position)
    {
        if (dragKind is { } kind)
        {
            blocks.Insert(position, NewBlock(kind, NewId()));
            return position;
        }

        if (dragIndex is not { } from || from == position || from + 1 == position)
            return null;
        var block = blocks[from];
        blocks.RemoveAt(from);
        var to = from < position ? position - 1 : position;
        blocks.Insert(to, block);
        return to;
    }

    /// <summary>First-level object shifted by one step (-1: up, 1: down); returns its new index, null if it is already at the end.</summary>
    public static int? Move(List<ReportBlockDto> blocks, int index, int delta)
    {
        var to = index + delta;
        if (index < 0 || index >= blocks.Count || to < 0 || to >= blocks.Count)
            return null;
        (blocks[index], blocks[to]) = (blocks[to], blocks[index]);
        return to;
    }

    /// <summary>Object dragged into a column of "Two columns": occupied column, two nested columns or dragging onto itself do nothing; returns the
    /// index of the container, null if nothing is placed.</summary>
    public static int? DropInto(List<ReportBlockDto> blocks, ReportBlockKind? dragKind, int? dragIndex, int index, bool left)
    {
        // Column already occupied: nothing is overwritten (remove its object first).
        if ((left ? blocks[index].Left : blocks[index].Right) is not null)
            return null;

        ReportBlockDto? child = null;
        if (dragKind is { } kind and not ReportBlockKind.TwoColumns)
            child = NewBlock(kind, NewId());
        else if (dragIndex is { } from && from != index && blocks[from].Kind != ReportBlockKind.TwoColumns)
        {
            child = blocks[from];
            blocks.RemoveAt(from);
            if (from < index)
                index--;
        }

        if (child is null)
            return null;
        blocks[index] = left ? blocks[index] with { Left = child } : blocks[index] with { Right = child };
        return index;
    }

    /// <summary>Object removed (or the content of a column).</summary>
    public static void Remove(List<ReportBlockDto> blocks, int index, bool? side)
    {
        if (index >= blocks.Count)
            return;
        if (side is { } left)
            blocks[index] = left ? blocks[index] with { Left = null } : blocks[index] with { Right = null };
        else
            blocks.RemoveAt(index);
    }

    /// <summary>Copy of the object just after it, with a new identifier; returns the index of the copy, null if nothing to copy.</summary>
    public static int? Duplicate(List<ReportBlockDto> blocks, int index)
    {
        if (index >= blocks.Count)
            return null;
        blocks.Insert(index + 1, blocks[index] with { Id = NewId() });
        return index + 1;
    }

    /// <summary>Applies a change to the selected object (or to its left or right column).</summary>
    public static void Update(List<ReportBlockDto> blocks, int index, bool? side, Func<ReportBlockDto, ReportBlockDto> change)
    {
        if (index >= blocks.Count)
            return;
        var block = blocks[index];
        blocks[index] = side switch
        {
            true when block.Left is { } left => block with { Left = change(left) },
            false when block.Right is { } right => block with { Right = change(right) },
            null => change(block),
            _ => block
        };
    }

    /// <summary>Keyword renamed in the rings and texts of all objects, columns included.</summary>
    public static List<ReportBlockDto> RenameKeyword(IEnumerable<ReportBlockDto> blocks, string from, string to)
    {
        // The same token as that of texts: spaces allowed after "{{" and before "}}".
        var token = new Regex(@"\{\{\s*" + Regex.Escape(from) + @"\s*\}\}", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
        string? Retoken(string? text) => text is null ? null : token.Replace(text, $"{{{{{to}}}}}");
        ReportBlockDto Rename(ReportBlockDto b) => b with
        {
            Rings = [.. b.Rings.Select(r => r.Keyword == from ? r with { Keyword = to } : r)],
            Text = Retoken(b.Text), Title = Retoken(b.Title),
            Left = b.Left is { } l ? Rename(l) : null, Right = b.Right is { } r2 ? Rename(r2) : null
        };
        return [.. blocks.Select(Rename)];
    }
}
