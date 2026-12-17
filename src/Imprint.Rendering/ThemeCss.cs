using System.Globalization;
using System.Text;
using Imprint.Authoring.Domain.Sites;

namespace Imprint.Rendering;

/// <summary>
/// Emits a <see cref="Theme"/> as CSS custom properties. <c>light-dark()</c> per color
/// token is the entire dark-mode implementation; <c>color-scheme</c> overrides via
/// <c>[data-theme]</c> serve the explicit toggle. Output is deterministic (properties
/// sorted ordinally) so the publisher's content hash only changes when the theme does.
/// </summary>
public static class ThemeCss
{
    private static string? _structuralCss;
    private static string? _marketingCss;
    private static string? _printCss;
    private static string? _resourceCenterCss;

    public static string Emit(Theme theme) => EmitFor(theme, ":root");

    /// <summary>
    /// Same variables under an arbitrary selector — the editor canvas scopes the site
    /// theme to the canvas root so site tokens and editor chrome never bleed into each
    /// other (docs/editor-ux.md §1).
    /// </summary>
    public static string EmitScoped(Theme theme, string selector) => EmitFor(theme, selector);

    /// <summary>
    /// The structural stylesheet (imprint-base.css) as a string. Embedded so the
    /// publisher can compose <c>site.css = Emit(theme) + StructuralCss</c> without
    /// depending on static-web-asset paths; the wwwroot copy of the same file serves
    /// the editor canvas.
    /// </summary>
    public static string StructuralCss => _structuralCss ??= LoadEmbedded("imprint-base.css");

    /// <summary>
    /// The marketing chrome + section-appearance layer (imprint-marketing.css), embedded
    /// and appended after the structural styles. It defines the derived design-token family
    /// the marketing look and the widget islands consume (bands, accent ramp, type scale,
    /// radii, shadows, self-hosted fonts) and styles the chrome (<c>.ip-site-header</c> …)
    /// and every named section appearance (<c>.ip-ap-*</c>). Token-driven throughout, so it
    /// re-skins with the site theme.
    /// </summary>
    public static string MarketingCss => _marketingCss ??= LoadEmbedded("imprint-marketing.css");

    /// <summary>
    /// The print stylesheet (imprint-print.css), embedded and appended last.
    ///
    /// <para>★ Its own sheet because print is a MEDIUM, not a layer. The rules began split between the
    /// structural and marketing sheets — each hiding what it styles — which read tidily but pushed
    /// imprint-base.css past the 8 KB structural budget and turned the deploy red. One sheet per medium keeps
    /// that budget meaning what it says, and gives the print rules a ceiling of their own.</para>
    ///
    /// <para>Load-bearing, not cosmetic: the guides' separate PDF pipeline was deleted on 2026-09-06 because
    /// its manuscript drifted behind the page it mirrored. Removing a second source is only honest while the
    /// remaining one prints.</para>
    /// </summary>
    public static string PrintCss => _printCss ??= LoadEmbedded("imprint-print.css");

    /// <summary>
    /// The resource center's index and article layout (imprint-resource-center.css), appended only on a
    /// resource-center site: every other site would pay for rules it never renders, against the
    /// stylesheet budget the performance test holds.
    /// </summary>
    public static string ResourceCenterCss => _resourceCenterCss ??= LoadEmbedded("imprint-resource-center.css");

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> SiteSheets = new(StringComparer.Ordinal);

    /// <summary>
    /// One product site's own brand rules (imprint-site-{slug}.css: Assure's and Assert's metallic looks
    /// and faces), appended only to that site's sheet; a site without a sheet of its own gets nothing.
    /// ★ Every site used to carry every product's rules in the marketing sheet, so each new product look
    /// spent the stylesheet budget of every other site, and Assert's tipped it over.
    /// </summary>
    public static string SiteCss(string siteName) => SiteSheets.GetOrAdd(LookSlug(siteName), slug =>
    {
        using var stream = typeof(ThemeCss).Assembly.GetManifestResourceStream($"Imprint.Rendering.styles.imprint-site-{slug}.css");
        if (stream is null)
        {
            return string.Empty;
        }

        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    });

    /// <summary>
    /// The faces a site's own sheet sets over the theme's stacks, as (role, family) pairs in the order
    /// headings, text, labels: Assure's sheet gives Figtree, Figtree and JetBrains Mono. A site without a
    /// sheet, or a sheet that leaves a role to the theme, gives nothing for it. The editor's Theme panel
    /// names these, because its own font pickers cannot show a face that only the site's sheet carries.
    /// </summary>
    public static IReadOnlyList<(string Role, string Family)> SiteFaces(string siteName)
    {
        var css = SiteCss(siteName);
        var faces = new List<(string, string)>();
        foreach (var (property, role) in new[] { ("--font-display", "Headings"), ("--font-ui", "Text"), ("--font-mono", "Labels") })
        {
            var match = System.Text.RegularExpressions.Regex.Match(css, property + @"\s*:\s*""([^""]+)""");
            if (match.Success)
            {
                faces.Add((role, match.Groups[1].Value));
            }
        }

        return faces;
    }

    /// <summary>
    /// Sites that wear ANOTHER site's look, by slug: the site's own sheet is the named site's sheet, its faces are
    /// that site's faces, and its body carries that site's hook as well as its own. A look is still keyed per site
    /// (one sheet per product); this lets a product that wears a sibling's kit take it whole instead of from a
    /// copy that would drift. The Canine Code Linter wears the Canine Code Analyzer's kit (brand source,
    /// docs/design/brand/ in kennel.canine.dev, 2026-12-17).
    /// </summary>
    private static readonly IReadOnlyDictionary<string, string> WornLooks = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["caninecodelinter"] = "caninecodeanalyzer",
    };

    /// <summary>The slug of the look a site wears: its own, or the one it wears (see <see cref="WornLooks"/>).
    /// It names the site's sheet (imprint-site-{look}.css) and its fonts (FontAssets.ForSite).</summary>
    public static string LookSlug(string siteName)
    {
        var own = SiteSlug(siteName);
        return WornLooks.TryGetValue(own, out var look) ? look : own;
    }

    /// <summary>The body's site hooks: <c>ip-site-{slug}</c>, and <c>ip-site-{look}</c> after it when the site wears
    /// another site's look, so that look's rules apply here and a rule of the site's own can still be keyed to it.</summary>
    public static string SiteClasses(string siteName)
    {
        var own = SiteSlug(siteName);
        var look = LookSlug(siteName);
        return look == own ? $"ip-site-{own}" : $"ip-site-{own} ip-site-{look}";
    }

    /// <summary>The site as a CSS hook and file name: "Canine Code Analyzer" becomes <c>caninecodeanalyzer</c>.</summary>
    public static string SiteSlug(string siteName) =>
        new([.. siteName.ToLowerInvariant().Where(c => char.IsAsciiLetterOrDigit(c) || c == '-')]);

    private static string EmitFor(Theme theme, string selector)
    {
        var props = new SortedDictionary<string, string>(StringComparer.Ordinal);

        foreach (var (name, token) in theme.Tokens)
        {
            props[$"--ip-{name}"] = $"light-dark({token.Light}, {token.Dark})";
        }

        var typography = theme.Typography;
        props["--ip-font-heading"] = FontStackCss(typography.Heading);
        props["--ip-font-body"] = FontStackCss(typography.Body);
        // A dedicated monospace var so code, tabular numerals and the marketing layer's
        // mono surfaces (the CAI numeral, evidence rows, band cutlines) can key off the
        // theme rather than a hard-coded stack. Always the curated Mono family.
        props["--ip-font-mono"] = FontStackCss(FontStack.Mono);
        props["--ip-radius"] = $"{typography.RadiusPx}px";
        // The Panels kicker rule is switched by `display`, not by `content` or `width`:
        // the label is an inline-flex box with a gap, so a zero-width pseudo-element would
        // still be a flex item and would leave the gap standing in front of every label.
        props["--ip-kicker-rule-display"] = typography.PanelKickerRule ? "inline-block" : "none";

        var spacing = typography.Spacing switch
        {
            SpacingScale.Compact => 0.8,
            SpacingScale.Spacious => 1.25,
            _ => 1.0,
        };
        foreach (var step in (int[])[1, 2, 3, 4, 6, 8])
        {
            // 4px per step before scaling — the familiar quarter-rem grid.
            props[$"--ip-space-{step}"] = Rem(step * 4 * spacing);
        }

        foreach (var (name, step) in (ReadOnlySpan<(string, int)>)[("sm", -1), ("base", 0), ("lg", 1), ("xl", 2), ("2xl", 3), ("3xl", 4), ("4xl", 5)])
        {
            props[$"--ip-text-{name}"] = FluidClamp(typography.BaseSizePx, typography.ScaleRatio, step);
        }

        var css = new StringBuilder(1024);
        css.Append(selector).Append(" {\n");
        css.Append("  color-scheme: light dark;\n");
        foreach (var (name, value) in props)
        {
            css.Append("  ").Append(name).Append(": ").Append(value).Append(";\n");
        }

        css.Append("}\n");
        css.Append(selector).Append("[data-theme=light] { color-scheme: light; }\n");
        css.Append(selector).Append("[data-theme=dark] { color-scheme: dark; }\n");
        return css.ToString();
    }

    /// <summary>
    /// Modular fluid type: size n = base × ratio^n at a 320px viewport, growing ~12%
    /// by 1280px. Linear interpolation between the two endpoints gives the clamp
    /// midterm; rem everywhere so browser font-size preferences still scale the site.
    /// </summary>
    private static string FluidClamp(int baseSizePx, double scaleRatio, int step)
    {
        const double growth = 1.12;
        const double fromVw = 320;
        const double toVw = 1280;

        var minPx = baseSizePx * Math.Pow(scaleRatio, step);
        var maxPx = minPx * growth;
        var slopeVw = (maxPx - minPx) / (toVw - fromVw) * 100;
        var interceptPx = minPx - (slopeVw / 100 * fromVw);
        return $"clamp({Rem(minPx)}, {Rem(interceptPx)} + {Number(slopeVw)}vw, {Rem(maxPx)})";
    }

    // rem is computed against the 16px root default; users who raise their browser
    // font size scale the whole site proportionally, which is the accessible behavior.
    private static string Rem(double px) => $"{Number(px / 16)}rem";

    private static string Number(double value) =>
        Math.Round(value, 4).ToString("0.####", CultureInfo.InvariantCulture);

    /// <summary>
    /// Curated system stacks (informed by modernfontstacks.com): zero requests, zero
    /// FOUT, present on every mainstream OS. Quoted names contain spaces; generic
    /// family always last.
    /// </summary>
    private static string FontStackCss(FontStack stack) => stack switch
    {
        FontStack.Sans => "system-ui, 'Segoe UI', Roboto, 'Helvetica Neue', Arial, sans-serif",
        FontStack.Humanist => "Seravek, 'Gill Sans Nova', Ubuntu, Calibri, 'DejaVu Sans', source-sans-pro, sans-serif",
        FontStack.Geometric => "'Avenir Next', Avenir, Montserrat, Corbel, 'Century Gothic', Futura, 'URW Gothic', system-ui, sans-serif",
        FontStack.Serif => "Charter, 'Bitstream Charter', 'Sitka Text', Cambria, Georgia, serif",
        FontStack.Slab => "Rockwell, 'Rockwell Nova', 'Roboto Slab', 'DejaVu Serif', 'Sitka Small', serif",
        FontStack.Mono => "ui-monospace, 'Cascadia Code', Menlo, Consolas, 'Source Code Pro', monospace",
        // Schibsted Grotesk — the one self-hosted family; the marketing layer's @font-face
        // provides the file, and the system sans is the fallback if it is ever absent.
        FontStack.Grotesk => "'Schibsted Grotesk', system-ui, 'Segoe UI', Roboto, 'Helvetica Neue', Arial, sans-serif",
        _ => "system-ui, sans-serif",
    };

    private static string LoadEmbedded(string fileName)
    {
        var resource = $"Imprint.Rendering.styles.{fileName}";
        using var stream = typeof(ThemeCss).Assembly.GetManifestResourceStream(resource)
            ?? throw new InvalidOperationException($"Embedded resource '{fileName}' is missing from Imprint.Rendering.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }
}
