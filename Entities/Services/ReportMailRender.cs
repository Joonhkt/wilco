using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Validation;

namespace Entities.Services;

/// <summary>Image of a mail (ring), attached and referenced by "cid:{Id}".</summary>
public sealed record ReportImage(string Id, byte[] Png);

/// <summary>Report mail ready to go: subject, HTML, plain text, inline images.</summary>
public sealed record ReportMail(string Subject, string Html, string Text, IReadOnlyList<ReportImage> Images);

/// <summary>
///     Rendering of the report mail, pure and tested core: default layout, check of a layout,
///     short version, HTML with tables and inline styles (Outlook, Gmail), rings as images, each name, ring, square and title leading to
///     its wilco page.
/// </summary>
public static partial class ReportMailRender
{
    public const int MaxBlocks = 40;
    public const int MaxRings = 6;
    public const int MaxText = 20000;

    /// <summary>Items shown by "To look at", the others counted.</summary>
    public const int MaxSee = 6;

    // Default theme font (font-sans token, safe fallback for a mail): no hard-coded brand.
    private static string Font => "font-family:" + MailPalette.Current.Font;
    // Colors of the default theme of Settings.
    private static string Navy => MailPalette.Current.Ink;
    private static string Muted => MailPalette.Current.Muted;
    private static string LinkColor => MailPalette.Current.Link;
    private static string Accent => MailPalette.Current.Accent;
    private static string Page => MailPalette.Current.Page;
    private const string Green = "#40CF91";
    private const string Orange = "#E8895A";
    private static CultureInfo _Culture => ReportMailRules.Culture;

    /// <summary>Default layout: title, rings, recommendation, above 80%, hungriest, backups, to do, button.</summary>
    public static ReportLayoutDto DefaultLayout => _DefaultLayout.Value;

    private static readonly PerLanguage<ReportLayoutDto> _DefaultLayout = new(() => new()
    {
        Blocks =
        [
            new ReportBlockDto { Id = "titre", Kind = ReportBlockKind.Title },
            new ReportBlockDto
            {
                Id = "cercles", Kind = ReportBlockKind.Rings,
                Rings =
                [
                    new ReportRingDto { Keyword = ReportKeywordRules.EnLigne, Label = Messages.Rapport_Anneau_EnLigne },
                    new ReportRingDto { Keyword = ReportKeywordRules.TauxSauvegardes, Label = Messages.Rapport_Anneau_Sauvegardes },
                    new ReportRingDto { Keyword = ReportKeywordRules.RemplissageMoyen, Label = Messages.Rapport_Anneau_Remplissage },
                    new ReportRingDto { Keyword = ReportKeywordRules.Operations, Label = Messages.Rapport_Anneau_Operations }
                ]
            },
            new ReportBlockDto { Id = "recommandation", Kind = ReportBlockKind.Recommendation },
            new ReportBlockDto { Id = "seuil", Kind = ReportBlockKind.AboveThreshold },
            new ReportBlockDto { Id = "gourmandes", Kind = ReportBlockKind.Hungry },
            new ReportBlockDto { Id = "sauvegardes", Kind = ReportBlockKind.Backups },
            new ReportBlockDto { Id = "a-faire", Kind = ReportBlockKind.ToDo },
            new ReportBlockDto { Id = "bouton", Kind = ReportBlockKind.Button }
        ]
    });

    /// <summary>Name of an object (configurator palette, default title).</summary>
    public static string Name(ReportBlockKind kind) => kind switch
    {
        ReportBlockKind.Title => Messages.Rapport_Bloc_Titre,
        ReportBlockKind.Rings => Messages.Rapport_Bloc_Cercles,
        ReportBlockKind.Recommendation => Messages.Rapport_Bloc_Recommandation,
        ReportBlockKind.AboveThreshold => Messages.Rapport_Bloc_AuDessus,
        ReportBlockKind.ToSee => Messages.Rapport_Bloc_AVoir,
        ReportBlockKind.Hungry => Messages.Rapport_Bloc_Gourmandes,
        ReportBlockKind.Backups => Messages.Rapport_Bloc_Sauvegardes,
        ReportBlockKind.ToDo => Messages.Rapport_Bloc_AFaire,
        ReportBlockKind.UsageByDatacenter => Messages.Rapport_Bloc_Utilisation,
        ReportBlockKind.Capacity => Messages.Rapport_Bloc_Capacite,
        ReportBlockKind.Changes => Messages.Rapport_Bloc_Changements,
        ReportBlockKind.Text => Messages.Rapport_Bloc_Texte,
        ReportBlockKind.Html => Messages.Rapport_Bloc_Html,
        ReportBlockKind.Button => Messages.Rapport_Bloc_Bouton,
        _ => Messages.Rapport_Bloc_DeuxColonnes
    };

    /// <summary>Refusal in plain words of a layout: number of objects, out-of-bounds properties, nested two columns, keywords.</summary>
    public static string? Refusal(ReportLayoutDto layout)
    {
        ArgumentNullException.ThrowIfNull(layout);
        // Lists set to null in the JSON ("rings": null, a null block): clean refusal, never an exception.
        if (layout.Blocks is null || layout.Keywords is null || layout.Keywords.Any(k => k is null)
            || layout.Blocks.Any(b => b is null || b.Rings is null || b.Datacenters is null || b.Rings.Any(r => r?.Label is null || r.Keyword is null)))
            return Messages.Rapport_Refus_TexteTropLong;
        // An empty layout went out as a mail reduced to its footer line: refused on save, preview and test.
        if (layout.Blocks.Count == 0)
            return Messages.Rapport_Refus_Vide;
        var all = layout.Blocks.SelectMany(b => b.Kind == ReportBlockKind.TwoColumns ? new[] { b, b.Left, b.Right }.OfType<ReportBlockDto>() : [b]).ToList();
        if (all.Any(b => b.Rings is null || b.Datacenters is null || b.Rings.Any(r => r?.Label is null || r.Keyword is null)))
            return Messages.Rapport_Refus_TexteTropLong;
        if (all.Count > MaxBlocks)
            return string.Format(_Culture, Messages.Rapport_Refus_TropDObjets, MaxBlocks);
        foreach (var block in all)
        {
            if (block.Kind == ReportBlockKind.TwoColumns && (block.Left?.Kind == ReportBlockKind.TwoColumns || block.Right?.Kind == ReportBlockKind.TwoColumns))
                return Messages.Rapport_Refus_ColonnesImbriquees;
            if (block.Threshold is < 1 or > 100)
                return Messages.Rapport_Refus_Seuil;
            if (block.Count is < 1 or > 20)
                return Messages.Rapport_Refus_Nombre;
            if (block.Rings.Count > MaxRings)
                return string.Format(_Culture, Messages.Rapport_Refus_TropDAnneaux, MaxRings);
            if ((block.Text?.Length ?? 0) > MaxText || (block.Title?.Length ?? 0) > 200 || (block.Url?.Length ?? 0) > 500 ||
                block.Rings.Any(r => r.Label.Length > 60 || r.Keyword.Length > ReportKeywordRules.MaxName))
                return Messages.Rapport_Refus_TexteTropLong;
            // Title, address, ring labels: never an invisible character (NUL, bidi); free text keeps its line breaks and tabs.
            if (HiddenCharacters.In(block.Title ?? "") || HiddenCharacters.In(block.Url ?? "") || block.Rings.Any(r => HiddenCharacters.In(r.Label))
                || (block.Text ?? "").Any(ch => HiddenCharacters.Is(ch) && ch is not ('\n' or '\r' or '\t')))
                return Messages.Rapport_Refus_CaracteresCaches;
        }

        if (layout.Keywords.Count > ReportKeywordRules.MaxCreated)
            return string.Format(_Culture, Messages.Rapport_Refus_TropDeMotsCles, ReportKeywordRules.MaxCreated);
        for (var i = 0; i < layout.Keywords.Count; i++)
        {
            if (ReportKeywordRules.Refusal(layout.Keywords[i], layout.Keywords.Take(i).Select(k => k.Name)) is { } refusal)
                return refusal;
        }

        return null;
    }

    /// <summary>First datacenter identifier of <paramref name="ids" /> that is not in <paramref name="known" />, null if they all exist.</summary>
    public static string? UnknownDatacenter(IEnumerable<string> ids, IEnumerable<string> known)
    {
        var set = known.ToHashSet(StringComparer.Ordinal);
        return ids.FirstOrDefault(id => !set.Contains(id));
    }

    /// <summary>First unknown datacenter chosen by an object of the layout (columns included), null if they all exist.</summary>
    public static string? UnknownDatacenter(ReportLayoutDto layout, IEnumerable<string> known) =>
        UnknownDatacenter(layout.Blocks.SelectMany(b => b.Kind == ReportBlockKind.TwoColumns ? new[] { b, b.Left, b.Right }.OfType<ReportBlockDto>() : [b])
            .SelectMany(b => b.Datacenters), known);

    /// <summary>Refusal text of an unknown datacenter ("Datacenter inconnu : x."), in the current language.</summary>
    public static string UnknownDatacenterText(string id) => string.Format(_Culture, Messages.Rapport_Refus_DatacenterInconnu, id);

    private static readonly (string Keyword, string Resource)[] _DefaultRings =
    [
        (ReportKeywordRules.EnLigne, nameof(Messages.Rapport_Anneau_EnLigne)), (ReportKeywordRules.TauxSauvegardes, nameof(Messages.Rapport_Anneau_Sauvegardes)),
        (ReportKeywordRules.RemplissageMoyen, nameof(Messages.Rapport_Anneau_Remplissage)), (ReportKeywordRules.Operations, nameof(Messages.Rapport_Anneau_Operations))
    ];

    /// <summary>
    ///     Label of a ring in the language of the mail: that of the starting layout, saved in the language of the person who
    ///     saved, is read in the reader's language; a label written by hand stays as is.
    /// </summary>
    public static string RingLabel(ReportRingDto ring)
    {
        var resource = _DefaultRings.FirstOrDefault(r => r.Keyword == ring.Keyword).Resource;
        if (resource is null || !Languages.Cultures.Any(c => string.Equals(Messages.ResourceManager.GetString(resource, c), ring.Label, StringComparison.Ordinal)))
            return ring.Label;
        return Messages.ResourceManager.GetString(resource, CultureInfo.CurrentUICulture) ?? ring.Label;
    }

    /// <summary>Short version: title, rings, recommendation and button only.</summary>
    public static IReadOnlyList<ReportBlockDto> Shorten(IReadOnlyList<ReportBlockDto> blocks)
    {
        ArgumentNullException.ThrowIfNull(blocks);
        static bool Keep(ReportBlockDto? b) => b?.Kind is ReportBlockKind.Title or ReportBlockKind.Rings or ReportBlockKind.Recommendation or ReportBlockKind.Button;
        return [.. blocks.Where(Keep)];
    }

    /// <summary>
    ///     Theme logo box in the mail banner (application address + address of the theme file); empty without a logo or without an application
    ///     address. A remote image: the alternative text remains the application name.
    /// </summary>
    internal static string Logo(string? baseUrl) =>
        MailPalette.Current.LogoPath is { } path && !string.IsNullOrWhiteSpace(baseUrl)
            ? $"""<td width="38" style="padding-right:10px"><img src="{E(baseUrl.TrimEnd('/') + path)}" height="28" alt="{E(AppIdentity.Name)}" style="display:block;border:0;height:28px;width:auto"></td>"""
            : "";

    /// <summary>
    ///     HTML of the mail shown in a page of wilco: ring images as data rather than attachments, logo asked to the site that is open and not
    ///     to the public address (another site for the browser when wilco is opened by an internal address).
    /// </summary>
    public static string ForBrowser(ReportMail mail, string? baseUrl)
    {
        ArgumentNullException.ThrowIfNull(mail);
        var html = mail.Images.Aggregate(mail.Html, (current, image) =>
            current.Replace($"cid:{image.Id}\"", $"data:image/png;base64,{Convert.ToBase64String(image.Png)}\"", StringComparison.Ordinal));
        return string.IsNullOrWhiteSpace(baseUrl) ? html : html.Replace($"src=\"{E(baseUrl.TrimEnd('/'))}/", "src=\"/", StringComparison.Ordinal);
    }

    /// <summary>
    ///     The mail: subject, HTML and plain text, ring images. <paramref name="baseUrl" />: public address of wilco (null: no
    ///     link); <paramref name="previous" />: figures of the previous report (keyword → value) for "What changed".
    /// </summary>
    public static ReportMail Render(ReportView view, ReportLayoutDto layout, bool shortVersion, string? baseUrl, IReadOnlyDictionary<string, double>? previous)
    {
        ArgumentNullException.ThrowIfNull(view);
        ArgumentNullException.ThrowIfNull(layout);
        var threshold = Threshold(layout);
        var values = ReportKeywordRules.Evaluate(view, layout.Keywords, threshold);
        var context = new Context(view, values, ReportKeywordRules.Texts(values), baseUrl, previous);
        var blocks = shortVersion ? Shorten(layout.Blocks) : layout.Blocks;

        var body = new StringBuilder();
        var text = new StringBuilder();
        foreach (var block in blocks)
        {
            body.Append("<tr><td style=\"padding:0 0 22px 0\">").Append(Block(context, block, text)).Append("</td></tr>");
            text.Append('\n');
        }

        var now = TimeZoneInfo.ConvertTime(view.Now, view.Zone);
        var stamp = now.ToString("dddd dd/MM · HH:mm", _Culture).Replace(" 0", " ", StringComparison.Ordinal);
        var html = $"""
            <!doctype html><html lang="{Entities.Localization.ResourceTexts.Current}"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width"></head>
            <body style="margin:0;padding:0;background:{Page}">
            <table role="presentation" width="100%" cellpadding="0" cellspacing="0" style="background:{Page};{Font};color:{Navy};font-size:13px">
            <tr><td align="center" style="padding:24px 8px">
            <table role="presentation" width="600" cellpadding="0" cellspacing="0" style="width:600px;max-width:100%;background:#FFFFFF;border-radius:16px">
            <tr><td style="background:{Navy};color:#FFFFFF;padding:18px 22px;border-radius:16px 16px 0 0">
            <table role="presentation" width="100%" cellpadding="0" cellspacing="0"><tr>
            {Logo(baseUrl)}<td style="{Font};font-weight:700;font-size:15px;color:#FFFFFF">{E(AppIdentity.Name)}</td>
            <td align="right" style="{Font};font-size:12px;color:#C9D2DD">{E(stamp)}</td></tr></table></td></tr>
            <tr><td style="padding:20px 22px 0 22px"><table role="presentation" width="100%" cellpadding="0" cellspacing="0">{body}</table></td></tr>
            <tr><td style="padding:0 22px 20px 22px;{Font};font-size:11px;color:{Muted}">{(string.IsNullOrWhiteSpace(baseUrl) ? "" : E(Messages.Rapport_Pied))}</td></tr>
            </table></td></tr></table></body></html>
            """;
        return new ReportMail(Subject(view, values, threshold), html, text.ToString().Trim() + "\n", context.Images);
    }

    /// <summary>"Semaine du 12 au 18/10 : 3 hôtes au-dessus de 80 %, sauvegardes 98 %".</summary>
    public static string Subject(ReportView view, IReadOnlyList<ReportKeywordValueDto> values, int threshold)
    {
        ArgumentNullException.ThrowIfNull(view);
        ArgumentNullException.ThrowIfNull(values);
        var parts = new List<string>();
        var stats = ReportMailRules.Backups(view.Data, ReportPeriod.Week, view.Now);
        var problems = stats.Failed + stats.Missed;
        if (problems > 0)
            parts.Add(Words.Format(problems, Messages.Rapport_Objet_UnPassage, Messages.Rapport_Objet_Passages));
        var hosts = ReportMailRules.AboveThreshold(view, threshold).Count;
        if (hosts > 0)
            parts.Add(string.Format(_Culture, Words.Of(hosts, Messages.Rapport_Objet_UnHote, Messages.Rapport_Objet_Hotes), hosts, threshold));
        var critical = view.Data.Findings.Count(f => f.Severity == HealthSeverity.Critical);
        if (critical > 0)
            parts.Add(Words.Format(critical, Messages.Rapport_Objet_UnCritique, Messages.Rapport_Objet_Critiques));
        if (values.FirstOrDefault(v => v.Name == ReportKeywordRules.TauxSauvegardes) is { Number: not null } rate)
            parts.Add(string.Format(_Culture, Messages.Rapport_Objet_Sauvegardes, rate.Text));
        // Non-breaking space before "%": the mail client does not split "75 %" at the end of a line.
        return string.Format(_Culture, Messages.Rapport_Objet, ReportMailRules.PeriodText(view.Now, view.Zone),
            parts.Count == 0 ? Messages.Rapport_Objet_RienASignaler : string.Join(", ", parts)).Replace(" %", " %", StringComparison.Ordinal);
    }

    // ============================================================================ objets

    private sealed class Context(ReportView view, IReadOnlyList<ReportKeywordValueDto> values, IReadOnlyDictionary<string, string> texts, string? baseUrl,
        IReadOnlyDictionary<string, double>? previous)
    {
        public ReportView View { get; } = view;
        public IReadOnlyList<ReportKeywordValueDto> Values { get; } = values;
        public IReadOnlyDictionary<string, string> Texts { get; } = texts;
        public IReadOnlyDictionary<string, double>? Previous { get; } = previous;
        public List<ReportImage> Images { get; } = [];

        /// <summary>Absolute address of a wilco path (a full address stays as is), null without a public address.</summary>
        public string? Url(string? path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return null;
            if (path.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || path.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                return path;
            return string.IsNullOrWhiteSpace(baseUrl) ? null : baseUrl.TrimEnd('/') + "/" + path.TrimStart('/');
        }

        public string Ring(int size, double? fraction, string color, string text, int thickness, double textHeight)
        {
            var id = $"anneau-{Images.Count + 1}";
            Images.Add(new ReportImage(id, RingImage.Png(size, fraction, color, text, thickness, textHeight)));
            return id;
        }
    }

    private static string Block(Context c, ReportBlockDto block, StringBuilder text) => block.Kind switch
    {
        ReportBlockKind.Title => Title(c, block, text),
        ReportBlockKind.Rings => Rings(c, block, text),
        ReportBlockKind.Recommendation => Recommendation(c, block, text),
        ReportBlockKind.AboveThreshold => Above(c, block, text),
        ReportBlockKind.ToSee => ToSee(c, block, text),
        ReportBlockKind.Hungry => Hungry(c, block, text),
        ReportBlockKind.Backups => Backups(c, block, text),
        ReportBlockKind.ToDo => Todo(c, block, text),
        ReportBlockKind.UsageByDatacenter => Usage(c, block, text),
        ReportBlockKind.Capacity => Capacity(c, block, text),
        ReportBlockKind.Changes => Changes(c, block, text),
        ReportBlockKind.Text => FreeText(c, block, text),
        ReportBlockKind.Html => FreeHtml(c, block, text),
        ReportBlockKind.Button => Button(c, block, text),
        _ => Columns(c, block, text)
    };

    private static string Title(Context c, ReportBlockDto block, StringBuilder text)
    {
        var data = c.View.Data;
        var title = string.IsNullOrWhiteSpace(block.Title) ? Messages.Rapport_Bloc_Titre : Replace(c, block.Title);
        var sub = string.Join(" · ", string.Format(_Culture, Messages.Rapport_Du, c.Texts[ReportKeywordRules.Periode]),
            Plural(data.Datacenters.Count, Messages.Rapport_UnDatacenter, Messages.Rapport_Datacenters), Plural(data.PbsServers.Count, "{0} PBS", "{0} PBS"),
            // The same VM count as everywhere in the mail (BackupProtectionRules: excluding templates and PBS), not that of everything Proxmox lists.
            Plural(data.Protection?.Guests ?? data.GuestCounts.Values.Sum(), "{0} VM", "{0} VM"));
        text.Append(title).Append('\n').Append(sub).Append('\n');
        return $"""<div style="{Font};font-size:20px;font-weight:700;color:{Navy}">{E(title)}<span style="color:{Accent}">.</span></div><div style="{Font};font-size:13px;color:{Muted};padding-top:4px">{E(sub)}</div>""";
    }

    private static string Rings(Context c, ReportBlockDto block, StringBuilder text)
    {
        var rings = block.Rings.Take(MaxRings).ToList();
        if (rings.Count == 0)
            return "";
        var width = 100 / rings.Count;
        var cells = new StringBuilder();
        foreach (var ring in rings)
        {
            var value = c.Values.FirstOrDefault(v => v.Name == ring.Keyword);
            var label = string.IsNullOrWhiteSpace(ring.Label) ? value?.Description ?? ring.Keyword : RingLabel(ring);
            var shown = value?.Text ?? "—";
            var color = value?.Fraction is not { } f ? "#C9D2DD" : value.HigherIsBetter ? f >= 0.95 ? Green : Orange : f >= UsageThresholds.Current.Warning ? Orange : Accent;
            var id = c.Ring(68, value?.Fraction, color, RingText(value), 7, 11);
            var link = c.Url(value?.Link);
            var detail = value?.Detail is { } d ? $"""<div style="{Font};font-size:11px;color:{Muted};line-height:1.3">{E(d)}</div>""" : "";
            var image = $"""<img src="cid:{id}" width="68" height="68" alt="{E(shown)}" style="display:block;margin:0 auto;border:0">""";
            cells.Append(_Culture, $"""<td align="center" valign="top" width="{width}%" style="padding:0 4px">{Wrap(link, image)}<div style="{Font};font-size:12px;font-weight:600;color:{Navy};padding-top:4px">{Wrap(link, E(label), Navy)}</div>{detail}</td>""");
            text.Append(label).Append(" : ").Append(shown).Append(value?.Detail is { } dt ? $" ({dt})" : "").Append('\n');
        }

        return $"""<table role="presentation" width="100%" cellpadding="0" cellspacing="0"><tr>{cells}</tr></table>""";
    }

    private static string Recommendation(Context c, ReportBlockDto block, StringBuilder text)
    {
        var (recommendation, link) = ReportMailRules.Recommendation(c.View);
        var title = string.IsNullOrWhiteSpace(block.Title) ? Messages.Rapport_Bloc_Recommandation : block.Title;
        text.Append(title).Append(" : ").Append(recommendation).Append('\n');
        var inner = $"""<div style="{Font};font-weight:700;color:{Navy}">{E(title)}</div><div style="{Font};color:{Navy};padding-top:2px">{E(recommendation)}</div>""";
        return $"""<table role="presentation" width="100%" cellpadding="0" cellspacing="0"><tr><td style="background:{MailPalette.Current.Soft};border-radius:10px;padding:9px 12px">{Wrap(c.Url(link), inner, Navy)}</td></tr></table>""";
    }

    private static string Above(Context c, ReportBlockDto block, StringBuilder text)
    {
        var title = string.IsNullOrWhiteSpace(block.Title) ? string.Format(_Culture, Messages.Rapport_Titre_AuDessus, block.Threshold) : block.Title;
        var hosts = ReportMailRules.AboveThreshold(c.View, block.Threshold)
            .Where(h => block.Datacenters.Count == 0 || block.Datacenters.Contains(h.Node.DatacenterId)).ToList();
        var html = new StringBuilder(Section(c, title, "/health", string.Format(_Culture, Messages.Rapport_Aide_AuDessus, block.Threshold)));
        text.Append(title).Append('\n');
        if (hosts.Count == 0)
        {
            text.Append(Messages.Rapport_AucunHote).Append('\n');
            return html.Append(Muted11(Messages.Rapport_AucunHote)).ToString();
        }

        var threshold = block.Threshold / 100d;
        html.Append("""<table role="presentation" width="100%" cellpadding="0" cellspacing="0">""");
        foreach (var row in hosts.Chunk(3))
        {
            html.Append("<tr>");
            foreach (var host in row)
            {
                var when = ReportMailRules.When(host, c.View.Zone);
                var cpu = c.Ring(46, host.CpuPeak, host.CpuPeak >= threshold ? Orange : Accent, ReportMailRules.Percent(host.CpuPeak), 5, 8);
                var ram = c.Ring(46, host.RamPeak, host.RamPeak >= threshold ? Orange : Accent, ReportMailRules.Percent(host.RamPeak), 5, 8);
                var inner = $"""
                    <div style="{Font};font-weight:700;font-size:13px;color:{Navy}">{E(host.Node.Name)}</div>
                    <div style="{Font};font-size:11px;color:{Muted};padding-bottom:6px">{E(host.Node.DatacenterName)}</div>
                    <table role="presentation" cellpadding="0" cellspacing="0" align="center"><tr>
                    <td align="center" style="padding:0 5px"><img src="cid:{cpu}" width="46" height="46" alt="CPU {E(ReportMailRules.Percent(host.CpuPeak))}" style="display:block;border:0"><div style="{Font};font-size:10px;color:{Muted}">CPU</div></td>
                    <td align="center" style="padding:0 5px"><img src="cid:{ram}" width="46" height="46" alt="RAM {E(ReportMailRules.Percent(host.RamPeak))}" style="display:block;border:0"><div style="{Font};font-size:10px;color:{Muted}">RAM</div></td>
                    </tr></table>
                    <div style="padding-top:6px"><span style="{Font};font-size:11px;color:#92400E;background:#FEF3C7;border-radius:999px;padding:2px 8px">{E(when)}</span></div>
                    """;
                html.Append(_Culture, $"""<td width="33%" valign="top" style="padding:0 5px 10px 0"><table role="presentation" width="100%" cellpadding="0" cellspacing="0"><tr><td align="center" style="background:#F6F8FB;border-radius:14px;padding:12px 10px">{Wrap(c.Url(AppLinks.Node(host.Node.DatacenterId, host.Node.Name)), inner, Navy)}</td></tr></table></td>""");
                text.Append("- ").Append(host.Node.Name).Append(" (").Append(host.Node.DatacenterName).Append(") : CPU ").Append(ReportMailRules.Percent(host.CpuPeak))
                    .Append(", RAM ").Append(ReportMailRules.Percent(host.RamPeak)).Append(", ").Append(when).Append('\n');
            }

            html.Append(string.Concat(Enumerable.Repeat("""<td width="33%"></td>""", 3 - row.Length))).Append("</tr>");
        }

        return html.Append("</table>").ToString();
    }

    private static string ToSee(Context c, ReportBlockDto block, StringBuilder text)
    {
        var title = string.IsNullOrWhiteSpace(block.Title) ? Messages.Rapport_Bloc_AVoir : block.Title;
        var findings = c.View.Data.Findings.Where(f => f.Severity is HealthSeverity.Critical or HealthSeverity.Warning)
            .OrderBy(f => f.Severity == HealthSeverity.Critical ? 0 : 1).ToList();
        var html = new StringBuilder(Section(c, title, "/health", null));
        text.Append(title).Append('\n');
        if (findings.Count == 0)
        {
            text.Append(Messages.Rapport_RienAVoir).Append('\n');
            return html.Append(Muted11(Messages.Rapport_RienAVoir)).ToString();
        }

        foreach (var finding in findings.Take(MaxSee))
        {
            var dot = finding.Severity == HealthSeverity.Critical ? "#B42318" : "#92400E";
            var line = finding.DatacenterName is { } dc ? $"{finding.LocalTitle} · {dc}" : finding.LocalTitle;
            html.Append(_Culture, $"""<div style="{Font};padding:2px 0"><span style="color:{dot}">●</span> {Wrap(c.Url(finding.Link), E(line), Navy)}</div>""");
            text.Append("- ").Append(line).Append('\n');
        }

        var more = findings.Count - MaxSee;
        if (more > 0)
            html.Append(Muted11(string.Format(_Culture, Messages.Rapport_EtAutres, more)));
        return html.ToString();
    }

    private static string Hungry(Context c, ReportBlockDto block, StringBuilder text)
    {
        var title = string.IsNullOrWhiteSpace(block.Title) ? Messages.Rapport_Bloc_Gourmandes : block.Title;
        var period = block.Period switch { ReportPeriod.Day => Messages.Rapport_SurLeJour, ReportPeriod.Month => Messages.Rapport_SurLeMois, _ => Messages.Rapport_SurLaSemaine };
        var groups = ReportMailRules.Hungry(c.View, block);
        var disk = block.Sort == ReportSort.Disk;
        var html = new StringBuilder(Section(c, title, block.Sort == ReportSort.Cpu ? "/inventory?sort=cpu" : "/inventory?sort=ram",
            block.ByDatacenter ? string.Format(_Culture, Messages.Rapport_Aide_ParDatacenter, period) : period));
        text.Append(title).Append('\n');
        if (groups.Count == 0)
        {
            text.Append(Messages.Rapport_AucuneVm).Append('\n');
            return html.Append(Muted11(Messages.Rapport_AucuneVm)).ToString();
        }

        const string th = "text-align:left;font-size:11px;font-weight:600;padding:5px 6px;border-bottom:1px solid #E3E7ED";
        html.Append(_Culture, $"""<table role="presentation" width="100%" cellpadding="0" cellspacing="0" style="{Font};font-size:12px;color:{Navy}"><tr><td style="{th};color:{Muted}">VM</td><td style="{th};color:{Muted}">{E(Messages.Rapport_Col_Cpu)}</td><td style="{th};color:{Muted}">{E(Messages.Rapport_Col_Ram)}</td>{(disk ? Th(th, Messages.Rapport_Col_Disque) : "")}</tr>""");
        foreach (var (datacenter, guests) in groups)
        {
            if (datacenter is not null)
            {
                html.Append(_Culture, $"""<tr><td colspan="{(disk ? 4 : 3)}" style="padding:10px 6px 5px 6px;font-size:11px;font-weight:600">{Wrap(c.Url(AppLinks.Datacenter(datacenter.Id)), E(datacenter.Name), Muted)}</td></tr>""");
                text.Append(datacenter.Name).Append('\n');
            }

            foreach (var g in guests)
            {
                var ram = g.MemTotal > 0
                    ? string.Format(_Culture, Messages.Rapport_Ram_PicSur, Short(g.MemAvg), Short(g.MemPeak), Short(g.MemTotal))
                    : string.Format(_Culture, Messages.Rapport_Ram_Pic, Short(g.MemAvg), Short(g.MemPeak));
                var cpu = string.Format(_Culture, Messages.Rapport_Cpu_Pic, ReportMailRules.Percent(g.CpuAvg), ReportMailRules.Percent(g.CpuPeak));
                const string td = "padding:5px 6px;border-top:1px solid #EDEFF2";
                var io = disk ? string.Format(_Culture, Messages.Rapport_Disque_Pic, MegabytesPerSecond(g.DiskAvg), MegabytesPerSecond(g.DiskPeak)) : "";
                html.Append(_Culture, $"""<tr><td style="{td};font-weight:600">{Wrap(c.Url(AppLinks.Guest(g.Guest.DatacenterId, g.Guest.VmId)), E(g.Guest.Name), Navy)}</td><td style="{td}">{E(cpu)}</td><td style="{td}">{E(ram)}</td>{(disk ? Td(td, io) : "")}</tr>""");
                text.Append("- ").Append(g.Guest.Name).Append(" : CPU ").Append(cpu).Append(", RAM ").Append(ram).Append(disk ? Text.T(", disque {0}", io) : "").Append('\n');
            }
        }

        return html.Append("</table>").ToString();
    }

    private static string Backups(Context c, ReportBlockDto block, StringBuilder text)
    {
        var title = string.IsNullOrWhiteSpace(block.Title) ? Messages.Rapport_Bloc_Sauvegardes : block.Title;
        var stats = ReportMailRules.Backups(c.View.Data, ReportPeriod.Week, c.View.Now);
        var html = new StringBuilder(Section(c, title, AppLinks.BackupPlanner(), null));
        text.Append(title).Append('\n');
        var planner = c.Url(AppLinks.BackupPlanner());
        var chips = new List<string>();
        var chipTexts = new List<string>();
        void Chip(int count, string format, string background, string color)
        {
            if (count == 0)
                return;
            var label = string.Format(_Culture, format, count);
            chips.Add($"""<span style="display:inline-block;{Font};font-size:12px;font-weight:600;background:{background};border-radius:999px;padding:3px 10px;margin:0 6px 6px 0">{Wrap(planner, E(label), color)}</span>""");
            chipTexts.Add(label);
        }

        Chip(stats.Ok, Words.Of(stats.Ok, Messages.Rapport_Chip_UneReussie, Messages.Rapport_Chip_Reussies), "#E8F5EC", "#15803D");
        Chip(stats.Warnings, Words.Of(stats.Warnings, Messages.Rapport_Chip_UnAvertissement, Messages.Rapport_Chip_Avertissements), "#FEF3C7", "#92400E");
        // Failed: the VMs whose last run failed (same rule as Reports › Backups); runs only for lack of a reading.
        if (c.View.Data.Protection is { } protection)
            Chip(protection.Failed, BackupProtectionRules.FailedFormat(protection.Failed), "#FDE8E7", "#B42318");
        else
            Chip(stats.Failed, Words.Of(stats.Failed, Messages.Rapport_Chip_UnEchec, Messages.Rapport_Chip_Echecs), "#FDE8E7", "#B42318");
        // To check: backed up only on a shared storage without a proven owner (orange, never green), in addition to the failure.
        if (c.View.Data.Protection is { Uncertain: > 0 } toCheck)
            Chip(toCheck.Uncertain, Text.T("{0} à vérifier"), "#FEF3C7", "#92400E");
        Chip(stats.Missed, Words.Of(stats.Missed, Messages.Rapport_Chip_UneNonLancee, Messages.Rapport_Chip_NonLancees), "#FDE8E7", "#B42318");
        if (chips.Count == 0)
        {
            chips.Add(Muted11(Messages.Rapport_AucunPassage));
            text.Append(Messages.Rapport_AucunPassage);
        }
        else
            text.Append(string.Join(", ", chipTexts));

        html.Append("<div>").Append(string.Concat(chips)).Append("</div>");
        text.Append('\n');

        var notes = new List<string>();
        // Runs that failed then not launched, named (backup · datacenter, day) and linked to their page.
        foreach (var (result, label) in new[] { (ReportRunResult.Failed, Messages.Rapport_EnEchec), (ReportRunResult.Missed, Messages.Rapport_NonLancee) })
        {
            var runs = c.View.Data.Runs.Where(r => r.Result == result && r.ScheduledAt >= c.View.Now - ReportMailRules.Length(ReportPeriod.Week))
                .OrderByDescending(r => r.ScheduledAt).ToList();
            if (runs.Count == 0)
                continue;
            string Name(ReportRunData r) => $"{r.Job} · {r.DatacenterName}, {TimeZoneInfo.ConvertTime(r.ScheduledAt, c.View.Zone).ToString("dddd", _Culture)}";
            var more = runs.Count > 3 ? " " + E(string.Format(_Culture, Messages.Rapport_EtAutres, runs.Count - 3)) : "";
            notes.Add(E(label) + " " + string.Join(", ", runs.Take(3).Select(r => Wrap(c.Url(r.Link), E(Name(r))))) + more + ".");
            text.Append(label).Append(' ').Append(string.Join(", ", runs.Take(3).Select(Name))).Append('\n');
        }

        var none = ReportMailRules.NoBackup(c.View);
        if (none.Count > 0)
        {
            var shown = none.Take(5).Select(n => Wrap(c.Url(AppLinks.Guest(n.DatacenterId, n.VmId)), E(n.Name)));
            var more = none.Count > 5 ? "<br>" + E(string.Format(_Culture, Messages.Rapport_EtAutres, none.Count - 5)) : "";
            notes.Add(E(string.Format(_Culture, Messages.Rapport_SansSauvegarde, c.View.NoBackupHours)) + "<br>" + string.Join("<br>", shown) + more);
            text.Append(string.Format(_Culture, Messages.Rapport_SansSauvegarde, c.View.NoBackupHours)).Append('\n')
                .Append(ObjectList.Lines(none.Take(5).Select(n => n.Name))).Append('\n');
        }

        if (notes.Count > 0)
            html.Append(_Culture, $"""<div style="{Font};font-size:12px;color:{Muted}">{string.Join(" ", notes)}</div>""");
        return html.ToString();
    }

    private static string Todo(Context c, ReportBlockDto block, StringBuilder text)
    {
        var title = string.IsNullOrWhiteSpace(block.Title) ? Messages.Rapport_Bloc_AFaire : block.Title;
        var todo = ReportMailRules.Todo(c.View);
        var html = new StringBuilder(Section(c, title, "/health", null));
        text.Append(title).Append('\n');
        if (todo.Count == 0)
        {
            text.Append(Messages.Rapport_RienAFaire).Append('\n');
            return html.Append(Muted11(Messages.Rapport_RienAFaire)).ToString();
        }

        foreach (var item in todo)
        {
            html.Append(_Culture, $"""<div style="{Font};padding:2px 0">{Wrap(c.Url(item.Link), E(item.Text).Replace("\n", "<br>", StringComparison.Ordinal), Navy)}</div>""");
            text.Append("- ").Append(item.Text).Append('\n');
        }

        return html.ToString();
    }

    private static string Usage(Context c, ReportBlockDto block, StringBuilder text)
    {
        var title = string.IsNullOrWhiteSpace(block.Title) ? Messages.Rapport_Bloc_Utilisation : block.Title;
        var html = new StringBuilder(Section(c, title, AppLinks.Datacenters, Messages.Rapport_Aide_Utilisation));
        text.Append(title).Append('\n');
        const string th = "text-align:left;font-size:11px;font-weight:600;padding:5px 6px;border-bottom:1px solid #E3E7ED";
        html.Append(_Culture, $"""<table role="presentation" width="100%" cellpadding="0" cellspacing="0" style="{Font};font-size:12px;color:{Navy}"><tr><td style="{th};color:{Muted}">{E(Messages.Rapport_Col_Datacenter)}</td><td style="{th};color:{Muted}">CPU</td><td style="{th};color:{Muted}">RAM</td><td style="{th};color:{Muted}">{E(Messages.Rapport_Col_Stockage)}</td></tr>""");
        HashSet<ReportStorageKind> pve = [ReportStorageKind.Proxmox, ReportStorageKind.Ceph];
        foreach (var dc in c.View.Data.Datacenters.Where(d => block.Datacenters.Count == 0 || block.Datacenters.Contains(d.Id)))
        {
            var cpu = ReportMailRules.Average(ReportMailRules.NodeSeries(c.View.Data, false, dc.Id, block.Period, c.View.Now));
            var ram = ReportMailRules.Average(ReportMailRules.NodeSeries(c.View.Data, true, dc.Id, block.Period, c.View.Now));
            var storage = ReportMailRules.Fill(c.View.Data, pve, dc.Id);
            const string td = "padding:6px;border-top:1px solid #EDEFF2";
            html.Append(_Culture, $"""<tr><td style="{td};font-weight:600">{Wrap(c.Url(AppLinks.Datacenter(dc.Id)), E(dc.Name), Navy)}</td><td style="{td}">{Bar(cpu)}</td><td style="{td}">{Bar(ram)}</td><td style="{td}">{Bar(storage)}</td></tr>""");
            text.Append("- ").Append(dc.Name).Append(" : CPU ").Append(Shown(cpu)).Append(", RAM ").Append(Shown(ram)).Append(", ")
                .Append(Messages.Rapport_Col_Stockage.ToLower(_Culture)).Append(' ').Append(Shown(storage)).Append('\n');
        }

        return html.Append("</table>").ToString();

        static string Shown(double? fraction) => fraction is { } f ? ReportMailRules.Percent(f) : "—";
    }

    private static string Capacity(Context c, ReportBlockDto block, StringBuilder text)
    {
        var title = string.IsNullOrWhiteSpace(block.Title) ? Messages.Rapport_Bloc_Capacite : block.Title;
        var html = new StringBuilder(Section(c, title, AppLinks.LoadReport, Messages.Rapport_Aide_Capacite));
        text.Append(title).Append('\n');
        var any = false;
        foreach (var dc in c.View.Data.Datacenters.Where(d => block.Datacenters.Count == 0 || block.Datacenters.Contains(d.Id)))
        {
            if (c.View.Data.Capacity.FirstOrDefault(x => x.DatacenterId == dc.Id) is not { } capacity)
                continue;
            foreach (var axis in ReportMailRules.CapacityAxes(capacity))
            {
                any = true;
                var name = axis.Axis switch { LoadAxis.Cpu => "CPU", LoadAxis.Ram => "RAM", _ => Messages.Rapport_Col_Stockage };
                var verdict = axis.Short ? Messages.Rapport_Capacite_Manque : Messages.Rapport_Capacite_Assez;
                var trend = axis.MonthsToFull is { } months
                    ? string.Format(_Culture, Messages.Rapport_Capacite_Plein, Math.Max(1, (int)Math.Round(months)))
                    : Messages.Rapport_Capacite_SansTendance;
                var line = $"{dc.Name} : {name} {ReportMailRules.Percent((axis.P95Percent ?? 0) / 100d)} (p95), {verdict}, {trend}";
                html.Append(_Culture, $"""<div style="{Font};font-size:12px;color:{Navy};padding:2px 0">{Wrap(c.Url(AppLinks.LoadReport), E(line), Navy)}</div>""");
                text.Append("- ").Append(line).Append('\n');
            }
        }

        if (!any)
        {
            html.Append(Muted11(Messages.Rapport_Capacite_Rien));
            text.Append(Messages.Rapport_Capacite_Rien).Append('\n');
        }

        return html.ToString();
    }

    /// <summary>Does the layout have the "Capacity" object? (otherwise the collection does not read the Load report)</summary>
    /// <summary>
    ///     The capacity read can be reused: requested, read for each datacenter and not empty; otherwise the next mail reads it again (the
    ///     "Capacity" block is no longer missing one time out of two).
    /// </summary>
    public static bool CapacityRead(bool asked, ReportDataDto data) =>
        asked && data is { CapacityIncomplete: false, Capacity.Count: > 0 };

    /// <summary>
    ///     Preview and test: a requested and read capacity is reused, even incomplete (the block says "incomplete"); only an empty
    ///     reading is redone. Sending always reads again.
    /// </summary>
    public static bool CapacityPreviewable(bool asked, ReportDataDto data) =>
        asked && data is not null && (data.CapacityIncomplete || data.Capacity.Count > 0);

    public static bool UsesCapacity(ReportLayoutDto layout) => AllBlocks(layout).Any(b => b.Kind == ReportBlockKind.Capacity);

    private static string Changes(Context c, ReportBlockDto block, StringBuilder text)
    {
        var title = string.IsNullOrWhiteSpace(block.Title) ? Messages.Rapport_Bloc_Changements : block.Title;
        var html = new StringBuilder(Section(c, title, null, c.Previous is null ? Messages.Rapport_Aide_PremierRapport : Messages.Rapport_Aide_Changements));
        text.Append(title).Append('\n');
        (string Keyword, string Label, bool Percent)[] lines =
        [
            (ReportKeywordRules.NbVm, Messages.Rapport_Change_Vm, false), (ReportKeywordRules.NbNoeuds, Messages.Rapport_Change_Noeuds, false),
            (ReportKeywordRules.RemplissageMoyen, Messages.Rapport_Change_Remplissage, true), (ReportKeywordRules.Ram, Messages.Rapport_Change_Ram, true),
            (ReportKeywordRules.TauxSauvegardes, Messages.Rapport_Change_Sauvegardes, true), (ReportKeywordRules.PointsAVoir, Messages.Rapport_Change_PointsAVoir, false),
            (ReportKeywordRules.Operations, Messages.Rapport_Change_Operations, false)
        ];
        foreach (var (keyword, label, percent) in lines)
        {
            if (c.Values.FirstOrDefault(v => v.Name == keyword) is not { Number: { } now } value)
                continue;
            string change;
            if (c.Previous?.TryGetValue(keyword, out var before) == true)
            {
                var delta = now - before;
                change = Math.Abs(delta) < 0.5
                    ? Messages.Rapport_Stable
                    : percent ? ReportKeywordRules.Points(delta / 100) : (delta > 0 ? "+" : "−") + Math.Abs(Math.Round(delta)).ToString("N0", _Culture);
            }
            else if (keyword == ReportKeywordRules.RemplissageMoyen && value.Detail is { } detail && c.Previous is null)
                change = detail;
            else
                continue;
            var line = $"{label} : {value.Text} ({change})";
            html.Append(_Culture, $"""<div style="{Font};padding:2px 0">{Wrap(c.Url(value.Link), E(line), Navy)}</div>""");
            text.Append("- ").Append(line).Append('\n');
        }

        return html.ToString();
    }

    private static string FreeText(Context c, ReportBlockDto block, StringBuilder text)
    {
        var body = ReportKeywordRules.Replace(block.Text ?? "", c.Texts, v => v);
        text.Append(body).Append('\n');
        var title = string.IsNullOrWhiteSpace(block.Title) ? "" : $"""<div style="{Font};font-size:14px;font-weight:700;color:{Navy};padding-bottom:4px">{E(Replace(c, block.Title))}</div>""";
        return title + $"""<div style="{Font};color:{Navy};line-height:1.5">{E(body).Replace("\n", "<br>", StringComparison.Ordinal)}</div>""";
    }

    private static string FreeHtml(Context c, ReportBlockDto block, StringBuilder text)
    {
        var html = ReportKeywordRules.Replace(block.Text ?? "", c.Texts, E);
        text.Append(WebUtility.HtmlDecode(Tag().Replace(html, " "))).Append('\n');
        return html;
    }

    private static string Button(Context c, ReportBlockDto block, StringBuilder text)
    {
        var label = string.IsNullOrWhiteSpace(block.Title) ? Messages.Rapport_Bloc_Bouton : block.Title;
        var url = c.Url(string.IsNullOrWhiteSpace(block.Url) ? "/" : block.Url);
        if (url is null)
            return "";
        text.Append(label).Append(" : ").Append(url).Append('\n');
        return $"""<table role="presentation" cellpadding="0" cellspacing="0"><tr><td style="background:{Accent};border-radius:10px;padding:10px 16px"><a href="{E(url)}" style="{Font};color:#FFFFFF;font-weight:600;text-decoration:none">{E(label)}</a></td></tr></table>""";
    }

    private static string Columns(Context c, ReportBlockDto block, StringBuilder text)
    {
        var left = block.Left is { Kind: not ReportBlockKind.TwoColumns } l ? Block(c, l, text) : "";
        var right = block.Right is { Kind: not ReportBlockKind.TwoColumns } r ? Block(c, r, text) : "";
        return $"""<table role="presentation" width="100%" cellpadding="0" cellspacing="0"><tr><td width="50%" valign="top" style="padding-right:8px">{left}</td><td width="50%" valign="top" style="padding-left:8px">{right}</td></tr></table>""";
    }

    // ============================================================================ morceaux

    private static string Section(Context c, string title, string? link, string? hint)
    {
        var head = $"""<div style="{Font};font-size:14px;font-weight:700;color:{Navy}">{Wrap(c.Url(link), E(title), Navy)}</div>""";
        return hint is null ? head + "<div style=\"height:6px;line-height:6px\">&nbsp;</div>" : head + $"""<div style="{Font};font-size:11px;color:{Muted};padding:2px 0 8px 0">{E(hint)}</div>""";
    }

    private static string Muted11(string text) => $"""<div style="{Font};font-size:12px;color:{Muted}">{E(text)}</div>""";

    /// <summary>Fill bar (visible background) and its percentage.</summary>
    private static string Bar(double? fraction)
    {
        if (fraction is not { } f)
            return "—";
        var width = (int)Math.Round(Math.Clamp(f, 0, 1) * 80);
        var color = f >= UsageThresholds.Current.Warning ? Orange : Accent;
        var fill = width > 0 ? $"""<td width="{width}" style="background:{color};height:6px;line-height:6px;font-size:0;border-radius:3px">&nbsp;</td>""" : "";
        var rest = width < 80 ? $"""<td width="{80 - width}" style="background:#E3E7ED;height:6px;line-height:6px;font-size:0">&nbsp;</td>""" : "";
        return $"""<table role="presentation" cellpadding="0" cellspacing="0" style="display:inline-table;vertical-align:middle"><tr>{fill}{rest}</tr></table> <span style="{Font};font-size:12px">{ReportMailRules.Percent(f)}</span>""";
    }

    /// <summary>Link without underline (given color, otherwise that of links); without an address, the content alone.</summary>
    private static string Wrap(string? url, string inner, string? color = null) =>
        url is null ? inner : $"""<a href="{E(url)}" style="color:{color ?? LinkColor};text-decoration:none">{inner}</a>""";

    /// <summary>Text of a ring: the value if the image can write it, otherwise its number.</summary>
    private static string RingText(ReportKeywordValueDto? value)
    {
        if (value is null)
            return "—";
        if (RingImage.Width(value.Text) > 0 && value.Text.All(ch => RingImage.Width(ch.ToString()) > 0 || ch == ' '))
            return value.Text;
        return value.Number is { } n ? Math.Round(n).ToString("0", _Culture) : "—";
    }

    /// <summary>Objects of the layout, those of the "Two columns" included.</summary>
    public static IEnumerable<ReportBlockDto> AllBlocks(ReportLayoutDto layout)
    {
        ArgumentNullException.ThrowIfNull(layout);
        return layout.Blocks.SelectMany(b => b.Kind == ReportBlockKind.TwoColumns ? new[] { b.Left, b.Right }.OfType<ReportBlockDto>() : [b]);
    }

    /// <summary>Threshold of the first "Above the threshold" object (columns included), 80% without it.</summary>
    public static int Threshold(ReportLayoutDto layout) => AllBlocks(layout).FirstOrDefault(b => b.Kind == ReportBlockKind.AboveThreshold)?.Threshold ?? 80;

    /// <summary>Does the layout show the recommendation (object, or keyword in a text)?</summary>
    public static bool UsesRecommendation(ReportLayoutDto layout) =>
        AllBlocks(layout).Any(b => b.Kind == ReportBlockKind.Recommendation
                                   || (b.Kind is ReportBlockKind.Text or ReportBlockKind.Html && ReportKeywordRules.Used(b.Text).Contains(ReportKeywordRules.Recommandation))
                                   || (b.Kind == ReportBlockKind.Rings && b.Rings.Any(r => r.Keyword == ReportKeywordRules.Recommandation)));

    /// <summary>Periods read for the VMs: those of the "The hungriest" objects.</summary>
    public static IReadOnlySet<ReportPeriod> GuestPeriods(ReportLayoutDto layout) =>
        AllBlocks(layout).Where(b => b.Kind == ReportBlockKind.Hungry).Select(b => b.Period).ToHashSet();

    private static string Plural(int count, string one, string many) => Words.Format(count, one, many);

    /// <summary>GB without a needless decimal: "4", "1,5".</summary>
    internal static string Short(double bytes)
    {
        var text = ReportMailRules.Gigabytes(bytes);
        var tail = _Culture.NumberFormat.NumberDecimalSeparator + "0";
        return text.EndsWith(tail, StringComparison.Ordinal) ? text[..^tail.Length] : text;
    }

    private static string Th(string style, string text) => $"""<td style="{style};color:{Muted}">{E(text)}</td>""";

    private static string Td(string style, string text) => $"""<td style="{style}">{E(text)}</td>""";

    private static string MegabytesPerSecond(double bytes) => (bytes / ByteUnits.Mib).ToString(bytes >= 100 * ByteUnits.Mib ? "0" : "0.0", _Culture);

    private static string Replace(Context c, string text) => ReportKeywordRules.Replace(text, c.Texts, v => v);

    private static string E(string? text) => WebUtility.HtmlEncode(text ?? "");

    [GeneratedRegex("<[^>]+>")]
    private static partial Regex Tag();
}
