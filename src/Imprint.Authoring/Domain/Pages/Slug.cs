using System.Text;
using System.Text.RegularExpressions;

namespace Imprint.Authoring.Domain.Pages;

/// <summary>
/// A URL path segment: lower-case kebab, 1–80 chars. Reserved names (published asset
/// folders) and anything that parses as a locale tag (locale URL prefixes) are
/// rejected so a page can never shadow <c>/assets/</c> or <c>/da/</c>.
/// </summary>
/// <remarks>
/// <para><b>Why a dot is in the alphabet.</b> Some addresses carry an identifier that is minted
/// elsewhere and printed verbatim on the artifact it names — a CAI rubric version
/// (<c>rubric-2026.08.19</c>) is stamped on every survey scored under it. A reader who copies that
/// string off a report has to be able to paste it into the URL and land on the right page; forcing
/// <c>rubric-2026-08-19</c> makes the address a near-miss of the identifier it addresses, which is
/// exactly the kind of transcription a person gets wrong.</para>
/// <para>Containment is unaffected, and still comes from the alphabet rather than from a traversal
/// check somebody has to remember to write. A segment must begin AND end with a letter or digit, so
/// <c>.</c> and <c>..</c> cannot be segments at all, and no segment can start with a dot (no hidden
/// files). <c>/</c> remains the only separator, so a dot can never introduce a new path level.</para>
/// </remarks>
public readonly partial record struct Slug
{
    [GeneratedRegex("^[a-z0-9](?:[a-z0-9.-]{0,78}[a-z0-9])?$")]
    private static partial Regex Shape();

    private static readonly string[] Reserved = ["assets", "css", "js", "widgets", "sitemap", "robots"];

    public string Value { get; }

    private Slug(string value) => Value = value;

    /// <summary>
    /// A segment that begins a path, and therefore shares a namespace with the locale prefix —
    /// <c>/da/</c> is a locale, so a page addressed <c>da</c> would shadow it.
    /// </summary>
    public static bool TryCreate(string? input, out Slug slug, out string? error) =>
        TryCreate(input, firstSegment: true, out slug, out error);

    /// <summary>
    /// A segment that is NOT the first in its path, where neither the locale nor the site-file reservation applies.
    /// </summary>
    /// <remarks>
    /// A locale only ever occupies the FIRST segment of a published URL, so <c>go</c> or <c>da</c>
    /// deeper in a path cannot shadow one. Applying the reservation at every depth refused real
    /// addresses for a collision that cannot happen: it rejected every two- and three-letter
    /// segment, which silently cost the corpus its Go and PHP field guides
    /// (<c>surveys/lang/go</c>, <c>surveys/lang/php</c>) and 64 repository pages — <c>nektos/act</c>,
    /// <c>junegunn/fzf</c>, <c>gin-gonic/gin</c> — while the pages that linked to them published
    /// happily, so the corpus linked to its own 404s.
    /// <para>The same holds for the site's own folders: <c>/assets/</c>, <c>/js/</c> and <c>/robots.txt</c> sit at the
    /// root, so only a first segment can shadow them. Refusing them deeper cost three repository pages on every
    /// sweep (<c>thirdweb-dev/js</c>, <c>trustwallet/assets</c>, <c>visose/robots</c>).</para>
    /// </remarks>
    public static bool TryCreateNested(string? input, out Slug slug, out string? error) =>
        TryCreate(input, firstSegment: false, out slug, out error);

    private static bool TryCreate(string? input, bool firstSegment, out Slug slug, out string? error)
    {
        slug = default;
        error = null;
        var candidate = input?.Trim().ToLowerInvariant() ?? string.Empty;
        if (!Shape().IsMatch(candidate))
        {
            error = "Slugs are 1–80 characters of lower-case letters, digits and hyphens.";
            return false;
        }

        if (firstSegment && Reserved.Contains(candidate))
        {
            error = $"'{candidate}' is reserved for published site files.";
            return false;
        }

        if (firstSegment && Locale.TryCreate(candidate, out _))
        {
            error = $"'{candidate}' looks like a language code, which is reserved for locale URLs.";
            return false;
        }

        slug = new Slug(candidate);
        return true;
    }

    /// <summary>Best-effort slug suggestion from a title (Danish-friendly: æ→ae ø→oe å→aa).</summary>
    public static string Suggest(string title)
    {
        var folded = title.ToLowerInvariant()
            .Replace("æ", "ae").Replace("ø", "oe").Replace("å", "aa")
            .Replace("ä", "ae").Replace("ö", "oe").Replace("ü", "ue").Replace("ß", "ss");

        var builder = new StringBuilder(folded.Length);
        var lastWasHyphen = true; // suppress leading hyphen
        foreach (var normalized in folded.Normalize(NormalizationForm.FormD))
        {
            var category = System.Globalization.CharUnicodeInfo.GetUnicodeCategory(normalized);
            if (category == System.Globalization.UnicodeCategory.NonSpacingMark)
            {
                continue; // strip diacritics
            }

            if (normalized is >= 'a' and <= 'z' or >= '0' and <= '9')
            {
                builder.Append(normalized);
                lastWasHyphen = false;
            }
            else if (!lastWasHyphen)
            {
                builder.Append('-');
                lastWasHyphen = true;
            }
        }

        var suggestion = builder.ToString().Trim('-');
        if (suggestion.Length > 80)
        {
            suggestion = suggestion[..80].Trim('-');
        }

        return TryCreate(suggestion, out _, out _) ? suggestion : $"page-{suggestion}".Trim('-');
    }

    public override string ToString() => Value;
}
