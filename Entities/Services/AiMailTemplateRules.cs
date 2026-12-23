using System.Globalization;
using System.Text.RegularExpressions;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     Backup mail template suggested by the AI (pure core, tested): instructions, message (wish and current template, without
///     any backup data), and cleanup of the answer (HTML only, without script or event handler).
/// </summary>
public static partial class AiMailTemplateRules
{
    public const int MaxWish = 1000;
    public const int MaxTemplate = 20000;

    public static string SystemPrompt =>
        "Tu écris le modèle HTML d'un mail envoyé après chaque passage d'une sauvegarde Proxmox, pour une équipe informatique française. "
        + "Réponds uniquement par le HTML, sans explication ni bloc de code. Styles en ligne (attribut style) seulement, largeur 600 px au plus, "
        + "police Segoe UI puis Arial ; couleurs par défaut : marine #0E1A2B, accent #BF551C, fond #EDEFF2. Pas de script, pas d'image distante, "
        + "pas de formulaire, jamais de bordure ou de barre colorée sur un seul côté d'un bloc. Garde les champs entre doubles accolades tels quels, "
        + "sans en inventer : " + string.Join(", ", BackupReportRules.Fields.Select(f => "{{" + f + "}}")) + ". Ce qu'ils contiennent : {{bilan}} « 24 réussies, "
        + "1 avertissement » ; {{periode}} « le 18/10, de 21:00 à 22:42 » ; {{duree}} et {{volume}} seuls ; {{chiffres}} « · 1 h 42 · 169,5 Go écrits » (déjà "
        + "précédé de « · », vide si le passage n'a pas eu lieu : ne pas l'utiliser avec {{duree}} ou {{volume}}) ; {{a_regarder}} et {{reussies}} sont des "
        + "blocs déjà mis en forme ; {{bouton}} est le bouton complet vers la page du passage (vide sans adresse) ; {{lien}} son adresse seule (attribut href).";

    /// <summary>Refusal of a request: wish empty or too long, current template too long.</summary>
    public static string? Validate(AiMailTemplateRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.Wish))
            return Messages.Ai_TemplateWishMissing;
        if (request.Wish.Length > MaxWish)
            return string.Format(CultureInfo.CurrentCulture, Messages.Ai_TemplateWishTooLong, MaxWish);
        return request.Current is { Length: > MaxTemplate } ? string.Format(CultureInfo.CurrentCulture, Messages.Ai_TemplateTooLong, MaxTemplate) : null;
    }

    public static string UserPrompt(AiMailTemplateRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var current = string.IsNullOrWhiteSpace(request.Current) ? BackupReportRules.DefaultTemplate : request.Current;
        return $"Souhait : {request.Wish.Trim()}\n\nModèle actuel à retoucher :\n{current}";
    }

    /// <summary>
    ///     HTML of the answer: code block removed, scripts, external styles and "on…" handlers stripped, "javascript:" links neutralized;
    ///     null if it is not HTML that uses at least one field.
    /// </summary>
    public static string? Clean(string? answer)
    {
        if (string.IsNullOrWhiteSpace(answer))
            return null;
        var html = Fence().Match(answer) is { Success: true } fenced ? fenced.Groups["body"].Value : answer;
        // Each removal can recompose what it removes (`o/onerror="x"nclick=` gives back "onclick="): repeat until the text no longer changes.
        string before;
        do
        {
            before = html;
            html = Script().Replace(html, "");
            html = LoneTag().Replace(html, "");
            html = Handler().Replace(html, "");
        } while (html != before);

        // "javascript:", "data:" or "vbscript:" address (even written as entities) → "#"; remote image removed.
        html = UrlAttribute().Replace(html, m => Unsafe(m.Groups["url"].Value) ? $"{m.Groups["name"].Value}=\"#\"" : m.Value);
        html = RemoteImage().Replace(html, "");
        html = html.Trim();
        return html.Length == 0 || html.Length > MaxTemplate || !html.Contains('<', StringComparison.Ordinal) || !html.Contains("{{", StringComparison.Ordinal)
            ? null
            : html;
    }

    [GeneratedRegex(@"```[a-zA-Z]*\s*\n(?<body>[\s\S]*?)```")]
    private static partial Regex Fence();

    private static bool Unsafe(string url)
    {
        var plain = new string([.. System.Net.WebUtility.HtmlDecode(System.Net.WebUtility.HtmlDecode(url)).Where(c => !char.IsWhiteSpace(c) && !char.IsControl(c))])
            .ToLowerInvariant();
        return plain.StartsWith("javascript:", StringComparison.Ordinal) || plain.StartsWith("data:", StringComparison.Ordinal)
               || plain.StartsWith("vbscript:", StringComparison.Ordinal);
    }

    [GeneratedRegex(@"<(script|iframe|object|embed|form|style|svg|math)\b[\s\S]*?</\1\s*>", RegexOptions.IgnoreCase)]
    private static partial Regex Script();

    [GeneratedRegex(@"</?(script|iframe|object|embed|form|link|meta|base|svg|math)\b[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex LoneTag();

    [GeneratedRegex(@"(?:[\s/]+|(?<=[""']))on[a-z]+\s*=\s*(""[^""]*""|'[^']*'|[^\s>]+)", RegexOptions.IgnoreCase)]
    private static partial Regex Handler();

    [GeneratedRegex(@"(?<name>href|src|action|formaction|xlink:href)\s*=\s*(""(?<url>[^""]*)""|'(?<url>[^']*)'|(?<url>[^\s>]+))", RegexOptions.IgnoreCase)]
    private static partial Regex UrlAttribute();

    [GeneratedRegex(@"<img\b[^>]*\bsrc\s*=\s*[""']?\s*(https?:)?//[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex RemoteImage();
}
