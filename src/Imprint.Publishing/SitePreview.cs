using System.Text;
using System.Text.RegularExpressions;
using Imprint.Authoring.Domain;
using Imprint.Authoring.Domain.Sites;
using Imprint.Authoring.Projections;
using Imprint.EventSourcing;
using Microsoft.Extensions.Logging;

namespace Imprint.Publishing;

/// <summary>
/// Serves a reachable, published-STYLE preview of a site from the running app — the
/// full chrome + marketing CSS + hydrated islands the visitor will get, so the founder
/// can review the real thing at <c>/preview/{site}</c> before anything deploys.
/// </summary>
/// <remarks>
/// The published static output is origin-relative: it references <c>/css</c>, <c>/fonts</c>,
/// <c>/widgets</c> and <c>/media</c> with a leading slash, and each island's
/// <c>data-island</c> is a root-absolute module URL the loader <c>import()</c>s (a
/// <c>&lt;base&gt;</c> tag does not affect it). To serve several sites under one host we
/// render each site into its OWN preview folder and serve it under <c>/preview/{slug}/</c>,
/// rewriting every root-absolute URL in the HTML to that prefix. Assets are streamed from
/// the same folder, so the stylesheet, the fonts, the island bundles and their live
/// <c>api-base</c> fetches all resolve. Rendering is on demand: a hit re-renders the site's
/// authored pages only when an event has been committed since the last render, and its syndicated pages
/// are read from the site's live output, never rendered here.
/// </remarks>
public sealed class SitePreview(
    SitePublisher publisher,
    SiteOverview siteOverview,
    ProjectionEngine projections,
    string previewRoot,
    ILogger<SitePreview> logger,
    DeployPathResolver? deployPaths = null)
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    // The event position each site's preview folder was rendered at. A hit re-renders only when an event has been
    // committed since: nothing changed means nothing to render, however long ago the last render was.
    private readonly Dictionary<string, long> _renderedAt = new(StringComparer.Ordinal);

    /// <summary>A served preview file: the bytes and the content type to send.</summary>
    public sealed record PreviewFile(byte[] Bytes, string ContentType);

    /// <summary>
    /// The URL-safe key each site is reachable under (<c>/preview/{slug}</c>): the first
    /// token of the brand name lower-cased (watchdog / cai / assay), or the compact id as
    /// a stable fallback. A site is served under its slug only; its compact id is a way to
    /// FIND that slug (<see cref="SlugForId"/>), never a second address of its own.
    /// ★ ARCHIVED SITES HAVE NO PREVIEW. A retired site kept its address and its first word, so the old Assay site
    /// held /preview/assay/ and pushed the new one aside to /preview/assaypreview/. Only active sites are keyed and
    /// served; an archived site's folder is deleted by <see cref="Prune"/>.
    /// </summary>
    public IReadOnlyList<(string Slug, string Name)> Sites()
    {
        var slugs = Slugs();
        return [.. siteOverview.Active.Select(site => (slugs[site.Id.Compact], site.Name))];
    }

    /// <summary>
    /// The slug of the site whose compact id this is, so a request by id can be sent on to the one address the
    /// site has; null when no site has that id, or when the id is itself the slug.
    /// </summary>
    /// <remarks>
    /// ★ ONE ADDRESS PER SITE. The id used to serve the site as well, so every preview had two addresses
    /// (/preview/assaypreview/ and /preview/7330cf66…/), and a link to the id kept working after the site's name, and
    /// with it the address people were told, had moved on.
    /// </remarks>
    public string? SlugForId(string id)
    {
        var slugs = Slugs();
        return slugs.TryGetValue(id.ToLowerInvariant(), out var slug) && !string.Equals(slug, id, StringComparison.OrdinalIgnoreCase)
            ? slug
            : null;
    }

    /// <summary>
    /// Deletes every preview folder no site is served from any more: the folder of a deleted site, and the old
    /// folder of a site whose name (and so its slug) changed. Without it the old render stays on disk forever.
    /// </summary>
    public async Task Prune()
    {
        await _gate.WaitAsync();
        try
        {
            PruneUnderGate();
        }
        finally
        {
            _gate.Release();
        }
    }

    private void PruneUnderGate()
    {
        if (!Directory.Exists(previewRoot))
        {
            return;
        }

        var current = new HashSet<string>(Slugs().Values, StringComparer.OrdinalIgnoreCase);
        foreach (var folder in Directory.GetDirectories(previewRoot))
        {
            var name = Path.GetFileName(folder);
            if (current.Contains(name))
            {
                continue;
            }

            try
            {
                Directory.Delete(folder, recursive: true);
                _renderedAt.Remove(name);
                logger.LogInformation("Deleted the preview folder '{Folder}': no site is served from it.", name);
            }
            catch (IOException e)
            {
                logger.LogWarning(e, "Could not delete the unused preview folder '{Folder}'.", name);
            }
        }
    }

    /// <summary>
    /// Resolve and serve one path under a site's preview. <paramref name="site"/> is the
    /// slug; <paramref name="path"/> is the in-site request path (e.g.
    /// <c>""</c>, <c>"about/"</c>, <c>"css/site.ab12.css"</c>). Returns null when the site
    /// or file is not found. HTML is rewritten to the <c>/preview/{site}/</c> prefix.
    /// </summary>
    public async Task<PreviewFile?> Serve(string site, string path)
    {
        var resolved = Resolve(site);
        if (resolved is not { } r)
        {
            return null;
        }

        var (slug, siteId) = r;
        await EnsureRendered(slug, siteId);

        var outputDir = Path.Combine(previewRoot, slug);
        // Default document: a directory request serves its index.html.
        var relative = string.IsNullOrEmpty(path) || path.EndsWith('/')
            ? path + "index.html"
            : path;
        var full = Path.GetFullPath(Path.Combine(outputDir, relative));

        // Traversal guard: never serve outside the site's own preview folder.
        var rootWithSep = Path.GetFullPath(outputDir) + Path.DirectorySeparatorChar;
        if (!full.StartsWith(rootWithSep, StringComparison.Ordinal))
        {
            return null;
        }

        if (!File.Exists(full))
        {
            // A slugged directory with no trailing slash (e.g. /preview/watchdog/about):
            // retry as a directory index before giving up.
            var asDir = Path.GetFullPath(Path.Combine(outputDir, path, "index.html"));
            if (asDir.StartsWith(rootWithSep, StringComparison.Ordinal) && File.Exists(asDir))
            {
                full = asDir;
                relative = Path.Combine(path, "index.html");
            }
            else if (LiveFile(siteId, path) is { } live)
            {
                // Not in the preview folder: a syndicated page (or one of its assets), served as the site has it live.
                full = live;
            }
            else
            {
                return null;
            }
        }

        var bytes = await File.ReadAllBytesAsync(full);
        var contentType = ContentTypeOf(full);

        if (contentType.StartsWith("text/html", StringComparison.Ordinal))
        {
            var html = Encoding.UTF8.GetString(bytes);
            bytes = Encoding.UTF8.GetBytes(PreviewRewrite.Html(html, slug));
        }
        else if (contentType.StartsWith("text/css", StringComparison.Ordinal))
        {
            // The stylesheet references the self-hosted fonts as url(/fonts/…) — root
            // absolute, so they must be re-homed under the preview prefix too, or the
            // browser resolves them at the host root and they 404.
            var css = Encoding.UTF8.GetString(bytes);
            bytes = Encoding.UTF8.GetBytes(PreviewRewrite.Css(css, slug));
        }

        return new PreviewFile(bytes, contentType);
    }

    // Render the site into its preview folder if it has never been rendered, or an event has been committed since the
    // last render (so an edit shows on the next hit, and a hit with nothing new is a file read).
    private async Task EnsureRendered(string slug, SiteId siteId)
    {
        await _gate.WaitAsync();
        try
        {
            await projections.CatchUp();
            var position = projections.Position;
            if (_renderedAt.TryGetValue(slug, out var at) && at == position)
            {
                return;
            }

            // Preview reflects the latest AUTHORED state — catch the read models up first,
            // then render this one site to its own folder with no BaseUrl (origin-relative
            // output, which the rewrite then re-homes under /preview/{slug}/).
            PruneUnderGate();
            if (siteOverview.Get(siteId) is { } aggregate)
            {
                // IncludeDrafts is what makes this a preview rather than a mirror: an author asking
                // "how will this look" is asking about the page tree or post they have NOT published
                // yet, and every real deploy target still renders only what was approved.
                var target = new PublishTarget(
                    aggregate, Path.Combine(previewRoot, slug), BaseUrl: null, IncludeDrafts: true,
                    // Syndicated pages never carry a draft, and the CAI site has 27,079 of them: re-rendering them per
                    // edit made a preview hit take 101 s. Serve() reads them from the site's live output instead.
                    IncludeSyndicated: false);
                var report = await publisher.Synchronize(target);
                if (report.Errors.Count > 0)
                {
                    logger.LogWarning(
                        "Preview render of '{Slug}' completed with {Count} page error(s).", slug, report.Errors.Count);
                }
            }

            _renderedAt[slug] = position;
        }
        finally
        {
            _gate.Release();
        }
    }

    // The file a request names in the site's live output: the Production environment's folder, or the last one listed.
    private string? LiveFile(SiteId siteId, string path)
    {
        if (siteOverview.Get(siteId) is not { } site || site.Environments.Count == 0)
        {
            return null;
        }

        var environment = site.Environments.FirstOrDefault(e =>
            string.Equals(e.Name, "Production", StringComparison.OrdinalIgnoreCase)) ?? site.Environments[^1];
        var root = Path.GetFullPath(deployPaths?.Resolve(environment.Path) ?? environment.Path);
        var rootWithSep = root + Path.DirectorySeparatorChar;
        foreach (var candidate in new[] { path, Path.Combine(path, "index.html") })
        {
            var relative = string.IsNullOrEmpty(candidate) || candidate.EndsWith('/') ? candidate + "index.html" : candidate;
            var full = Path.GetFullPath(Path.Combine(root, relative));
            if (full.StartsWith(rootWithSep, StringComparison.Ordinal) && File.Exists(full))
            {
                return full;
            }
        }

        return null;
    }

    private (string Slug, SiteId Id)? Resolve(string site)
    {
        var slugs = Slugs();
        foreach (var s in siteOverview.Active)
        {
            var slug = slugs[s.Id.Compact];
            if (string.Equals(slug, site, StringComparison.OrdinalIgnoreCase))
            {
                return (slug, s.Id);
            }
        }

        return null;
    }

    private IReadOnlyDictionary<string, string> Slugs() =>
        PreviewSlugs.Assign([.. siteOverview.Active.Select(s => (s.Id.Compact, s.Name))]);

    private static string ContentTypeOf(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".html" => "text/html; charset=utf-8",
        ".css" => "text/css; charset=utf-8",
        ".js" => "text/javascript; charset=utf-8",
        ".json" => "application/json; charset=utf-8",
        ".svg" => "image/svg+xml; charset=utf-8",
        ".woff2" => "font/woff2",
        ".woff" => "font/woff",
        ".xml" => "application/xml; charset=utf-8",
        ".txt" => "text/plain; charset=utf-8",
        ".csv" => "text/csv; charset=utf-8",
        ".webp" => "image/webp",
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".gif" => "image/gif",
        ".webm" => "video/webm",
        ".ico" => "image/x-icon",
        _ => "application/octet-stream",
    };
}

/// <summary>
/// The pure URL re-homing used to serve a published site's origin-relative output under a
/// <c>/preview/{slug}/</c> prefix. Extracted from <see cref="SitePreview"/> so the rewrite
/// contract (which URLs move, which are left alone) is unit-testable without the app.
/// </summary>
internal static partial class PreviewRewrite
{
    /// <summary>
    /// Re-home every root-absolute URL in a preview page to <c>/preview/{slug}/</c>: the
    /// stylesheet, fonts, island bundles + their <c>data-island</c> module URLs, media, and
    /// the internal nav/canonical/home hrefs. Protocol-relative (<c>//host</c>) and absolute
    /// (<c>https://</c>) URLs, page anchors (<c>#</c>) and <c>mailto:</c>/<c>tel:</c> are left
    /// untouched — the live <c>api-base</c> fetch URL among them.
    /// </summary>
    public static string Html(string html, string slug)
    {
        var prefix = "/preview/" + slug + "/";
        // Match href="/…", src="/…", data-island="/…" (single leading slash only). The
        // leading slash is consumed by the pattern, so `url` is the path without it.
        var rehomed = AbsoluteUrlAttribute().Replace(html, m =>
        {
            var attr = m.Groups["attr"].Value;
            var quote = m.Groups["q"].Value;
            var url = m.Groups["url"].Value;
            return $"{attr}={quote}{prefix}{url}{quote}";
        });

        // ★ srcset / imagesrcset hold a list ("/a-480.webp 480w, /a-960.webp 960w") and every
        // root-absolute candidate in it moves too. Only src used to: a browser takes srcset over
        // src, so every picture on every preview page asked the site root for its file and
        // drew a broken image (seen 2026-11-01 on the canine.dev draft's portraits).
        return SrcsetAttribute().Replace(rehomed, m =>
        {
            var attr = m.Groups["attr"].Value;
            var quote = m.Groups["q"].Value;
            var list = SrcsetCandidate().Replace(m.Groups["list"].Value, c => c.Groups["lead"].Value + prefix);
            return $"{attr}={quote}{list}{quote}";
        });
    }

    /// <summary>
    /// Re-home the stylesheet's root-absolute <c>url(/…)</c> references (the self-hosted
    /// fonts) under <c>/preview/{slug}/</c>. <c>data:</c> URIs and absolute/protocol-relative
    /// urls are skipped by the single-leading-slash pattern, exactly as {@link Html} is.
    /// </summary>
    public static string Css(string css, string slug)
    {
        var prefix = "/preview/" + slug + "/";
        return CssRootUrl().Replace(css, m =>
        {
            var quote = m.Groups["q"].Value;
            var url = m.Groups["url"].Value;
            return $"url({quote}{prefix}{url}{quote})";
        });
    }

    // href / src / data-island whose value is a single-leading-slash path ("/x", never
    // "//host" or "https://"). The value capture stops at the closing quote.
    [GeneratedRegex("""(?<attr>href|src|data-island)=(?<q>["'])/(?!/)(?<url>[^"']*)\k<q>""", RegexOptions.IgnoreCase)]
    private static partial Regex AbsoluteUrlAttribute();

    // srcset / imagesrcset with its whole candidate list; the list capture stops at the closing quote.
    [GeneratedRegex("""(?<attr>srcset|imagesrcset)=(?<q>["'])(?<list>[^"']*)\k<q>""", RegexOptions.IgnoreCase)]
    private static partial Regex SrcsetAttribute();

    // The leading slash of one candidate URL in a srcset list (at its start or after a comma),
    // never "//host" or "https://". The slash is consumed, as above.
    [GeneratedRegex("""(?<lead>^|,\s*)/(?!/)""")]
    private static partial Regex SrcsetCandidate();

    // url("/x") / url('/x') in CSS — a single-leading-slash path only (data:/http(s):/
    // protocol-relative and bare url(/…) without quotes are all excluded). The published
    // stylesheet always quotes its font urls, so requiring quotes is safe and avoids
    // touching the many data: url()s the theme inlines.
    [GeneratedRegex("""url\((?<q>["'])/(?!/)(?<url>[^"']*)\k<q>\)""", RegexOptions.IgnoreCase)]
    private static partial Regex CssRootUrl();
}

/// <summary>
/// The preview folder and URL key of every site, unique across the roster.
/// </summary>
/// <remarks>
/// ★ WHY UNIQUE. The key was the first word of the brand alone, so "Canine", "Canine Blog" and "Canine Code Analyzer"
/// all rendered into <c>/preview/canine/</c>, and "Assay" and "Assay Preview" into <c>/preview/assay/</c>. Each
/// render synchronised the shared folder to its own output, deleting the other site's files: the fonts only one
/// site's sheet names (FontAssets.ForSite) answered 404, and a request under the shared key rendered whichever
/// site came first. A site keeps its first word when no other site shares it, so the existing addresses stay.
/// </remarks>
public static class PreviewSlugs
{
    /// <summary>Each site's key by compact id: its first word, else its whole name, else its compact id.</summary>
    public static IReadOnlyDictionary<string, string> Assign(IReadOnlyList<(string Id, string Name)> sites)
    {
        var first = sites.ToDictionary(s => s.Id, s => Clean(FirstWord(s.Name)), StringComparer.Ordinal);
        var shared = Repeated(first.Values);
        var named = sites.ToDictionary(
            s => s.Id, s => shared.Contains(first[s.Id]) ? Clean(s.Name) : first[s.Id], StringComparer.Ordinal);
        var clashing = Repeated(named.Values);
        return sites.ToDictionary(
            s => s.Id, s => named[s.Id].Length == 0 || clashing.Contains(named[s.Id]) ? s.Id : named[s.Id], StringComparer.Ordinal);
    }

    // The first word of the brand: "Watchdog" → "Watchdog", "Canine Code Analyzer" → "Canine".
    private static string FirstWord(string name) =>
        name.Split([' ', '\t', '—', '-', '·'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";

    // Kept to url-safe chars, lower-cased: "Canine Code Analyzer" → "caninecodeanalyzer".
    private static string Clean(string text) => new string(text.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();

    private static HashSet<string> Repeated(IEnumerable<string> slugs) =>
        [.. slugs.Where(s => s.Length > 0).GroupBy(s => s, StringComparer.Ordinal).Where(g => g.Count() > 1).Select(g => g.Key)];
}
