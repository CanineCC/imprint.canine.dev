using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using Imprint.Authoring.Domain;
using Imprint.Authoring.Domain.Assets;
using Imprint.Authoring.Domain.Pages;
using Imprint.Authoring.Domain.Posts;
using Imprint.Authoring.Domain.Sites;
using Imprint.Authoring.Features.Assets;
using Imprint.Authoring.Projections;
using Imprint.Authoring.Syndication;
using Imprint.Rendering;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using RenderMode = Imprint.Rendering.RenderMode;

namespace Imprint.Publishing;

/// <summary>One site rendered to one output folder, addressed by one base URL — the unit a publish pass acts on.</summary>
/// <param name="IncludeDrafts">Render draft state too: pages from their current draft trees
/// (published or not) and unpublished posts from their current markdown. Only the /preview
/// plane sets this: a preview exists to answer "how will this look" BEFORE the decision to
/// publish, and every real deploy target must show exactly what was approved.</param>
/// <param name="IncludeSyndicated">False only for the preview plane: syndicated pages never carry a draft, so the preview
/// serves them from the site's live output instead of re-rendering thousands of them on every edit.</param>
/// <param name="Announce">True only for the folder readers are served from: search engines are told what changed there
/// (<see cref="IndexNowAnnouncer"/>). A Test or Staging folder may have a public address too, and is never announced.</param>
public sealed record PublishTarget(
    Site Site, string OutputPath, string? BaseUrl, bool IncludeDrafts = false, bool IncludeSyndicated = true,
    bool Announce = false);

/// <summary>
/// The file-system projection: keeps an output folder equal to "the published state of
/// a site, rendered". <see cref="Synchronize(PublishTarget, CancellationToken)"/> is
/// idempotent and diff-driven — the publish manifest in that folder is the durable
/// checkpoint, staleness is manifest vs. current read models, and same inputs produce
/// byte-identical outputs (content hashes included), so an up-to-date pass writes
/// nothing at all. Each (site, folder) target converges independently against its own
/// manifest, which is what lets one site publish to several environment folders.
/// </summary>
public sealed class SitePublisher(
    PublishingOptions options,
    SiteOverview siteOverview,
    PublishedContent publishedContent,
    PublishedPosts publishedPosts,
    SyndicatedPageStore syndicated,
    AssetLibrary assetLibrary,
    BlockLibrary blockLibrary,
    WidgetRegistry widgetRegistry,
    IMediaStore mediaStore,
    PublisherStatus status,
    PublishGate gate,
    ILoggerFactory loggerFactory,
    IWidgetPrerenderSource? prerenderSource = null,
    IndexNowAnnouncer? announcer = null)
{
    private readonly ILogger _logger = loggerFactory.CreateLogger<SitePublisher>();

    /// <summary>
    /// Legacy single-site sync: the first-created site to the globally configured
    /// <see cref="PublishingOptions.OutputPath"/>. Retained for single-site installs and
    /// as the hosted service's fallback for a site with no environments configured.
    /// </summary>
    public Task<PublishReport> Synchronize(CancellationToken ct = default)
    {
        var site = siteOverview.Current;
        return site is null
            // Nothing exists to publish yet; report empty (the folder is left untouched
            // by the pass, which never runs) rather than sweeping a real output away.
            ? Task.FromResult(new PublishReport(0, 0, 0, 0, [], DateTimeOffset.UtcNow, TimeSpan.Zero))
            : Synchronize(new PublishTarget(site, options.OutputPath, options.BaseUrl, Announce: true), ct);
    }

    /// <summary>Render one site's published content to one output folder — the per-site, per-environment projection.</summary>
    public Task<PublishReport> Synchronize(PublishTarget target, CancellationToken ct = default) =>
        gate.RunExclusive(async () =>
        {
            var pass = new Pass(
                options, target.Site, target.OutputPath, target.BaseUrl, target.IncludeDrafts, target.IncludeSyndicated,
                publishedContent, publishedPosts, syndicated,
                assetLibrary, blockLibrary, widgetRegistry, mediaStore, loggerFactory, _logger,
                prerenderSource,
                // The key file travels with every real output, so a promoted copy carries it too.
                announcer is null || target.IncludeDrafts ? null : IndexNowKey.For(target.Site.Id));
            var report = await pass.Run(ct);
            status.Record(report);
            if (target.Announce)
            {
                announcer?.Announce(target.Site.Id, target.BaseUrl, report.ChangedPaths);
            }

            return report;
        }, ct);

    /// <summary>
    /// One synchronize pass over an immutable snapshot of the inputs. Read models
    /// mutate live while the publisher runs — an accepted race: the snapshot is taken
    /// version-first, so a torn read records an *older* version in the manifest than
    /// the data it rendered, and the next (debounced, CaughtUp-triggered) pass sees
    /// the version move and re-renders. The race converges instead of sticking.
    /// </summary>
    private sealed class Pass(
        PublishingOptions options,
        Site site,
        string outputPath,
        string? baseUrl,
        bool includeDrafts,
        bool includeSyndicated,
        PublishedContent publishedContent,
        PublishedPosts publishedPosts,
        SyndicatedPageStore syndicated,
        AssetLibrary assetLibrary,
        BlockLibrary blockLibrary,
        WidgetRegistry widgetRegistry,
        IMediaStore mediaStore,
        ILoggerFactory loggerFactory,
        ILogger logger,
        IWidgetPrerenderSource? prerenderSource,
        string? indexNowKey)
    {
        private sealed record PagePlan(
            PublishedPage Page,
            string? SlugPath,
            IReadOnlyList<string> Paths,
            IReadOnlyList<string> AssetHashes,
            IReadOnlyList<string> Dependencies,
            bool Stale);

        private readonly string _outputRoot = Path.GetFullPath(outputPath);
        private readonly string? _baseUrl = baseUrl?.TrimEnd('/');

        // Serializes a block definition's spec to a stable content hash. Node
        // polymorphism + value-object converters come from the authoring context.
        private static readonly System.Text.Json.JsonSerializerOptions BlockJson = CreateBlockJson();
        private readonly Dictionary<BlockDefinitionId, string> _blockHashes = [];

        private readonly Dictionary<PageId, string> _errors = [];
        /// <summary>
        /// The renderer's identity, as the module version id of the assembly the node views
        /// live in — a fresh GUID on every build that actually changes it, which is exactly
        /// the question being asked: "is this the code that produced the published markup?"
        /// Nothing weaker works: an assembly version is hand-maintained and would be forgotten,
        /// and hashing the views would miss a change in anything they call.
        /// </summary>
        private static readonly string RendererVersion =
            typeof(RenderContext).Assembly.ManifestModule.ModuleVersionId.ToString("N")[..16];

        private readonly HashSet<PageId> _failed = [];
        private readonly HashSet<string> _written = new(StringComparer.Ordinal);

        // The redirect pages this pass wrote, so the sweep keeps them (and only them).
        private readonly List<string> _redirectFiles = [];
        private int _filesWritten;
        private long _bytesWritten;

        // Snapshot state, filled by Run before any file is touched.
        private long _siteVersion;
        private string _siteName = "";
        private SiteKind _siteKind;
        private Locale _defaultLocale;
        private IReadOnlyList<Locale> _locales = [];
        private IReadOnlyList<NavigationItem> _navigation = [];
        private PageId? _explicitHomePageId;
        private IReadOnlyList<FooterLinkGroup> _footerGroups = [];
        private HeaderAction? _headerCta;
        private HeaderAction? _headerQuiet;
        private CopyLine? _copyLine;
        private Byline? _byline;
        private AssetId? _faviconAssetId;
        private AssetId? _headerLogoAssetId;
        private AssetId? _socialImageAssetId;
        private string? _faviconUrl;
        private string? _faviconSvg;
        private string? _logoUrl;
        private string? _logoSvg;
        private string? _socialImageUrl;
        private string? _llmsPreamble;
        private IReadOnlyList<string> _llmsExcludedPaths = [];
        private IReadOnlyList<string> _robotsDisallowedPaths = [];

        // Bounded so llms.txt stays a map a model reads whole, not a corpus dump.
        private const int MaxLlmsPages = 200;

        // llms-full.txt IS the corpus dump, so it is bounded by size rather than by page
        // count: what decides whether it is useful is whether it fits the context it gets
        // read into, and a thousand short pages cost less than fifty long ones. Counted in
        // chars, which for this content (overwhelmingly ASCII prose) tracks UTF-8 bytes
        // closely enough for a budget — it is a ceiling, not an exact byte guarantee.
        private const int MaxLlmsFullChars = 1_000_000;
        private IReadOnlyList<PublishedPage> _pages = [];
        private Dictionary<PageId, PublishedPage> _pageById = [];
        private Dictionary<PageId, string> _slugPathOf = [];
        private Dictionary<PageId, IReadOnlyList<string>> _pageWidgetTags = [];
        private Dictionary<string, WidgetDescriptor> _descriptors = [];
        private HashSet<string> _builtInWidgetTags = new(StringComparer.Ordinal);
        private SortedDictionary<string, (string RelativePath, string Hash, byte[] Bytes)> _widgetFiles = new(StringComparer.Ordinal);

        /// <summary>Publish-time widget bakes, keyed by <see cref="BakeKey"/>.</summary>
        private Dictionary<string, string> _prerendered = new(StringComparer.Ordinal);

        /// <summary>
        /// How many fragments this publish could not fetch — each one either kept its previous bake or
        /// fell back to a placeholder.
        /// </summary>
        /// <remarks>
        /// ★★ THE OTHER HALF OF KEEPING THE OLD BAKE. Keeping it stops a page going blank; on its own it
        /// would also let a page sit on last week's prices forever, because the only thing that re-bakes
        /// is a signal, and a signal that already fired will not fire again. So a publish that could not
        /// reach something SAYS SO in its report, and the hosted service keeps waking until a publish
        /// comes back clean. Never blank, and never quietly stale.
        /// </remarks>
        private int _staleBakes;

        /// <summary>
        /// Fetch and reduce every distinct widget bake this site needs. Never throws and never fails
        /// a publish: a URL that does not answer is simply absent from the result.
        /// </summary>
        private async Task<Dictionary<string, string>> BakeWidgetFragments(
            IReadOnlyList<PublishedPage> pages, CancellationToken ct)
        {
            var memory = new BakeMemory(_outputRoot, logger);
            if (prerenderSource is null)
            {
                return new Dictionary<string, string>(StringComparer.Ordinal);
            }

            // ★ KEYED BY (URL, TEMPLATE), NOT BY URL. Two widgets can read the SAME endpoint and render
            // different parts of it — the pricing page does exactly that: one section shows the packages
            // and another the self-hosted rows, both from /api/public/pricing. Keyed by URL alone the
            // second widget's template overwrote the first's, one rendering was produced, and both
            // sections looked it up: the page published two placeholders and nothing said why.
            var wanted = new HashSet<(string Url, string Template, string Context)>();
            foreach (var page in pages)
            {
                foreach (var widget in NodesOf(page).OfType<WidgetNode>())
                {
                    if (_descriptors.GetValueOrDefault(widget.Tag) is { Prerender.Length: > 0 } descriptor
                        && WidgetTemplate.Resolve(descriptor, descriptor.Prerender, widget.Props.Get) is { } url)
                    {
                        // ★ THE CONTEXT URL TAKES NO PROPS. It supplies facts shared by every card —
                        //   the band cutlines — rather than choosing a subject, so resolving it
                        //   against props would invite a per-instance fetch for an identical answer.
                        var context = WidgetTemplate.ContextUrl(descriptor, widget.Props.Get);
                        wanted.Add((url, descriptor.PrerenderTemplate ?? "", context));
                    }
                }
            }

            // One fetch per distinct URL even when several templates read it.
            var bodies = new Dictionary<string, string?>(StringComparer.Ordinal);
            var baked = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (url, template, context) in wanted
                         .OrderBy(w => w.Url, StringComparer.Ordinal)
                         .ThenBy(w => w.Template, StringComparer.Ordinal)
                         .ThenBy(w => w.Context, StringComparer.Ordinal))
            {
                if (!bodies.TryGetValue(url, out var body))
                {
                    body = await prerenderSource.FetchAsync(new Uri(url), ct).ConfigureAwait(false);
                    bodies[url] = body;
                }

                // Shares the same per-URL cache, so a context every card names is fetched ONCE.
                string? contextBody = null;
                if (context.Length > 0)
                {
                    if (!bodies.TryGetValue(context, out contextBody))
                    {
                        contextBody = await prerenderSource.FetchAsync(new Uri(context), ct).ConfigureAwait(false);
                        bodies[context] = contextBody;
                    }
                }

                var rendered = template.Length > 0
                    ? PrerenderTemplates.Render(template, body, url, contextBody)
                    : WidgetPrerender.Reduce(body);

                // A template with its own words in one of the site's other languages bakes that
                // language too; a page in it looks that bake up first (WidgetView).
                foreach (var language in _locales.Where(l => l != _defaultLocale)
                             .Select(l => WidgetTemplate.LanguageOf(l.Value)).Distinct(StringComparer.Ordinal))
                {
                    if (PrerenderTemplates.Speaks(template, language)
                        && PrerenderTemplates.Render(template, body, url, contextBody, language) is { Length: > 0 } spoken)
                    {
                        baked[WidgetTemplate.BakeKey(url, template, context, language)] = spoken;
                    }
                }

                var bakeKey = WidgetTemplate.BakeKey(url, template, context);
                if (rendered is { Length: > 0 })
                {
                    baked[bakeKey] = rendered;
                    memory.Remember(bakeKey, rendered);
                    logger.LogInformation(
                        "Prerendered {Chars} characters for {Url} via template '{Template}'.",
                        rendered.Length, url, template.Length > 0 ? template : "(reduce)");
                }
                else if (memory.Recall(bakeKey) is { Length: > 0 } remembered)
                {
                    // ★★ KEEP WHAT THE PAGE ALREADY HAD. The choice here is not between a bake and a
                    // placeholder — it is between the last prices that arrived and NO prices, and a
                    // published page is a static file that serves whichever we choose until something
                    // publishes it again. Stale is a smaller lie than absent. See BakeMemory for the
                    // afternoon this cost.
                    baked[bakeKey] = remembered;
                    _staleBakes++;
                    logger.LogWarning(
                        "Prerender produced nothing for {Url} via template '{Template}' ({Bytes} bytes fetched); "
                        + "KEEPING the last bake that worked ({Chars} characters). The publish is stale and will "
                        + "be retried until it is not.",
                        url, template.Length > 0 ? template : "(reduce)", body?.Length ?? 0, remembered.Length);
                }
                else
                {
                    // ★ SAY SO. A bake that produces nothing and has nothing remembered publishes the
                    // widget's fallback, which on a pricing page is a sentence where the prices should be.
                    // This is the honest answer for a page that has never had a bake, and only that.
                    _staleBakes++;
                    logger.LogWarning(
                        "Prerender produced nothing for {Url} via template '{Template}' ({Bytes} bytes fetched) "
                        + "and nothing is remembered; the widget publishes its fallback.",
                        url, template.Length > 0 ? template : "(reduce)", body?.Length ?? 0);
                }
            }

            return baked;
        }
        private PublishedAssetCatalog _assets = null!;
        private string _cssFile = "";

        public async Task<PublishReport> Run(CancellationToken ct)
        {
            var startedTimestamp = Stopwatch.GetTimestamp();
            Directory.CreateDirectory(_outputRoot);

            // Version FIRST, data after (see the class comment for why that order matters).
            _siteVersion = site.Version;
            _siteName = site.Name;
            _siteKind = site.Kind;
            var theme = site.Theme;
            _defaultLocale = site.DefaultLocale;
            _locales = [.. site.Locales];
            _navigation = [.. site.Navigation];
            _explicitHomePageId = site.HomePageId;
            _footerGroups = [.. site.FooterGroups];
            _headerCta = site.HeaderCta;
            _headerQuiet = site.HeaderQuiet;
            _copyLine = site.CopyLine;
            _byline = site.Byline;
            // Brand imagery is not necessarily referenced by any page, so its ids are
            // captured here and fed into the SAME published-asset catalog the page images
            // use (below). That copies their bytes into /assets/… and lets us resolve the
            // favicon/logo to a PUBLISHED /assets URL — one that exists in the deploy output
            // and the /preview plane, unlike the editor-only /media route.
            _faviconAssetId = site.FaviconAssetId;
            _headerLogoAssetId = site.HeaderLogoAssetId;
            _socialImageAssetId = site.SocialImageAssetId;
            _llmsPreamble = site.LlmsPreamble;
            _llmsExcludedPaths = [.. site.LlmsExcludedPaths];
            _robotsDisallowedPaths = [.. site.RobotsDisallowedPaths];
            // Only THIS site's published pages — a target folder holds exactly one site. Pages
            // syndicated from another system join them here and are otherwise indistinguishable:
            // same views, same chrome, same sitemap, same sweep. Everything the renderer learns,
            // they learn too, because there is only one renderer.
            _posts = includeDrafts
                ? publishedPosts.AllForSiteWithDrafts(site.Id, DateTimeOffset.UtcNow)
                : publishedPosts.AllForSite(site.Id);
            _pages =
            [
                // The preview plane asks for drafts, and that must cover PAGES, not only posts:
                // an author reviewing "how will this look" is reviewing the tree they just
                // edited. Every real deploy target keeps reading the published projection.
                .. includeDrafts
                    ? publishedContent.AllForSiteWithDrafts(site.Id)
                    : publishedContent.AllForSite(site.Id),
                .. includeSyndicated ? SyndicatedPagesOf(site.Id) : [],
                .. PostPagesOf(),
            ];
            _pageById = _pages.ToDictionary(page => page.Id);

            var oldManifest =
                PublishManifest.Load(Path.Combine(_outputRoot, PublishManifest.FileName)) ?? new PublishManifest();

            // ---- stylesheet: tokens + structural styles + the marketing chrome/appearance
            //      layer + the print sheet, one hashed file. Order matters: tokens define the
            //      vars the style layers consume; the marketing layer comes after the structural
            //      defaults so it can build on (and, where intended, override) them; the print
            //      sheet comes last so its paper-only rules win specificity ties by document
            //      order against the screen rules they are correcting.
            var cssText = CssSlim.Strip(
                ThemeCss.Emit(theme) + "\n" + ThemeCss.StructuralCss + "\n" + ThemeCss.MarketingCss
                + "\n" + ThemeCss.SiteCss(site.Name)
                + (site.Kind == SiteKind.ResourceCenter ? "\n" + ThemeCss.ResourceCenterCss : "")
                + "\n" + ThemeCss.PrintCss);
            var cssBytes = Encoding.UTF8.GetBytes(cssText);
            var cssHash = Hashing.Hash16(cssBytes);
            _cssFile = $"css/site.{cssHash}.css";

            _descriptors = WidgetManifest
                .Load(Path.Combine(options.WidgetsDirectory, "manifest.json"))
                .ToDictionary(descriptor => descriptor.Tag, StringComparer.Ordinal);
            _builtInWidgetTags = [.. _descriptors.Keys];

            // Approved submissions render exactly like built-ins — ResolveWidget emits the
            // same custom element. A built-in tag wins a collision (it can never be
            // shadowed), so only non-colliding approved tags are added.
            foreach (var approved in widgetRegistry.Approved)
            {
                if (!_builtInWidgetTags.Contains(approved.Tag))
                {
                    _descriptors[approved.Tag] = ApprovedWidgetDescriptors.ToDescriptor(approved);
                }
            }

            var ordered = OrderPages();
            ClaimPaths(ordered, oldManifest);

            // ---- per-page dependencies (blocks resolved: instance content lives in the definition).
            var pageAssetIds = ordered.ToDictionary(
                page => page.Id,
                page => (IReadOnlyList<AssetId>)
                    [.. NodesOf(page).SelectMany(AssetReferencesOf).Distinct()]);
            _pageWidgetTags = ordered.ToDictionary(
                page => page.Id,
                page => (IReadOnlyList<string>)
                    [.. NodesOf(page).OfType<WidgetNode>().Select(widget => widget.Tag).Distinct().Order(StringComparer.Ordinal)]);

            // ---- publish-time widget bakes. Distinct URLs only: the same pricing embed appears on
            // several pages and is worth exactly one request. A null result is simply absent from the
            // map, and WidgetView then renders the element as it always did — see WidgetPrerender.
            _prerendered = await BakeWidgetFragments(ordered, ct).ConfigureAwait(false);

            // Brand assets ride the same catalog as page images: their bytes land under
            // assets/ (CopyAssets) and stay unswept (DesiredFiles), so the published/preview
            // <link rel=icon>/<img> point at real files.
            var brandAssetIds = new[] { _faviconAssetId, _headerLogoAssetId, _socialImageAssetId }
                .Where(id => id.HasValue).Select(id => id!.Value);
            _assets = await PublishedAssetCatalog.Build(
                pageAssetIds.Values.SelectMany(ids => ids).Concat(brandAssetIds),
                assetLibrary, mediaStore, logger, ct,
                // The share card is fetched by link scrapers, not browsers. Several of
                // them (LinkedIn among them) skip a WebP og:image and fall back to a
                // no-image card, so this one asset also ships in the format it was
                // uploaded in.
                withOriginals: _socialImageAssetId is { } social ? [social] : []);

            // Now the catalog exists, resolve the brand imagery to its PUBLISHED /assets URL.
            _faviconSvg = FaviconSvg(_faviconAssetId);
            _faviconUrl = _faviconSvg is { } faviconSvg
                ? $"/favicon.svg?v={Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(faviconSvg)))[..16]}"
                : BrandPublishedUrl(_faviconAssetId, preferSmallest: true);
            _logoUrl = BrandPublishedUrl(_headerLogoAssetId, preferSmallest: false);
            _logoSvg = BrandInlineSvg(_headerLogoAssetId);
            _socialImageUrl = SocialImagePublishedUrl(_socialImageAssetId);
            await LoadWidgetBundles(ct);

            var plans = PlanPages(ordered, pageAssetIds, oldManifest, cssHash);

            // ---- render what is stale.
            var pagesRendered = await RenderStalePages(plans, ct);
            await using var renderServices = new ServiceCollection().BuildServiceProvider();
            await using (var renderer = new HtmlRenderer(renderServices, loggerFactory))
            {
                await WriteIfChanged("404.html", Encoding.UTF8.GetBytes(await RenderNotFound(renderer, ct)), ct);
            }

            // ---- fixed outputs.
            await WriteIfChanged(_cssFile, cssBytes, ct);
            foreach (var (file, xml) in BuildSitemaps(plans))
            {
                _sitemapFiles.Add(file);
                await WriteIfChanged(file, Encoding.UTF8.GetBytes(xml), ct);
            }

            await WriteIfChanged("robots.txt", Encoding.UTF8.GetBytes(BuildRobots()), ct);
            if (indexNowKey is not null)
            {
                await WriteIfChanged(indexNowKey + ".txt", Encoding.UTF8.GetBytes(indexNowKey), ct);
            }

            if (_faviconSvg is { } favicon)
            {
                await WriteIfChanged("favicon.svg", Encoding.UTF8.GetBytes(favicon), ct);
            }
            if (_posts.Count > 0)
            {
                // Only when there is something to syndicate: an empty feed is a broken promise a
                // reader's aggregator would keep polling.
                await WriteIfChanged("feed.xml", Encoding.UTF8.GetBytes(BuildFeed()), ct);
            }

            if (_siteKind == SiteKind.ResourceCenter)
            {
                // The search palette's index (rc-search.js): every listed article's words, fetched once
                // when a reader opens the search.
                await WriteIfChanged(ResourceCenterSearchFile, Encoding.UTF8.GetBytes(BuildResourceCenterSearch()), ct);
            }

            await WriteRedirects(plans, ct);
            await WriteIfChanged("llms.txt", Encoding.UTF8.GetBytes(BuildLlmsTxt(plans)), ct);
            await WriteIfChanged("llms-full.txt", Encoding.UTF8.GetBytes(BuildLlmsFullTxt(plans)), ct);
            await CopyFonts(ct);
            await CopyAssets(ct);
            await CopyWidgetBundles(ct);

            var desired = DesiredFiles(plans);
            await Precompress(desired, ct);

            // ---- the sweep: anything on disk not reachable from the desired state is
            // a leftover (unpublished page, rotated hash) and goes away.
            Sweep(desired);

            // ---- the checkpoint is written last: a crash before this point leaves the
            // old manifest in place, and the next pass simply redoes the missing work.
            var manifest = BuildManifest(plans, cssHash);
            await WriteIfChanged(PublishManifest.FileName, manifest.ToUtf8Json(), ct);

            // A set, not a scan per key: on a site of 27,000 syndicated pages the scan was 730 M string
            // compares and most of a 100 s preview render.
            var publishedKeys = _pageById.Keys.Select(id => id.Compact).ToHashSet(StringComparer.Ordinal);
            var pagesRemoved = oldManifest.Pages.Keys.Count(key => !publishedKeys.Contains(key));
            var errors = ordered
                .Where(page => _errors.ContainsKey(page.Id))
                .Select(page => new PublishReport.PageError(page.Id, _errors[page.Id]))
                .ToList();
            return new PublishReport(
                pagesRendered, pagesRemoved, _filesWritten, _bytesWritten, errors,
                DateTimeOffset.UtcNow, Stopwatch.GetElapsedTime(startedTimestamp))
            {
                StaleBakes = _staleBakes,
                ChangedPaths = manifest.PathsChangedSince(oldManifest, _unlisted.Select(id => id.Compact).ToHashSet(StringComparer.Ordinal)),
            };
        }

        // ------------------------------------------------------------------ planning

        /// <summary>
        /// Deterministic page order: home first, then navigation order, then slug, then
        /// id — the order path claims are resolved in when the manifest holds no memory
        /// of a previous owner.
        /// </summary>
        private List<PublishedPage> OrderPages()
        {
            var homeId = HomePageId();
            return
            [
                .. _pages
                    .OrderByDescending(page => homeId is { } home && page.Id == home)
                    .ThenBy(page => NavigationOrder(page.Id))
                    .ThenBy(page => page.PublicPath, StringComparer.Ordinal)
                    .ThenBy(page => page.Id.Compact, StringComparer.Ordinal),
            ];
        }

        /// <summary>
        /// The page rendered at the site root: the site's explicit choice, or — for a site
        /// that has never made one — the nav-first *published* page, which is what this meant
        /// before the choice existed. Without either there is no root page. Only a top-level
        /// DIRECT page link is a nav-first candidate — group headings and external links carry
        /// no page identity, which is why dropping the one plain link used to move the root.
        /// </summary>
        private PageId? HomePageId()
        {
            // The site's explicit choice wins, as long as that page is actually being
            // published — a root pointing at an unpublished page would emit no "/" at all.
            if (_explicitHomePageId is { } chosen && _pageById.ContainsKey(chosen))
            {
                return chosen;
            }

            foreach (var item in _navigation)
            {
                if (item.PageId is { } pageId && _pageById.ContainsKey(pageId))
                {
                    return pageId;
                }
            }

            return null;
        }

        private int NavigationOrder(PageId id)
        {
            for (var i = 0; i < _navigation.Count; i++)
            {
                if (_navigation[i].PageId == id)
                {
                    return i;
                }
            }

            return int.MaxValue;
        }

        private void ClaimPaths(List<PublishedPage> ordered, PublishManifest oldManifest)
        {
            var homeId = HomePageId();
            foreach (var group in ordered.GroupBy(page => homeId is { } home && page.Id == home ? "" : page.PublicPath))
            {
                var claimants = group.ToList();
                var winner = claimants[0];
                if (claimants.Count > 1)
                {
                    // Slug collision between published pages. First-in-wins: the page
                    // the checkpoint says already owned the path keeps it; a brand-new
                    // tie falls back to the deterministic order. BOTH pages get the
                    // error — the editor must show the problem on each of them.
                    var defaultPath = DirectoryPath(group.Key, _defaultLocale);
                    winner = claimants.FirstOrDefault(claimant =>
                            oldManifest.Pages.GetValueOrDefault(claimant.Id.Compact)?.Paths
                                .Contains(defaultPath, StringComparer.Ordinal) == true)
                        ?? claimants[0];
                    foreach (var claimant in claimants)
                    {
                        _errors[claimant.Id] =
                            $"The slug '{group.Key}' is used by more than one published page; only one can be served at {defaultPath}.";
                    }
                }

                _slugPathOf[winner.Id] = group.Key;
            }
        }

        /// <summary>
        /// Every same-site page a chrome link (nav — top-level or a group child — the
        /// footer columns, and the header actions) points at. Its label and href come from
        /// *that page's* published state (slug, title), which the site version does not
        /// cover, so each is a staleness input. External links carry no page identity.
        /// </summary>
        private IEnumerable<PageId> ChromePageLinks()
        {
            foreach (var item in _navigation)
            {
                // The Link, not item.PageId: a link into a section of a page still shows that
                // page's slug, so it is still a staleness input even though it is not that page.
                if (item.Link is PageLink { PageId: var topLevel })
                {
                    yield return topLevel;
                }

                foreach (var child in item.Children)
                {
                    if (child.PageId is { } childPage)
                    {
                        yield return childPage;
                    }
                }
            }

            foreach (var group in _footerGroups)
            {
                foreach (var link in group.Links)
                {
                    if (link.PageId is { } footerPage)
                    {
                        yield return footerPage;
                    }
                }
            }

            foreach (var action in new[] { _headerCta, _headerQuiet })
            {
                if (action?.PageId is { } actionPage)
                {
                    yield return actionPage;
                }
            }
        }

        /// <summary>
        /// The chrome (nav, footer, header) is shared markup rendered into every page, but
        /// its hrefs and labels come from *other pages'* published state (slug, title),
        /// which the site version does not cover. The manifest records each page's
        /// publishedVersion and paths, so "did anything a chrome link shows change?" is
        /// answerable from the checkpoint alone — when it did, every page is stale.
        /// </summary>
        private bool ChromeStale(PublishManifest oldManifest)
        {
            foreach (var pageId in ChromePageLinks().Distinct())
            {
                var old = oldManifest.Pages.GetValueOrDefault(pageId.Compact);
                if (_pageById.GetValueOrDefault(pageId) is not { } current ||
                    !_slugPathOf.TryGetValue(pageId, out var slugPath))
                {
                    if (old is { Paths.Count: > 0 })
                    {
                        return true; // the link just vanished from every page's chrome
                    }

                    continue;
                }

                if (old is null ||
                    old.PublishedVersion != current.PublishedVersion || // published title (the label) may have moved
                    !old.Paths.SequenceEqual(PathsOf(slugPath), StringComparer.Ordinal)) // the href moved
                {
                    return true;
                }
            }

            return false;
        }

        private List<PagePlan> PlanPages(
            List<PublishedPage> ordered,
            Dictionary<PageId, IReadOnlyList<AssetId>> pageAssetIds,
            PublishManifest oldManifest,
            string cssHash)
        {
            var plans = new List<PagePlan>(ordered.Count);
            var chromeStale = ChromeStale(oldManifest);
            foreach (var page in ordered)
            {
                var isOwner = _slugPathOf.TryGetValue(page.Id, out var slugPath);
                IReadOnlyList<string> paths = isOwner ? PathsOf(slugPath!) : [];
                var assetHashes = _assets.HashesOf(pageAssetIds[page.Id]);
                var dependencies = DependencyTokensOf(page);
                var old = oldManifest.Pages.GetValueOrDefault(page.Id.Compact);

                // A used widget's bundle "moved" when its current hash (or absence)
                // differs from what the page was rendered against.
                var widgetMoved = _pageWidgetTags[page.Id].Any(tag =>
                    (_widgetFiles.TryGetValue(tag, out var file) ? file.Hash : null) !=
                    oldManifest.WidgetBundles.GetValueOrDefault(tag));

                var stale =
                    old is null
                    || old.Error is not null // errored pages re-evaluate every pass, so transient failures retry
                    || _errors.ContainsKey(page.Id)
                    || old.PublishedVersion < page.PublishedVersion
                    || old.RenderedAtSiteVersion < _siteVersion
                    || chromeStale
                    || oldManifest.CssHash != cssHash
                    || oldManifest.RendererVersion != RendererVersion
                    || !old.Paths.SequenceEqual(paths, StringComparer.Ordinal)
                    || !old.AssetHashes.SequenceEqual(assetHashes, StringComparer.Ordinal)
                    || !old.Dependencies.SequenceEqual(dependencies, StringComparer.Ordinal)
                    || widgetMoved
                    || paths.Any(path => !File.Exists(FullPath(IndexFileOf(path))));

                plans.Add(new PagePlan(page, isOwner ? slugPath : null, paths, assetHashes, dependencies, stale));
            }

            return plans;
        }

        // ----------------------------------------------------------------- rendering

        private async Task<int> RenderStalePages(List<PagePlan> plans, CancellationToken ct)
        {
            var rendered = 0;
            await using var renderServices = new ServiceCollection().BuildServiceProvider();
            await using var renderer = new HtmlRenderer(renderServices, loggerFactory);
            foreach (var plan in plans)
            {
                if (!plan.Stale || plan.SlugPath is null)
                {
                    continue;
                }

                try
                {
                    // All locale variants render before anything is written, so a
                    // failing locale cannot leave the page half-updated on disk.
                    var files = new List<(string Relative, byte[] Bytes)>();
                    foreach (var locale in _locales)
                    {
                        var html = await RenderPage(renderer, plan.Page, plan.SlugPath, locale, ct);
                        files.Add((IndexFileOf(DirectoryPath(plan.SlugPath, locale)), Encoding.UTF8.GetBytes(html)));
                    }

                    foreach (var (relative, bytes) in files)
                    {
                        await WriteIfChanged(relative, bytes, ct);
                    }

                    rendered++;
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    // Never let one page take the publisher down. The failed page is
                    // withdrawn (its files sweep away — an honest 404 beats silently
                    // stale bytes) and the error surfaces in the manifest and editor.
                    logger.LogError(e, "Rendering page {PageId} failed; withdrawing it from the output.", plan.Page.Id);
                    _errors[plan.Page.Id] = $"Rendering failed: {e.Message}";
                    _failed.Add(plan.Page.Id);
                }
            }

            return rendered;
        }

        private async Task<string> RenderPage(
            HtmlRenderer renderer, PublishedPage page, string slugPath, Locale locale, CancellationToken ct)
        {
            var context = new RenderContext
            {
                Mode = RenderMode.Static,
                Locale = locale,
                DefaultLocale = _defaultLocale,
                ResolveAsset = _assets.Resolve,
                ResolvePagePath = id => _slugPathOf.TryGetValue(id, out var target) ? DirectoryPath(target, locale) : null,
                ResolveBlock = id => blockLibrary.Get(id)?.Spec,
                ResolveWidget = tag => _descriptors.GetValueOrDefault(tag),
                ResolveWidgetBundle = tag => _widgetFiles.TryGetValue(tag, out var file) ? $"/{file.RelativePath}" : null,
                ResolvePrerendered = key => _prerendered.GetValueOrDefault(key),
                // ★ THE SITE'S OWN ADDRESS TRAVELS WITH THE RENDER. A prop-rendered template sees
                //   only props, so a SITE-RELATIVE href in them ("/state-of-the-corpus/") is a
                //   destination it cannot name — and a link card could not tell "somewhere on this
                //   site" from "a document somewhere". Bound here because this is the one place that
                //   knows which site is being written.
                RenderFromProps = (template, props) =>
                    PrerenderTemplates.RenderFromProps(template, props, _baseUrl),
            };

            var chrome = new StaticPageChrome
            {
                Lang = locale.Value,
                Title = DocumentTitle(page, locale),
                MetaDescription = MetaDescriptionOf(page, locale),
                CanonicalHref = Absolute(DirectoryPath(slugPath, locale)),
                Alternates = AlternatesOf(slugPath),
                Social = SocialCardFor(page, slugPath, locale),
                JsonLd = JsonLdFor(page, slugPath, locale),
                RobotsDirective = _unlisted.Contains(page.Id) ? "noindex, follow" : null,
                StylesheetHref = $"/{_cssFile}",
                SiteName = _siteName,
                HomeHref = HomeHref(locale),
                Nav = NavItemsFor(page.Id, locale),
                HeaderCta = HeaderLinkFor(_headerCta, locale),
                HeaderQuiet = HeaderLinkFor(_headerQuiet, locale),
                FooterGroups = FooterColumnsFor(locale),
                CopyLine = CopyLineFor(locale),
                Byline = BylineFor(locale),
                FaviconUrl = _faviconUrl,
                LogoUrl = _logoUrl,
                LogoSvg = _logoSvg,
                ResourceCenterBrand = ResourceCenterBrandFor(locale),
                ResourceCenterMark = _siteKind == SiteKind.ResourceCenter ? ResourceCenterTemplates.Mark("canine") : null,
                ResourceCenterSearch = _siteKind == SiteKind.ResourceCenter ? ResourceCenterTemplates.HeaderSearch() : null,
                // Exact by construction: WidgetView emits data-island precisely when
                // the tag has a descriptor AND ResolveWidgetBundle returns a URL —
                // the same condition, so no second render pass is needed.
                IncludeIslandLoader = _pageWidgetTags[page.Id].Any(_widgetFiles.ContainsKey),
                IncludeSvgZoom = HasInlineSvg(page),
            };

            return await RenderDocument(renderer, chrome, context, page.Tree.Roots, content: null, ct);
        }

        private async Task<string> RenderNotFound(HtmlRenderer renderer, CancellationToken ct)
        {
            var chrome = new StaticPageChrome
            {
                Lang = _defaultLocale.Value,
                Title = $"Page not found · {_siteName}",
                MetaDescription = null,
                CanonicalHref = null, // a 404 has no canonical URL
                Alternates = [],
                // Nothing here is a page: no share card, no structured data, and an
                // explicit refusal to be indexed — the one page that needs to say so.
                Social = null,
                JsonLd = [],
                RobotsDirective = "noindex, follow",
                StylesheetHref = $"/{_cssFile}",
                SiteName = _siteName,
                HomeHref = "/",
                Nav = NavItemsFor(currentPage: null, _defaultLocale),
                HeaderCta = HeaderLinkFor(_headerCta, _defaultLocale),
                HeaderQuiet = HeaderLinkFor(_headerQuiet, _defaultLocale),
                FooterGroups = FooterColumnsFor(_defaultLocale),
                CopyLine = CopyLineFor(_defaultLocale),
                Byline = BylineFor(_defaultLocale),
                FaviconUrl = _faviconUrl,
                LogoUrl = _logoUrl,
                LogoSvg = _logoSvg,
                ResourceCenterBrand = ResourceCenterBrandFor(_defaultLocale),
                ResourceCenterMark = _siteKind == SiteKind.ResourceCenter ? ResourceCenterTemplates.Mark("canine") : null,
                IncludeIslandLoader = false,
            };

            RenderFragment body = builder =>
            {
                builder.OpenElement(0, "h1");
                builder.AddContent(1, "Page not found");
                builder.CloseElement();
                builder.OpenElement(2, "p");
                builder.OpenElement(3, "a");
                builder.AddAttribute(4, "href", "/");
                builder.AddContent(5, "Go to the front page");
                builder.CloseElement();
                builder.CloseElement();
            };

            return await RenderDocument(renderer, chrome, context: null, roots: [], body, ct);
        }

        private static async Task<string> RenderDocument(
            HtmlRenderer renderer,
            StaticPageChrome chrome,
            RenderContext? context,
            IReadOnlyList<Node> roots,
            RenderFragment? content,
            CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var html = await renderer.Dispatcher.InvokeAsync(async () =>
            {
                var parameters = ParameterView.FromDictionary(new Dictionary<string, object?>
                {
                    [nameof(StaticPageDocument.Chrome)] = chrome,
                    [nameof(StaticPageDocument.Ctx)] = context,
                    [nameof(StaticPageDocument.Roots)] = roots,
                    [nameof(StaticPageDocument.Content)] = content,
                });
                var root = await renderer.RenderComponentAsync<StaticPageDocument>(parameters);
                return root.ToHtmlString();
            });

            // HtmlRenderer emits the component markup only; the doctype is ours.
            return "<!doctype html>\n" + html;
        }

        // -------------------------------------------------------------------- chrome

        /// <summary>
        /// Resolve a brand asset id to a single PUBLISHED <c>/assets/…</c> URL from the
        /// asset catalog (whose bytes CopyAssets writes into the output). A favicon prefers
        /// the smallest raster variant; a logo prefers a modest header-height variant (the
        /// second-smallest, or the only one). Null id or an unresolvable/unready asset yields
        /// null, so the caller emits no favicon / falls back to the brand dot.
        /// </summary>
        /// <remarks>
        /// Raster (PNG/WebP) is fully supported. Vector brand images are NOT yet: the catalog
        /// only ever INLINES SVGs (no standalone <c>assets/</c> file), so there is no file URL
        /// to reference from <c>&lt;link rel="icon"&gt;</c> / the header <c>&lt;img&gt;</c>.
        /// A vector favicon/logo therefore resolves to null (graceful brand-dot fallback) —
        /// emitting an SVG file variant for brand vectors is a tracked follow-up.
        /// </remarks>
        private string? BrandPublishedUrl(AssetId? assetId, bool preferSmallest)
        {
            if (assetId is not { } id || _assets.Resolve(id) is not { } info)
            {
                return null;
            }

            // Raster brand image: pick a small (favicon) / modest (logo) published variant.
            // ImageVariants are ordered smallest-first by the catalog.
            if (info.Kind == AssetKind.Image && info.ImageVariants.Count > 0)
            {
                var pick = preferSmallest
                    ? info.ImageVariants[0]
                    : info.ImageVariants[Math.Min(1, info.ImageVariants.Count - 1)];
                return pick.Url;
            }

            // Vector (inline-only, no file) or any non-raster kind: no published file URL.
            return null;
        }

        /// <summary>
        /// A vector favicon as one standalone <c>favicon.svg</c>: the sanitized mark, its size attributes dropped so
        /// it fills the tab, and with a dark rendition both of them, the browser's colour scheme showing one, the
        /// way the header's mark follows the page. Null for a raster favicon or none.
        /// </summary>
        private string? FaviconSvg(AssetId? assetId)
        {
            if (assetId is not { } id || _assets.Resolve(id) is not { Kind: AssetKind.Vector, InlineSvg: { Length: > 0 } light } info)
            {
                return null;
            }

            if (info.DarkInlineSvg is not { Length: > 0 } dark)
            {
                return StandaloneSvg(light, null);
            }

            var box = SvgViewBox(light);
            return "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"" + (box ?? "0 0 100 100") + "\">"
                + "<style>.d{display:none}@media (prefers-color-scheme: dark){.l{display:none}.d{display:inline}}</style>"
                + NestedSvg(light, "l", box) + NestedSvg(dark, "d", box) + "</svg>";
        }

        private static readonly Regex SvgRoot = new("^\\s*<svg\\b([^>]*)>", RegexOptions.Compiled);
        private static readonly Regex SizeAttribute = new("\\s(?:width|height|class|x|y)=\"[^\"]*\"", RegexOptions.Compiled);

        private static string? SvgViewBox(string svg) =>
            SvgRoot.Match(svg) is { Success: true } root
            && Regex.Match(root.Groups[1].Value, "viewBox=\"([^\"]+)\"") is { Success: true } box
                ? box.Groups[1].Value
                : null;

        /// <summary>The mark as its own document: the namespace it needs, without the size it was drawn at.</summary>
        private static string StandaloneSvg(string svg, string? extra)
        {
            var root = SvgRoot.Match(svg);
            var attributes = SizeAttribute.Replace(root.Groups[1].Value, "");
            if (!attributes.Contains("xmlns=", StringComparison.Ordinal))
            {
                attributes = " xmlns=\"http://www.w3.org/2000/svg\"" + attributes;
            }

            return "<svg" + attributes + extra + ">" + svg[root.Length..];
        }

        /// <summary>One rendition placed over the whole favicon, in its own coordinates.</summary>
        private static string NestedSvg(string svg, string cssClass, string? outerBox)
        {
            var place = outerBox?.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries) is [var x, var y, var w, var h]
                ? $" x=\"{x}\" y=\"{y}\" width=\"{w}\" height=\"{h}\""
                : " width=\"100\" height=\"100\"";
            return StandaloneSvg(svg, $" class=\"{cssClass}\"{place}");
        }

        /// <summary>
        /// The header logo as sanitized inline SVG when the brand asset is a vector — the
        /// tracked follow-up the raster-only path above pointed at. Inlining is what lets a
        /// mark drawn in currentColor take the header's ink and follow the theme with no
        /// second rendition. The markup comes from the catalog's sanitize-and-recheck path,
        /// the same gate every inlined SvgNode passes.
        /// </summary>
        private string? BrandInlineSvg(AssetId? assetId) =>
            assetId is { } id && _assets.Resolve(id) is { Kind: AssetKind.Vector, InlineSvg: { Length: > 0 } svg }
                ? svg
                : null;

        /// <summary>
        /// The share card image, resolved to its LARGEST published variant — the opposite
        /// of the favicon's preference and the reason this is not just another
        /// <see cref="BrandPublishedUrl"/> call. Platforms want roughly 1200px wide and
        /// degrade to a text-only card below their minimum, so the widest render we have is
        /// always the right one. Vector and non-raster assets have no published file, so
        /// they resolve to null and no <c>og:image</c> is emitted at all.
        /// </summary>
        private string? SocialImagePublishedUrl(AssetId? assetId)
        {
            if (assetId is not { } id || _assets.Resolve(id) is not { } info)
            {
                return null;
            }

            // The unconverted upload when we asked for one: a WebP share card is silently
            // dropped by some scrapers, and a card that does not render is worth less than
            // a slightly larger PNG. Falls back to the widest variant if no original
            // shipped, which is still better than emitting nothing.
            if (info.OriginalUrl is { Length: > 0 } original)
            {
                return original;
            }

            // ImageVariants are ordered smallest-first by the catalog.
            return info is { Kind: AssetKind.Image, ImageVariants.Count: > 0 }
                ? info.ImageVariants[^1].Url
                : null;
        }

        /// <summary>The page's own title, without the site-name suffix the document title adds.</summary>
        private string PageTitle(PublishedPage page, Locale locale)
        {
            var title = page.MetaTitle.Resolve(locale, _defaultLocale);
            return title.Length > 0 ? title : page.Title.Resolve(locale, _defaultLocale);
        }

        private string DocumentTitle(PublishedPage page, Locale locale)
        {
            var title = PageTitle(page, locale);
            if (title.Length == 0 || string.Equals(title, _siteName, StringComparison.OrdinalIgnoreCase))
            {
                // "Canine Blog · Canine Blog" — what a blog site's index produced, because its
                // heading IS the site's name. A page named after its site is titled once.
                return _siteName;
            }

            if (_siteKind == SiteKind.ResourceCenter && title.StartsWith("Ask your AI about your codebase", StringComparison.Ordinal))
            {
                return _siteName;
            }

            return $"{title} · {_siteName}";
        }

        /// <summary>
        /// What a social platform or a model sees when handed the URL instead of the page.
        /// Derived from the same title and description the search snippet uses — the two
        /// describe one page, so authoring them separately only creates a way to disagree.
        /// </summary>
        private StaticPageChrome.SocialCard SocialCardFor(PublishedPage page, string slugPath, Locale locale)
        {
            var title = PageTitle(page, locale);
            return new StaticPageChrome.SocialCard(
                Title: title.Length > 0 ? title : _siteName,
                Description: MetaDescriptionOf(page, locale),
                // Open Graph has no base to resolve a relative reference against, so
                // without a configured origin an absent url beats an unusable one.
                Url: _baseUrl is null ? null : Absolute(DirectoryPath(slugPath, locale)),
                Type: "website",
                SiteName: _siteName,
                // Absolute or absent, for the same reason as the url above. The header logo
                // is deliberately never used as a stand-in: it is the wrong shape, and a
                // platform rejects it rather than cropping, which shows a broken card where
                // a clean text-only one would have done.
                ImageUrl: _baseUrl is null || _socialImageUrl is null ? null : Absolute(_socialImageUrl),
                Locale: OpenGraphLocale(locale));
        }

        /// <summary>
        /// og:locale is language_TERRITORY, not a bare language tag. A locale with no
        /// region cannot be expressed in that form, so it goes unstated rather than wrong.
        /// </summary>
        private static string? OpenGraphLocale(Locale locale) =>
            locale.Value.Split('-') is [{ Length: > 0 } language, { Length: > 0 } region]
                ? $"{language}_{region.ToUpperInvariant()}"
                : null;

        private IReadOnlyList<string> JsonLdFor(PublishedPage page, string slugPath, Locale locale)
        {
            var title = PageTitle(page, locale);
            return
            [
                StructuredData.PageGraph(
                    siteName: _siteName,
                    lang: locale.Value,
                    pageUrl: Absolute(DirectoryPath(slugPath, locale)),
                    homeUrl: Absolute(HomeHref(locale)),
                    title: title.Length > 0 ? title : _siteName,
                    description: MetaDescriptionOf(page, locale),
                    logoUrl: _logoUrl is null ? null : Absolute(_logoUrl),
                    isHome: HomePageId() == page.Id,
                    trail: TrailFor(slugPath, locale),
                    articleAuthor: page.Article?.Author,
                    articlePublished: page.Article?.Published),
            ];
        }

        /// <summary>
        /// The ancestor pages leading to this one, for the breadcrumb. Built from the slug
        /// path, and an ancestor segment that no page occupies is skipped rather than
        /// invented — a breadcrumb that names a page you cannot open is a broken promise.
        /// </summary>
        private IReadOnlyList<(string Name, string Url)> TrailFor(string slugPath, Locale locale)
        {
            if (slugPath.Length == 0)
            {
                return [];
            }

            var trail = new List<(string, string)> { (_siteName, Absolute(HomeHref(locale))) };
            var segments = slugPath.Split('/');
            var prefix = string.Empty;
            for (var i = 0; i < segments.Length - 1; i++)
            {
                prefix = prefix.Length == 0 ? segments[i] : $"{prefix}/{segments[i]}";
                if (PageAt(prefix) is { } ancestor)
                {
                    trail.Add((PageTitle(ancestor, locale), Absolute(DirectoryPath(prefix, locale))));
                }
            }

            return trail;
        }

        private Dictionary<string, PublishedPage>? _pageAtPath;

        // Claimed paths are unique by construction (ClaimPaths resolves collisions), so the
        // inverse of _slugPathOf is a function, not a multimap.
        private PublishedPage? PageAt(string slugPath) =>
            (_pageAtPath ??= _slugPathOf
                .Where(entry => _pageById.ContainsKey(entry.Key))
                .ToDictionary(entry => entry.Value, entry => _pageById[entry.Key]))
            .GetValueOrDefault(slugPath);

        private string? MetaDescriptionOf(PublishedPage page, Locale locale)
        {
            var description = page.MetaDescription.Resolve(locale, _defaultLocale);
            if (description.Length == 0)
            {
                // Fallback per the contract: better a title-shaped description than none.
                description = page.Title.Resolve(locale, _defaultLocale);
            }

            return description.Length > 0 ? description : null;
        }

        private IReadOnlyList<StaticPageChrome.Alternate> AlternatesOf(string slugPath) =>
        [
            .. _locales.Select(locale => new StaticPageChrome.Alternate(locale.Value, Absolute(DirectoryPath(slugPath, locale)))),
            new StaticPageChrome.Alternate("x-default", Absolute(DirectoryPath(slugPath, _defaultLocale))),
        ];

        private IReadOnlyList<StaticPageChrome.NavItem> NavItemsFor(PageId? currentPage, Locale locale)
        {
            var items = new List<StaticPageChrome.NavItem>();
            foreach (var item in _navigation)
            {
                if (item.IsGroup)
                {
                    var children = new List<StaticPageChrome.NavChild>();
                    foreach (var child in item.Children)
                    {
                        if (ResolveNavLink(child.Link, child.Label, locale) is not { } resolved)
                        {
                            continue; // an unpublished/collision-losing page child: absence beats a dead link
                        }

                        var (href, label, page) = resolved;
                        var description = child.Description?.Resolve(locale, _defaultLocale);
                        children.Add(new StaticPageChrome.NavChild(
                            label, href, string.IsNullOrEmpty(description) ? null : description, page == currentPage));
                    }

                    // A group whose every child dropped out is not rendered — an empty
                    // dropdown is worse than no menu.
                    if (children.Count == 0)
                    {
                        continue;
                    }

                    var groupLabel = item.Label?.Resolve(locale, _defaultLocale) ?? string.Empty;
                    items.Add(new StaticPageChrome.NavItem(groupLabel, Href: null, IsCurrent: false, children));
                    continue;
                }

                // Direct link. Unpublished, deleted or collision-losing page targets are
                // skipped: absence beats a dead link, and the editor shows why. (Render-
                // failed pages are NOT skipped — failures surface mid-loop and skipping
                // them would make sibling pages' markup depend on render order.)
                if (ResolveNavLink(item.Link, item.Label, locale) is not { } direct)
                {
                    continue;
                }

                var (directHref, directLabel, directPage) = direct;
                items.Add(new StaticPageChrome.NavItem(
                    directLabel, directHref, directPage == currentPage, Children: []));
            }

            return items;
        }

        /// <summary>
        /// Resolve a navigation/footer <see cref="Link"/> to a concrete href + label for a
        /// locale. A same-site page link yields its published directory path and its title
        /// (label override wins); an unpublished/collision-losing page link yields null so
        /// the caller drops it. An external link passes through verbatim with its label.
        /// </summary>
        private (string Href, string Label, PageId? Page)? ResolveNavLink(Link? link, LocalizedText? labelOverride, Locale locale)
        {
            switch (link)
            {
                case PageLink page:
                    if (!_slugPathOf.TryGetValue(page.PageId, out var slugPath))
                    {
                        return null;
                    }

                    var label = labelOverride?.Resolve(locale, _defaultLocale);
                    if (string.IsNullOrEmpty(label))
                    {
                        label = _pageById[page.PageId].Title.Resolve(locale, _defaultLocale);
                    }

                    // A section link is not the page: on the front page itself, "Independence"
                    // alongside "Home" must not both read as where you are, so only the
                    // whole-page link claims aria-current.
                    return (page.Href(DirectoryPath(slugPath, locale))!, label,
                        page.Fragment is null ? page.PageId : null);

                case ExternalLink external:
                    // The aggregate guarantees an external link carries a label.
                    return (external.Url, labelOverride?.Resolve(locale, _defaultLocale) ?? external.Url, null);

                default:
                    return null;
            }
        }

        private StaticPageChrome.HeaderLink? HeaderLinkFor(HeaderAction? action, Locale locale) =>
            action is null || ResolveNavLink(action.Link, action.Label, locale) is not { } resolved
                ? null
                : new StaticPageChrome.HeaderLink(resolved.Label, resolved.Href);

        private IReadOnlyList<StaticPageChrome.FooterColumn> FooterColumnsFor(Locale locale)
        {
            var columns = new List<StaticPageChrome.FooterColumn>();
            foreach (var group in _footerGroups)
            {
                var links = new List<StaticPageChrome.FooterEntry>();
                foreach (var link in group.Links)
                {
                    if (ResolveNavLink(link.Link, link.Label, locale) is { } resolved)
                    {
                        links.Add(new StaticPageChrome.FooterEntry(resolved.Label, resolved.Href));
                    }
                }

                // A column whose every link dropped out is omitted (all its targets gone).
                if (links.Count > 0)
                {
                    columns.Add(new StaticPageChrome.FooterColumn(group.Heading.Resolve(locale, _defaultLocale), links));
                }
            }

            return columns;
        }

        private string? CopyLineFor(Locale locale)
        {
            var copy = _copyLine?.Text.Resolve(locale, _defaultLocale);
            return string.IsNullOrEmpty(copy) ? null : copy;
        }

        // ★ THREE ANSWERS, not two. No byline set at all (null) keeps the publisher's historical default,
        //   so every site that has never thought about this renders exactly as it did. A byline whose name
        //   resolves to empty means "attribute this site to nobody" — which is a real choice for a site the
        //   publisher does not own — and is carried as an EMPTY name rather than as null, because null
        //   already means something else here.
        private StaticPageChrome.SiteByline? BylineFor(Locale locale)
        {
            if (_byline is null)
            {
                return null;
            }

            var name = _byline.Name.Resolve(locale, _defaultLocale) ?? string.Empty;
            return new StaticPageChrome.SiteByline(name, string.IsNullOrWhiteSpace(_byline.Url) ? null : _byline.Url);
        }

        private string HomeHref(Locale locale) =>
            HomePageId() is { } home && _slugPathOf.TryGetValue(home, out var slugPath)
                ? DirectoryPath(slugPath, locale)
                : "/";

        // --------------------------------------------------------------------- paths

        /// <summary>Public directory path of a page in a locale: <c>/</c>, <c>/about/</c>, <c>/da/</c>, <c>/da/about/</c>.</summary>
        private string DirectoryPath(string slugPath, Locale locale) =>
            locale == _defaultLocale
                ? slugPath.Length == 0 ? "/" : $"/{slugPath}/"
                : slugPath.Length == 0
                    ? $"/{locale.UrlSegment}/"
                    : $"/{locale.UrlSegment}/{slugPath}/";

        private IReadOnlyList<string> PathsOf(string slugPath) =>
        [
            DirectoryPath(slugPath, _defaultLocale),
            .. _locales.Where(locale => locale != _defaultLocale).Select(locale => DirectoryPath(slugPath, locale)),
        ];

        private static string IndexFileOf(string directoryPath)
        {
            var trimmed = directoryPath.Trim('/');
            return trimmed.Length == 0 ? "index.html" : $"{trimmed}/index.html";
        }

        private string Absolute(string path) => _baseUrl is null ? path : _baseUrl + path;

        /// <summary>
        /// A small page at each old address in the site's redirect table (<see cref="Site.Redirects"/>):
        /// an immediate refresh to the new address, the new address as canonical, and noindex, so a
        /// reader lands where the content now lives and a search engine moves its record there. Written
        /// only where no page of this pass occupies the path: a redirect can retire a page that has been
        /// unpublished, never hide one that is live. The pages are not in the sitemap or llms.txt,
        /// because they are not pages.
        /// </summary>
        private async Task WriteRedirects(List<PagePlan> plans, CancellationToken ct)
        {
            _redirectFiles.Clear();
            var occupied = plans
                .Where(plan => plan.SlugPath is not null)
                .Select(plan => plan.SlugPath!.Trim('/'))
                .ToHashSet(StringComparer.Ordinal);

            foreach (var redirect in site.Redirects)
            {
                var path = redirect.From.Trim('/');
                if (occupied.Contains(path))
                {
                    continue;
                }

                var target = redirect.To.StartsWith('/') ? Absolute(redirect.To) : redirect.To;
                var href = HtmlText.Encode(target);
                var html = "<!doctype html>\n<html lang=\"" + HtmlText.Encode(_defaultLocale.Value) + "\"><head><meta charset=\"utf-8\">"
                    + "<title>Moved</title><meta name=\"robots\" content=\"noindex\">"
                    + $"<meta http-equiv=\"refresh\" content=\"0; url={href}\"><link rel=\"canonical\" href=\"{href}\">"
                    + $"</head><body><p>This page has moved to <a href=\"{href}\">{href}</a>.</p></body></html>\n";
                var file = IndexFileOf(path);
                await WriteIfChanged(file, Encoding.UTF8.GetBytes(html), ct);
                _redirectFiles.Add(file);
            }
        }

        private string FullPath(string relative) => Path.Combine(_outputRoot, relative);

        // ---------------------------------------------------------------------- tree

        /// <summary>All nodes of a page including the content of placed blocks (resolved live, like rendering does).</summary>
        private IEnumerable<Node> NodesOf(PublishedPage page)
        {
            foreach (var node in page.Tree.All())
            {
                yield return node;
                if (node is BlockInstanceNode instance && blockLibrary.Get(instance.DefinitionId) is { } definition)
                {
                    // Overrides only rewrite text, so the definition's own asset and
                    // widget references are exactly what the instance renders.
                    foreach (var inner in PageTree.Flatten(definition.Spec))
                    {
                        yield return inner;
                    }
                }
            }
        }

        // The condition SvgView and ImageView inline on: an SVG or image node whose asset
        // resolves to sanitized markup. A button linking to an .svg file downloads it instead.
        private bool HasInlineSvg(PublishedPage page) =>
            NodesOf(page).Any(node => node switch
            {
                SvgNode { AssetId: { } svg } => _assets.Resolve(svg)?.InlineSvg is not null,
                ImageNode { AssetId: { } image } => _assets.Resolve(image)?.InlineSvg is not null,
                _ => false,
            });

        // Every asset a node makes the published page depend on. Media nodes carry theirs as
        // a prop; a button or a prose anchor carries it as an asset LINK — and collecting
        // those here is exactly what makes the linked file exist in the deploy output.
        private static IEnumerable<AssetId> AssetReferencesOf(Node node)
        {
            switch (node)
            {
                case ImageNode { AssetId: { } image }:
                    yield return image;
                    break;
                case VideoNode { AssetId: { } video }:
                    yield return video;
                    break;
                case SvgNode { AssetId: { } svg }:
                    yield return svg;
                    break;
                case ButtonNode { LinkTo: AssetLink button }:
                    yield return button.AssetId;
                    break;
                case RichTextNode richText:
                    foreach (var (_, html) in richText.Html.Values)
                    {
                        foreach (var id in RichTextHtml.AssetReferences(html))
                        {
                            yield return id;
                        }
                    }

                    break;
                case TableNode table:
                    foreach (var cell in table.InlineHtmlCells)
                    {
                        foreach (var (_, html) in cell.Values)
                        {
                            foreach (var id in RichTextHtml.AssetReferences(html))
                            {
                                yield return id;
                            }
                        }
                    }

                    break;
            }
        }

        private static System.Text.Json.JsonSerializerOptions CreateBlockJson()
        {
            var options = new System.Text.Json.JsonSerializerOptions();
            options.Converters.Add(new EventSourcing.GuidIdJsonConverterFactory());
            Authoring.AuthoringJson.Configure(options);
            return options;
        }

        /// <summary>
        /// The cross-aggregate dependency tokens of a page (docs/publishing.md staleness):
        /// the resolved path of every page it links to, and a content hash of every block
        /// definition it instances. A change in either invalidates the page even though
        /// its own version and the chrome version did not move.
        /// </summary>
        private IReadOnlyList<string> DependencyTokensOf(PublishedPage page)
        {
            var tokens = new SortedSet<string>(StringComparer.Ordinal);

            // A syndicated page has no aggregate and therefore no version to compare — it is created with
            // PublishedVersion 0 and stays there, so "old.PublishedVersion < page.PublishedVersion" is
            // 0 < 0 for its whole life. Without this token such a page renders ONCE, when it first appears,
            // and every later push is stored and never re-rendered: the producer reports "955 changed" and
            // the site keeps serving the first version until something site-wide (a chrome edit, a CSS or
            // renderer change) happens to re-render everything. Its content hash IS its version.
            // ★ WHAT MAKES "UP TO DATE" WORK WITHOUT ANYONE REPUBLISHING BY HAND. A widget bake is
            // fetched from another service, so its content can change while nothing in this site's
            // own data moved. Hashing it into the page's dependencies means the next pass sees the
            // page as stale and re-renders it — any pass, from any trigger, converging on current
            // data rather than on whoever remembered to press publish.
            foreach (var widget in NodesOf(page).OfType<WidgetNode>())
            {
                if (_descriptors.GetValueOrDefault(widget.Tag) is { Prerender.Length: > 0 } descriptor
                    && WidgetTemplate.Resolve(descriptor, descriptor.Prerender, widget.Props.Get) is { } url
                    && _prerendered.TryGetValue(
                        WidgetTemplate.BakeKey(url, descriptor.PrerenderTemplate,
                            WidgetTemplate.ContextUrl(descriptor, widget.Props.Get)),
                        out var bakedMarkup))
                {
                    tokens.Add($"bake:{url}:{descriptor.PrerenderTemplate}:{Hashing.Hash16(Encoding.UTF8.GetBytes(bakedMarkup))}");
                }
            }

            if (_syndicatedHashes.TryGetValue(page.Id, out var contentHash))
            {
                tokens.Add($"syndicated:{contentHash}");
            }

            // Exactly the same problem, for the same reason: a post page is created with
            // PublishedVersion 0 and stays there, so the version comparison is 0 < 0 for its whole
            // life. Without this token a post renders once and every later re-publish is stored and
            // never re-rendered — the editor would say "Published" over a page still showing the
            // first draft. The publish instant is its version.
            if (_postStamps.TryGetValue(page.Id, out var stamp))
            {
                tokens.Add($"post:{stamp}");
            }

            foreach (var node in NodesOf(page))
            {
                switch (node)
                {
                    case ButtonNode { LinkTo: PageLink link }:
                        tokens.Add(PageLinkToken(link.PageId));
                        break;

                    case RichTextNode richText:
                        foreach (var (_, html) in richText.Html.Values)
                        {
                            foreach (var linkedId in PageRefsIn(html))
                            {
                                tokens.Add(PageLinkToken(linkedId));
                            }
                        }

                        break;

                    // An inline table cell is prose-grammar html too, with the same page: hrefs.
                    case TableNode table:
                        foreach (var cell in table.InlineHtmlCells)
                        {
                            foreach (var (_, html) in cell.Values)
                            {
                                foreach (var linkedId in PageRefsIn(html))
                                {
                                    tokens.Add(PageLinkToken(linkedId));
                                }
                            }
                        }

                        break;

                    case BlockInstanceNode instance when blockLibrary.Get(instance.DefinitionId) is { } definition:
                        tokens.Add($"block:{instance.DefinitionId.Compact}={BlockContentHash(instance.DefinitionId, definition.Spec)}");
                        break;
                }
            }

            return [.. tokens];
        }

        // A linked page contributes the path it resolves to (or a marker when it is not
        // a published owner) — so a slug change or an unpublish flips the token.
        private string PageLinkToken(PageId linkedId) =>
            $"page:{linkedId.Compact}={(_slugPathOf.TryGetValue(linkedId, out var path) ? path : "·unpublished")}";

        private string BlockContentHash(BlockDefinitionId id, Node spec)
        {
            if (!_blockHashes.TryGetValue(id, out var hash))
            {
                hash = Hashing.Hash16(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(spec, BlockJson));
                _blockHashes[id] = hash;
            }

            return hash;
        }

        // Canonical rich text carries page references as href="page:{guid}"; the guid may
        // be dashed or compact ("N"). Extracted so a linked page's slug move re-renders
        // the linking page, not just button links.
        // Case-insensitive on both attribute and scheme, and permissive on the guid
        // shape, because CanonicalHtml.IsAllowedHref accepts page: in any case and any
        // Guid.TryParse-able form. A stricter regex here would silently miss references
        // and leave the linking page un-invalidated — the dead-link bug this guards.
        private static readonly System.Text.RegularExpressions.Regex PageRefPattern =
            new("href=\"page:([0-9a-fA-F{}()-]{32,38})\"",
                System.Text.RegularExpressions.RegexOptions.Compiled | System.Text.RegularExpressions.RegexOptions.IgnoreCase);

        private static IEnumerable<PageId> PageRefsIn(string html)
        {
            foreach (System.Text.RegularExpressions.Match match in PageRefPattern.Matches(html))
            {
                if (Guid.TryParse(match.Groups[1].Value, out var guid))
                {
                    yield return PageId.From(guid);
                }
            }
        }

        // ------------------------------------------------------------------- outputs

        private async Task LoadWidgetBundles(CancellationToken ct)
        {
            var usedTags = _pageWidgetTags.Values.SelectMany(tags => tags).Distinct().Order(StringComparer.Ordinal);
            foreach (var tag in usedTags)
            {
                if (!_descriptors.TryGetValue(tag, out var descriptor))
                {
                    continue; // unknown widget: the static output simply omits it
                }

                byte[] bytes;
                if (_builtInWidgetTags.Contains(tag))
                {
                    // Built-in: copy the bundle file from the widgets directory, as always.
                    if (descriptor.PrerenderTemplate is { Length: > 0 })
                    {
                        continue; // server-rendered: no island, so there is no bundle to ship
                    }

                    var source = Path.Combine(options.WidgetsDirectory, descriptor.Bundle);
                    if (!File.Exists(source))
                    {
                        logger.LogWarning("Widget '{Tag}' has no bundle at {Path}; pages render its fallback content only.", tag, source);
                        continue;
                    }

                    bytes = await File.ReadAllBytesAsync(source, ct);
                }
                else if (widgetRegistry.BundleOf(tag) is { } approvedSource)
                {
                    // Approved submission: the reviewed source lives in the immutable event
                    // log, not on disk. Write those exact bytes as the bundle — from here on
                    // (_widgetFiles, the manifest widgetBundles, island hydration) it is
                    // indistinguishable from a copied built-in bundle.
                    bytes = Encoding.UTF8.GetBytes(approvedSource);
                }
                else
                {
                    continue; // a descriptor with no source (approval withdrawn mid-pass): omit
                }

                var hash = Hashing.Hash16(bytes);
                _widgetFiles[tag] = ($"widgets/{tag}.{hash}.js", hash, bytes);
            }
        }

        private async Task CopyWidgetBundles(CancellationToken ct)
        {
            foreach (var (_, file) in _widgetFiles)
            {
                if (!File.Exists(FullPath(file.RelativePath)))
                {
                    await WriteIfChanged(file.RelativePath, file.Bytes, ct);
                }
            }
        }

        /// <summary>
        /// The self-hosted marketing fonts, written at their fixed <c>/fonts/*.woff2</c>
        /// paths (the marketing stylesheet references them literally). WriteIfChanged keeps
        /// the zero-rewrite guarantee — an unchanged file is left untouched.
        /// </summary>
        private async Task CopyFonts(CancellationToken ct)
        {
            foreach (var font in ShippedAssets)
            {
                await WriteIfChanged(font.RelativePath, font.Bytes, ct);
            }
        }

        /// <summary>The fixed files every site gets, plus the reading serif on a resource center and the faces
        /// a site's own sheet names (FontAssets.ForSite).</summary>
        private IEnumerable<FontAssets.FontFile> ShippedAssets =>
            [
                .. FontAssets.All,
                .. _siteKind == SiteKind.ResourceCenter ? FontAssets.ResourceCenter : [],
                .. FontAssets.ForSite(ThemeCss.LookSlug(_siteName)),
            ];

        private async Task CopyAssets(CancellationToken ct)
        {
            foreach (var file in _assets.Files.DistinctBy(file => file.RelativePath))
            {
                var full = FullPath(file.RelativePath);
                if (File.Exists(full))
                {
                    // The name embeds the content hash — existence proves content.
                    continue;
                }

                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                await using var source = await mediaStore.Open(file.StorageKey, ct);
                long length;
                await using (var target = File.Create(full))
                {
                    await source.CopyToAsync(target, ct);
                    length = target.Length;
                }

                _filesWritten++;
                _bytesWritten += length;
            }
        }

        /// <summary>
        /// <c>sitemap.xml</c>, and past <see cref="PublishingOptions.SitemapAddressesPerFile"/> addresses an index
        /// there with the addresses in <c>sitemap-1.xml</c> and on. The written pages come before the syndicated
        /// ones, so a crawler that reads one file has read what the site is about. The address a crawler knows
        /// stays <c>/sitemap.xml</c>.
        /// </summary>
        private List<(string File, string Xml)> BuildSitemaps(List<PagePlan> plans)
        {
            var entries = plans
                .Where(plan => plan.SlugPath is not null && !_failed.Contains(plan.Page.Id) && !_unlisted.Contains(plan.Page.Id))
                .OrderBy(plan => _syndicatedHashes.ContainsKey(plan.Page.Id))
                .SelectMany(plan => _locales.Select(locale => SitemapEntry(plan.SlugPath!, locale)));
            var files = entries.Chunk(options.SitemapAddressesPerFile).Select(UrlSet).ToList();
            if (files.Count <= 1)
            {
                return [("sitemap.xml", files.FirstOrDefault() ?? UrlSet([]))];
            }

            var numbered = files.Select((xml, i) => (File: $"sitemap-{i + 1}.xml", Xml: xml)).ToList();
            var index = "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<sitemapindex xmlns=\"http://www.sitemaps.org/schemas/sitemap/0.9\">\n"
                + string.Concat(numbered.Select(n => $"  <sitemap><loc>{XmlEscape(Absolute("/" + n.File))}</loc></sitemap>\n"))
                + "</sitemapindex>\n";
            return [("sitemap.xml", index), .. numbered];
        }

        private static string UrlSet(string[] entries) =>
            "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n"
            + "<urlset xmlns=\"http://www.sitemaps.org/schemas/sitemap/0.9\" xmlns:xhtml=\"http://www.w3.org/1999/xhtml\">\n"
            + string.Concat(entries) + "</urlset>\n";

        private string SitemapEntry(string slugPath, Locale locale)
        {
            var xml = new StringBuilder("  <url>\n    <loc>").Append(XmlEscape(Absolute(DirectoryPath(slugPath, locale)))).Append("</loc>\n");
            // In one language there is no other version to point at, and the lines were most of a large file.
            if (_locales.Count > 1)
            {
                foreach (var alternate in AlternatesOf(slugPath))
                {
                    xml.Append("    <xhtml:link rel=\"alternate\" hreflang=\"").Append(XmlEscape(alternate.Hreflang))
                        .Append("\" href=\"").Append(XmlEscape(alternate.Href)).Append("\" />\n");
                }
            }

            return xml.Append("  </url>\n").ToString();
        }

        /// <summary>
        /// The syndicated pages of this site, as pages the rest of the pass cannot tell apart from
        /// authored ones.
        /// </summary>
        /// <remarks>
        /// The page id is derived from the site and path rather than minted, so it is the SAME id on
        /// every pass. The manifest is keyed by page id, so a fresh id each run would look like the
        /// old page vanishing and a new one appearing — republishing everything, sweeping files, and
        /// churning the output for content that never changed.
        /// <para>
        /// A syndicated page has no publish version to compare, so its content hash takes that role:
        /// it moves when the producer sends something different, and only then.
        /// </para>
        /// </remarks>
        private readonly Dictionary<PageId, string> _syndicatedHashes = [];

        /// <summary>The syndicated pages that ask not to be listed (<see cref="SyndicatedPage.Listed"/>).</summary>
        private readonly HashSet<PageId> _unlisted = [];
        private readonly List<string> _sitemapFiles = [];

        // The three shapes of a blog's public paths now live in BlogPaths, because the EDITOR
        // needs the same answer to offer a working preview link — and got it wrong the moment a
        // blog site's posts moved to its root.
        private string PostPrefix => BlogPaths.PostPrefix(_siteKind);

        private string IndexPath => BlogPaths.IndexPath(_siteKind);

        private string IndexHref => BlogPaths.IndexHref(_siteKind);

        private IReadOnlyList<PublishedPost> _posts = [];
        private readonly Dictionary<PageId, string> _postStamps = [];

        /// <summary>
        /// Published posts, as pages. They join the ordinary page set and are then
        /// indistinguishable to everything downstream — same views, same chrome, same sitemap,
        /// same staleness sweep — for the reason syndicated pages are: there is only one
        /// renderer, so anything given to it learns everything it knows.
        /// <para>Each locale's tree is its own page, because a post's translation is written
        /// independently and has no node-for-node correspondence to hang localized text off
        /// (see <see cref="PublishedPost.RootsByLocale"/>). The default locale keeps the bare
        /// path; the others take their locale prefix, exactly as an authored page's translations
        /// do.</para>
        /// </summary>
        private IEnumerable<PublishedPage> PostPagesOf()
        {
            foreach (var post in _posts)
            {
                _postStamps[PostPageId(post.Id)] = PostStamp(post);
                yield return new PublishedPage(
                    PostPageId(post.Id),
                    post.SiteId,
                    default,   // addressed by PublicPath, like a syndicated page
                    post.Title,
                    post.MetaTitle,
                    post.MetaDescription,
                    new PageTree(_siteKind == SiteKind.ResourceCenter
                        ? ResourceCenterArticle(post)
                        : WithDateline(post, post.RootsFor(_defaultLocale, _defaultLocale))),
                    PublishedVersion: 0)
                {
                    PublicPath = $"{PostPrefix}{post.Slug.Value}",
                };
            }

            // A blog site ALWAYS has an index, empty or not: it is the site's root, and a root that
            // 404s is not an empty blog, it is a broken domain. Inside an ordinary site the old rule
            // still holds — see ListingPage.
            if (_posts.Count > 0 || _siteKind.IsPostStream())
            {
                var listing = ListingPage();
                // The index is derived from every post, so its version is all of theirs: adding,
                // withdrawing or re-publishing any one of them must re-render it. The count is in
                // the stamp too, so going from one post to none re-renders it into its empty state
                // instead of leaving the last post listed on a blog that no longer has it.
                _postStamps[listing.Id] = $"{_posts.Count}:" + string.Join(
                    '|', _posts.Select(post => $"{post.Slug.Value}:{PostStamp(post)}"));
                yield return listing;
            }
        }

        /// <summary>What a post's page is rendered from beyond its words: the signature is on the page (the document
        /// record, the index status), and a signature given after the article went live moves nothing else.</summary>
        private static string PostStamp(PublishedPost post) =>
            post.UpdatedAt.UtcTicks.ToString(System.Globalization.CultureInfo.InvariantCulture)
            + (post.SignedAt is { } signed ? "+" + signed.UtcTicks.ToString(System.Globalization.CultureInfo.InvariantCulture) : "");

        /// <summary>
        /// The blog index, built as an ordinary page out of ordinary nodes — a masthead and one
        /// rich-text entry per post. Generating a NODE TREE rather than markup is what keeps it
        /// inside the system: it gets the site's chrome, tokens, dark mode and stylesheet for free,
        /// and there is still exactly one renderer.
        /// <para>Inside an ordinary site it is rendered only when a post exists: an empty
        /// <c>/blog/</c> hanging off a marketing site is a promise of content that isn't there, and
        /// a link in the sitemap to it is worse. A blog SITE is the opposite case — the index is
        /// its root, so it is always rendered and says plainly that nothing has been published
        /// yet. A reader who typed the domain gets an answer either way; the failure mode that
        /// matters is a bare 404 on a domain someone just announced.</para>
        /// </summary>
        private PublishedPage ListingPage()
        {
            if (_siteKind == SiteKind.ResourceCenter)
            {
                return ResourceCenterIndex();
            }

            // On a blog site the masthead IS the site's name — a heading reading "Blog" on
            // blog.canine.dev tells the reader something they knew before they arrived.
            var isBlogSite = _siteKind.IsPostStream();
            var heading = new HeadingNode
            {
                Id = ListingNodeId(PostId.From(Guid.Empty)),
                Level = 1,
                Text = LocalizedText.Of(_defaultLocale, isBlogSite ? _siteName : "Blog"),
            };

            var body = new List<Node> { heading };

            if (_posts.Count == 0)
            {
                // The empty state. Deliberately not an apology, and with no link to the feed: the
                // feed is only written when there is something to syndicate, so pointing at it
                // here would make the empty state's one link a 404 — a worse first impression than
                // the emptiness it is trying to dress up.
                body.Add(new RichTextNode
                {
                    Id = ListingNodeId(PostId.From(new Guid("00000000-0000-0000-0000-0000000e0000"))),
                    Html = LocalizedText.Of(_defaultLocale, "<p>No posts published yet.</p>"),
                });
            }

            foreach (var post in _posts)
            {
                var title = HtmlText.Encode(post.Title.Resolve(_defaultLocale, _defaultLocale));
                var summary = post.MetaDescription.Resolve(_defaultLocale, _defaultLocale);
                // Absolute() so the href is a scheme the canonical inline grammar accepts. This
                // html is generated rather than stored, so no validator sees it — which is exactly
                // why it must not be the one place that quietly stops obeying the grammar.
                var href = HtmlText.Encode(Absolute($"/{PostPrefix}{post.Slug.Value}/"));
                // The reader's date, matching the dateline on the post itself — the index and the
                // page disagreeing about when something was written is the kind of small
                // contradiction that costs a reader their trust in both.
                var date = HtmlText.Encode(EditorialTime.ForReader(post.PublishedAt));
                var line = $"""<p><a href="{href}">{title}</a></p><p>{date}</p>""";
                if (!string.IsNullOrWhiteSpace(summary))
                {
                    line += $"<p>{HtmlText.Encode(summary)}</p>";
                }

                body.Add(new RichTextNode
                {
                    Id = ListingNodeId(post.Id),
                    Html = LocalizedText.Of(_defaultLocale, line),
                });
            }

            var section = new SectionNode
            {
                Id = ListingNodeId(PostId.From(new Guid("00000000-0000-0000-0000-00000000feed"))),
                Appearance = SectionAppearance.Doc,
                Children = NodeList.Of(body),
            };

            return new PublishedPage(
                PostPageId(PostId.From(new Guid("00000000-0000-0000-0000-0000000000b1"))),
                site.Id,
                default,
                LocalizedText.Of(_defaultLocale, isBlogSite ? _siteName : "Blog"),
                LocalizedText.Empty,
                LocalizedText.Empty,
                new PageTree(NodeList.Of(section)),
                PublishedVersion: 0)
            {
                PublicPath = IndexPath,
            };
        }

        /// <summary>
        /// The post's own date, above its first line. A dated stream of writing that does not say
        /// when anything was written is asking the reader to take its word for how current it is —
        /// and the index has always shown a date, so the page not showing one made the two
        /// disagree. Generated as a NODE, like the index itself, so it gets the site's typography.
        /// </summary>
        private NodeList WithDateline(PublishedPost post, NodeList body)
        {
            var line = HtmlText.Encode(EditorialTime.ForReader(post.PublishedAt));
            var dateline = new RichTextNode
            {
                Id = ListingNodeId(post.Id),
                Html = LocalizedText.Of(_defaultLocale, $"<p>{line}</p>"),
            };

            return NodeList.Of([dateline, .. body]);
        }

        // ------------------------------------------------------------ the resource center

        /// <summary>
        /// The resource center's index: one widget, rendered on the server from the list of published
        /// articles (see <see cref="ResourceCenterTemplates"/>), so every title and link is in the HTML
        /// and the tabs, product filter and search only enhance it. The hero copy is the approved design's.
        /// </summary>
        private PublishedPage ResourceCenterIndex()
        {
            var articles = _posts.Select(post =>
            {
                var body = ResourceCenterBody(post);
                var kind = post.Kind ?? "essay";
                return new
                {
                    title = post.Title.Resolve(_defaultLocale, _defaultLocale),
                    dek = post.MetaDescription.Resolve(_defaultLocale, _defaultLocale),
                    kind,
                    products = post.Products,
                    href = ArticleHref(post),
                    version = post.Version,
                    date = EditorialTime.ForReader(post.PublishedAt),
                    signed = post.SignedBy is not null,
                    sha256 = post.Sha256,
                    status = ResourceCenterStatus(post),
                    words = WordsIn(body),
                    steps = kind == "guide" ? StepsOf(body).Length : 0,
                    // The feature card lists an essay's own sections (B21's are its ten questions).
                    sections = kind == "essay" ? ContentsOf(body).Select(c => c.Text).Take(10).ToArray() : [],
                };
            });

            var hub = new WidgetNode
            {
                Id = ListingNodeId(PostId.From(new Guid("00000000-0000-0000-0000-00000000c001"))),
                Tag = ResourceCenterTemplates.Hub,
                Props = PropBag.Of(
                [
                    new("articles", System.Text.Json.JsonSerializer.Serialize(articles)),
                    new("eyebrow", $"{_siteName} · Canine Development"),
                    new("heading", "Everything we know,"),
                    new("emphasis", "and how we know it."),
                    new("lede", "Essays, whitepapers, guides and system documentation for Assert, Assure, Assay and the "
                        + "Canine Code Analyzer behind them. Every article is versioned and signed by a named person, "
                        + "and every one that carries a number opens with the method behind it."),
                ]),
            };

            var section = new SectionNode
            {
                Id = ListingNodeId(PostId.From(new Guid("00000000-0000-0000-0000-00000000c000"))),
                Appearance = SectionAppearance.ResourceCenter,
                // The filter and the search are islands beside the server-rendered index: a widget renders
                // from a template OR hydrates from a bundle, never both, so neither can sit on rc-hub.
                Children = NodeList.Of(hub, new WidgetNode
                {
                    Id = ListingNodeId(PostId.From(new Guid("00000000-0000-0000-0000-00000000c002"))),
                    Tag = "rc-filter",
                }, new WidgetNode
                {
                    Id = ListingNodeId(PostId.From(new Guid("00000000-0000-0000-0000-00000000c003"))),
                    Tag = "rc-search",
                }),
            };

            return new PublishedPage(
                PostPageId(PostId.From(new Guid("00000000-0000-0000-0000-0000000000b1"))),
                site.Id,
                default,
                LocalizedText.Of(_defaultLocale, _siteName),
                LocalizedText.Empty,
                LocalizedText.Empty,
                new PageTree(NodeList.Of(section)),
                PublishedVersion: 0)
            {
                PublicPath = IndexPath,
            };
        }

        /// <summary>
        /// A resource-center article in the design's three columns, one <see cref="SectionAppearance.Article"/>
        /// section: the way through on the left (contents with a reading progress; the documentation tree
        /// on a documentation page; the steps on a guide), the header and the body in the middle, and the
        /// context on the right (the document record with its versions, and Go deeper). The body's own
        /// leading <c># title</c> is dropped, because the header carries it.
        /// </summary>
        private NodeList ResourceCenterArticle(PublishedPost post)
        {
            var body = ResourceCenterBody(post);
            var kind = post.Kind ?? "essay";
            var signer = SignerName(post.SignedBy);
            var contents = ContentsOf(body);
            var steps = kind == "guide" ? StepsOf(body) : [];
            var words = WordsIn(body);
            NodeId Id(string part) => ArticleNodeId(post.Id, part);
            var json = (object value) => System.Text.Json.JsonSerializer.Serialize(value);

            var mode = kind == "documentation" ? "docs" : steps.Length > 0 ? "steps" : "contents";
            var left = new WidgetNode
            {
                Id = Id("toc"),
                Tag = ResourceCenterTemplates.Toc,
                Props = PropBag.Of(
                [
                    new("mode", mode),
                    new("back", IndexHref),
                    new("read", ReadingTime(words)),
                    new("headings", json(contents.Select(c => new { id = c.Id, text = c.Text }))),
                    new("steps", json(steps.Select(c => new { id = c.Id, text = c.Text }))),
                    new("docs", mode == "docs" ? json(DocumentationTree(post)) : ""),
                ]),
            };

            var head = new WidgetNode
            {
                Id = Id("head"),
                Tag = ResourceCenterTemplates.ArticleHead,
                Props = PropBag.Of(
                [
                    new("kind", kind),
                    new("products", string.Join(',', post.Products)),
                    new("title", post.Title.Resolve(_defaultLocale, _defaultLocale)),
                    new("dek", post.MetaDescription.Resolve(_defaultLocale, _defaultLocale)),
                    new("version", post.Version?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? ""),
                    new("date", post.Version is null ? "" : EditorialTime.ForReader(post.PublishedAt)),
                    new("signer", signer),
                    new("status", ResourceCenterStatus(post)),
                    new("byline", site.Byline?.Name.Resolve(_defaultLocale, _defaultLocale) ?? ""),
                    new("read", ReadingTime(words)),
                    new("words", words.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                    new("steps", steps.Length.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                    new("sha256", post.Sha256 ?? ""),
                    new("cite", post.Slug.Value),
                ]),
            };

            var context = new WidgetNode
            {
                Id = Id("record"),
                Tag = ResourceCenterTemplates.Context,
                Props = PropBag.Of(
                [
                    new("status", ResourceCenterStatus(post)),
                    new("products", string.Join(',', post.Products)),
                    new("reviewer", ReviewerNames()),
                    new("version", post.Version?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? ""),
                    new("date", post.Version is null ? "" : EditorialTime.ForReader(post.PublishedAt)),
                    new("signer", signer),
                    new("signed-at", post.SignedAt is { } at ? EditorialTime.ForReader(at) : ""),
                    new("sha256", post.Sha256 ?? ""),
                    new("versions", json(post.Versions.Select(v => new { version = v.Version, date = EditorialTime.ForReader(v.PublishedAt) }))),
                    new("related", json(RelatedTo(post))),
                    new("sections", mode == "docs" ? json(contents.Select(c => new { id = c.Id, text = c.Text })) : ""),
                ]),
            };

            // The reader island (progress, the active section, a guide's ticks) and the search palette.
            var reader = new WidgetNode { Id = Id("reader"), Tag = "rc-reader" };
            var search = new WidgetNode { Id = Id("search"), Tag = "rc-search" };
            var article = new StackNode { Id = Id("article"), Children = NodeList.Of([head, .. body, reader, search]) };
            return NodeList.Of(new SectionNode
            {
                Id = Id("section"),
                Appearance = SectionAppearance.Article,
                Children = NodeList.Of(left, article, context),
            });
        }

        /// <summary>An article's body without the leading <c># title</c> the header already carries.</summary>
        private NodeList ResourceCenterBody(PublishedPost post)
        {
            var roots = post.RootsFor(_defaultLocale, _defaultLocale);
            var body = roots is [SectionNode wrapper] ? wrapper.Children : roots;
            return body.Count > 0 && body[0] is HeadingNode { Level: 1 } ? body.RemoveAt(0) : body;
        }

        private string? ResourceCenterBrandFor(Locale locale) => _siteKind == SiteKind.ResourceCenter
            ? ResourceCenterTemplates.HeaderBrand(_siteName, HomeHref(locale), IndexHref)
            : null;

        private string ArticleHref(PublishedPost post) => $"/{PostPrefix}{post.Slug.Value}/";

        /// <summary>Where an article stands, in the record's words: <c>signed</c> or <c>published</c>
        /// once it is out; before that (the preview only) <c>draft</c>, <c>review</c>, <c>changes</c> or
        /// <c>approved</c>.</summary>
        private static string ResourceCenterStatus(PublishedPost post) => post.Version is not null
            ? post.SignedBy is not null ? "signed" : "published"
            : post.Review switch
            {
                PostReview.Pending => "review",
                PostReview.ChangesRequested => "changes",
                PostReview.Approved => "approved",
                _ => "draft",
            };

        /// <summary>A guide's steps: its second-level headings that start with a number ("1. Connect …").</summary>
        private (string Id, string Text)[] StepsOf(NodeList body) =>
            [.. ContentsOf(body).Where(c => c.Text.Length > 1 && char.IsAsciiDigit(c.Text[0])
                && c.Text.SkipWhile(char.IsAsciiDigit).FirstOrDefault() is '.' or ')')];

        private int WordsIn(NodeList body) =>
            new PageTree(body).All().Sum(node => node switch
            {
                RichTextNode text => CountWords(HtmlTagRegex.Replace(text.Html.Resolve(_defaultLocale, _defaultLocale), " ")),
                HeadingNode heading => CountWords(HeadingText.Plain(heading.Text.Resolve(_defaultLocale, _defaultLocale))),
                _ => 0,
            });

        private static int CountWords(string text) =>
            text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Count(w => w.Any(char.IsLetterOrDigit));

        /// <summary>Minutes at 230 words a minute, never under one.</summary>
        private static string ReadingTime(int words) => $"{Math.Max(1, (int)Math.Ceiling(words / 230.0))} min";

        /// <summary>
        /// The documentation, grouped by the product it is about, for the tree beside a documentation page.
        /// Within a group, in the order the pages were first published.
        /// </summary>
        private object[] DocumentationTree(PublishedPost current)
        {
            string[] order = ["assert", "assay", "assure", "cca", "cai", "canine"];
            return
            [
                .. _posts.Where(p => p.Kind == "documentation")
                    .GroupBy(p => p.Products.FirstOrDefault(x => x != "canine") ?? p.Products.FirstOrDefault() ?? "canine")
                    .OrderBy(g => Array.IndexOf(order, g.Key) is var i and >= 0 ? i : order.Length)
                    .Select(g => (object)new
                    {
                        group = ResourceCenterTemplates.ProductName(g.Key),
                        items = g.OrderBy(p => p.Versions.Count > 0 ? p.Versions[^1].PublishedAt : p.PublishedAt)
                            .ThenBy(p => p.Slug.Value, StringComparer.Ordinal)
                            .Select(p => new
                            {
                                title = p.Title.Resolve(_defaultLocale, _defaultLocale),
                                href = ArticleHref(p),
                                current = p.Id == current.Id,
                            }),
                    }),
            ];
        }

        /// <summary>
        /// Go deeper: the articles this one links to (in the order it names them), then those that link
        /// to it, then the newest of the same product in another kind, four at most. Derived from the
        /// links the author already wrote, so there is no second list to keep in step with the text.
        /// </summary>
        private object[] RelatedTo(PublishedPost post)
        {
            var bySlug = _posts.ToDictionary(p => p.Slug.Value, StringComparer.Ordinal);
            var kindWord = ThisKind(post.Kind);
            var picked = new List<(PublishedPost Post, string Why)>();
            void Add(PublishedPost candidate, string why)
            {
                if (candidate.Id != post.Id && picked.Count < 4 && picked.All(p => p.Post.Id != candidate.Id))
                {
                    picked.Add((candidate, why));
                }
            }

            foreach (var slug in LinkedSlugs(post, bySlug))
            {
                Add(bySlug[slug], $"Linked from this {kindWord}");
            }

            foreach (var other in _posts.Where(p => LinkedSlugs(p, bySlug).Contains(post.Slug.Value)))
            {
                Add(other, $"Links to this {kindWord}");
            }

            var product = post.Products.FirstOrDefault(p => p != "canine");
            foreach (var other in _posts.Where(p => p.Kind != post.Kind && (product is null || p.Products.Contains(product))))
            {
                if (picked.Count >= 3)
                {
                    break;
                }

                Add(other, $"Related {ResourceCenterTemplates.KindWord(other.Kind ?? "essay").ToLowerInvariant()}");
            }

            return
            [
                .. picked.Select(p => (object)new
                {
                    title = p.Post.Title.Resolve(_defaultLocale, _defaultLocale),
                    href = ArticleHref(p.Post),
                    kind = p.Post.Kind ?? "essay",
                    products = p.Post.Products,
                    why = p.Why,
                }),
            ];
        }

        private static string ThisKind(string? kind) => kind switch
        {
            "guide" => "guide",
            "whitepaper" => "whitepaper",
            "documentation" => "page",
            _ => "essay",
        };

        /// <summary>The slugs of other articles this one links to, in order: a site-relative
        /// <c>/slug/</c> or the same path on one of the site's own addresses.</summary>
        private List<string> LinkedSlugs(PublishedPost post, IReadOnlyDictionary<string, PublishedPost> bySlug)
        {
            if (_linkedSlugs.TryGetValue(post.Id, out var cached))
            {
                return cached;
            }

            var origins = site.Environments.Select(e => e.BaseUrl).Append(_baseUrl)
                .OfType<string>().Select(o => o.TrimEnd('/')).Where(o => o.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var found = new List<string>();
            foreach (var text in new PageTree(ResourceCenterBody(post)).All().OfType<RichTextNode>())
            {
                foreach (System.Text.RegularExpressions.Match link in HrefRegex.Matches(text.Html.Resolve(_defaultLocale, _defaultLocale)))
                {
                    var href = System.Net.WebUtility.HtmlDecode(link.Groups[1].Value);
                    var origin = origins.FirstOrDefault(o => href.StartsWith(o + "/", StringComparison.OrdinalIgnoreCase));
                    var path = origin is not null ? href[origin.Length..] : href.StartsWith('/') && !href.StartsWith("//", StringComparison.Ordinal) ? href : null;
                    var slug = path?.Split('#', '?')[0].Trim('/');
                    if (slug is { Length: > 0 } && !slug.Contains('/') && bySlug.ContainsKey(slug) && !found.Contains(slug))
                    {
                        found.Add(slug);
                    }
                }
            }

            _linkedSlugs[post.Id] = found;
            return found;
        }

        private readonly Dictionary<PostId, List<string>> _linkedSlugs = [];

        private static readonly System.Text.RegularExpressions.Regex HrefRegex =
            new("href=\"([^\"]+)\"", System.Text.RegularExpressions.RegexOptions.Compiled);

        private static readonly System.Text.RegularExpressions.Regex HtmlTagRegex =
            new("<[^>]+>", System.Text.RegularExpressions.RegexOptions.Compiled);

        /// <summary>The search palette's index: every article the index lists, in its order.</summary>
        private const string ResourceCenterSearchFile = "search.json";

        private string BuildResourceCenterSearch() => System.Text.Json.JsonSerializer.Serialize(_posts.Select(post => new
        {
            title = post.Title.Resolve(_defaultLocale, _defaultLocale),
            dek = post.MetaDescription.Resolve(_defaultLocale, _defaultLocale),
            kind = post.Kind ?? "essay",
            products = post.Products,
            href = ArticleHref(post),
        }));

        /// <summary>
        /// The second-level headings, with the ids <c>HeadingView</c> gives them: the same slug from the
        /// default locale's words, suffixed -2, -3 … on a collision, counted over every subheading in
        /// document order (the renderer counts them all, so a skipped h3 would shift the ids).
        /// </summary>
        private (string Id, string Text)[] ContentsOf(NodeList body)
        {
            var used = new HashSet<string>(StringComparer.Ordinal);
            var contents = new List<(string Id, string Text)>();
            foreach (var heading in new PageTree(body).All().OfType<HeadingNode>().Where(h => h.Level > 1))
            {
                var text = HeadingText.Plain(heading.Text.Resolve(_defaultLocale, _defaultLocale));
                if (SectionAnchor.ForHeading(text) is not { } slug)
                {
                    continue;
                }

                var id = slug;
                for (var n = 2; !used.Add(id); n++)
                {
                    id = $"{slug}-{n}";
                }

                if (heading.Level == 2)
                {
                    contents.Add((id, text));
                }
            }

            return [.. contents];
        }

        /// <summary>The name to print for whoever signed: the name of the site reviewer whose login
        /// approved (a site may name several), otherwise empty (the record then says "a named person").
        /// The login itself is an email address and is never printed.</summary>
        private string SignerName(string? login) => site.ReviewerFor(login)?.Name ?? "";

        /// <summary>Who a draft's record says it waits on: the reviewers' NAMES, "Jimmy Borch or Lasse
        /// Overgaard" (any one may sign). A reviewer without a name is left out rather than printed as
        /// an email; with no name at all the record says "the reviewer".</summary>
        private string ReviewerNames() =>
            SiteReviewer.Join([.. site.Reviewers.Select(r => r.Name).OfType<string>().Where(n => n.Length > 0)], "or");

        private static NodeId ArticleNodeId(PostId post, string part)
        {
            var seed = System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes($"rc-article:{post.Compact}:{part}"));
            return NodeId.From(new Guid(seed.AsSpan(0, 16)));
        }

        /// <summary>Deterministic node ids for the generated index: the same posts must produce
        /// byte-identical markup on every pass, and a fresh Guid would rewrite the file each time.</summary>
        private static NodeId ListingNodeId(PostId post)
        {
            var seed = System.Security.Cryptography.SHA256.HashData(
                Encoding.UTF8.GetBytes($"blog-index:{post.Compact}"));
            return NodeId.From(new Guid(seed.AsSpan(0, 16)));
        }

        /// <summary>
        /// RSS 2.0 for the published posts. A feed is the one part of a blog a reader takes away
        /// with them, so it carries absolute links and the post's own publication date.
        /// <para>Descriptions only, never the body: an escaped HTML body in a feed would be a
        /// SECOND rendering of the post, drifting from the page — the failure this whole module is
        /// built to avoid. The feed says what a post is and links to the one rendering there is.</para>
        /// </summary>
        private string BuildFeed()
        {
            var xml = new StringBuilder();
            xml.Append("""<?xml version="1.0" encoding="utf-8"?>""").Append('\n');
            xml.Append("<rss version=\"2.0\"><channel>\n");
            xml.Append("<title>").Append(XmlEscape(_siteName)).Append("</title>\n");
            xml.Append("<link>").Append(XmlEscape(Absolute(IndexHref))).Append("</link>\n");
            xml.Append("<description>").Append(XmlEscape(_siteName)).Append("</description>\n");

            foreach (var post in _posts)
            {
                var url = Absolute($"/{PostPrefix}{post.Slug.Value}/");
                xml.Append("<item>\n");
                xml.Append("<title>").Append(XmlEscape(post.Title.Resolve(_defaultLocale, _defaultLocale))).Append("</title>\n");
                xml.Append("<link>").Append(XmlEscape(url)).Append("</link>\n");
                // The URL is the identity: it is stable, unique, and the thing a reader would
                // follow, so a reader that has already seen it recognises it after a re-publish.
                xml.Append("<guid isPermaLink=\"true\">").Append(XmlEscape(url)).Append("</guid>\n");
                xml.Append("<pubDate>").Append(post.PublishedAt.ToUniversalTime().ToString("r", System.Globalization.CultureInfo.InvariantCulture)).Append("</pubDate>\n");
                if (post.MetaDescription.Resolve(_defaultLocale, _defaultLocale) is { Length: > 0 } description)
                {
                    xml.Append("<description>").Append(XmlEscape(description)).Append("</description>\n");
                }

                xml.Append("</item>\n");
            }

            xml.Append("</channel></rss>\n");
            return xml.ToString();
        }

        /// <summary>A stable page id for a post — the same post always names the same page, so the
        /// manifest can see it change rather than treating every pass as a new file.</summary>
        private static PageId PostPageId(PostId id)
        {
            var seed = System.Security.Cryptography.SHA256.HashData(
                Encoding.UTF8.GetBytes($"post:{id.Compact}"));
            return PageId.From(new Guid(seed.AsSpan(0, 16)));
        }

        private IEnumerable<PublishedPage> SyndicatedPagesOf(SiteId siteId) =>
            syndicated.AllForSite(siteId).Select(page => Remember(siteId, page)).Select(page => new PublishedPage(
                SyndicatedPageId(siteId, page.Path),
                siteId,
                default,   // a syndicated page is addressed by PublicPath; it has no editor-typed slug
                page.Title,
                page.MetaTitle,
                page.MetaDescription,
                new PageTree(NodeList.Of([page.Node])),
                PublishedVersion: 0)
            {
                PublicPath = page.Path,
            });

        /// <summary>Records a syndicated page's content hash so staleness can see it change.</summary>
        private SyndicatedPage Remember(SiteId siteId, SyndicatedPage page)
        {
            var id = SyndicatedPageId(siteId, page.Path);
            _syndicatedHashes[id] = page.ContentHash;
            if (!page.Listed)
            {
                _unlisted.Add(id);
            }

            return page;
        }

        /// <summary>A stable id for a page that has no aggregate: the same site and path always name it.</summary>
        private static PageId SyndicatedPageId(SiteId siteId, string path)
        {
            var seed = System.Security.Cryptography.SHA256.HashData(
                Encoding.UTF8.GetBytes($"syndicated:{siteId.Compact}:{path}"));
            return PageId.From(new Guid(seed.AsSpan(0, 16)));
        }

        // The site's declared crawl policy (Site.SetRobotsDisallowedPaths) after the allow-all line; with none, the file is
        // exactly what every site served before the policy existed.
        private string BuildRobots() =>
            $"User-agent: *\nAllow: /\n{string.Concat(_robotsDisallowedPaths.Select(p => $"Disallow: {p}\n"))}\nSitemap: {Absolute("/sitemap.xml")}\n";

        /// <summary>
        /// The llms.txt index: what this site is, and every page with the words its own author gave
        /// it. Written for a language model deciding whether it can describe us accurately.
        /// </summary>
        /// <remarks>
        /// Generated, not authored, and that is the whole point. The file this replaces was a loose
        /// text file on the server, edited by hand in July and never again: it still told models the
        /// product was C#/.NET only, long after it measured thirteen languages. Nobody could see it
        /// drift, because it was not in any repository and nothing compared it to the site.
        /// <para>
        /// Deriving it from the same titles and meta descriptions the pages render means it cannot
        /// say something the site does not. It goes stale only if the site does, and then it is
        /// wrong in the same way — which is a problem you can see.
        /// </para>
        /// <para>
        /// Only the default locale is listed. A model asking "what is this" needs one clear answer,
        /// not the same answer in every published language.
        /// </para>
        /// </remarks>
        private string BuildLlmsTxt(List<PagePlan> plans)
        {
            var home = plans.Find(p => p.SlugPath is { Length: 0 } || p.SlugPath == string.Empty)
                       ?? plans.Find(p => p.SlugPath is not null);

            var text = new StringBuilder(2048);

            // A site that has written its own account of itself says something a page list
            // cannot: what it IS, not merely which pages exist. When it has, that stands in
            // for the generated header entirely.
            if (_llmsPreamble is { Length: > 0 } preamble)
            {
                text.Append(preamble.TrimEnd()).Append('\n');
            }
            else
            {
                text.Append("# ").Append(_siteName).Append('\n');
                if (home is not null && MetaDescriptionOf(home.Page, _defaultLocale) is { Length: > 0 } summary)
                {
                    text.Append("\n> ").Append(summary).Append('\n');
                }
            }

            var (listable, excluded) = LlmsPages(plans);

            // The index says which pages exist; a model that wants the words themselves
            // should not have to fetch them one page at a time. Stated here because this
            // is the file it already knows to look for.
            text.Append("\n> The full text of every page is at ")
                .Append(Absolute("/llms-full.txt")).Append(".\n");

            AppendExclusionNote(text, excluded);

            text.Append("\n## Pages\n\n");
            foreach (var plan in listable.Take(MaxLlmsPages))
            {
                text.Append("- [").Append(DocumentTitle(plan.Page, _defaultLocale)).Append("](")
                    .Append(Absolute(DirectoryPath(plan.SlugPath!, _defaultLocale))).Append(')');

                if (MetaDescriptionOf(plan.Page, _defaultLocale) is { Length: > 0 } description)
                {
                    text.Append(": ").Append(description);
                }

                text.Append('\n');
            }

            // llms.txt is read WHOLE by a model, so a site that publishes a large generated
            // corpus would otherwise ship half a megabyte of near-identical lines and get
            // truncated or skipped — which loses the curated part at the top too. The list
            // is bounded, and the omission is stated rather than silent: a file that stops
            // early without saying so reads as "this is everything".
            if (listable.Count > MaxLlmsPages)
            {
                text.Append("\n> ").Append(listable.Count - MaxLlmsPages)
                    .Append(" further pages are not listed here. The complete set is in ")
                    .Append(Absolute("/sitemap.xml")).Append(".\n");
            }

            return text.ToString();
        }

        /// <summary>
        /// The llms-full.txt corpus: every published page's prose, in one file, in the order
        /// the site itself puts them in. What llms.txt promises, delivered.
        /// </summary>
        /// <remarks>
        /// llms.txt describes the site from the outside — titles and meta descriptions, which
        /// are marketing summaries of pages, not the pages. A model handed only that can say
        /// what we claim to be but cannot answer a question the body text answers, so it fetches
        /// fifty URLs or, more often, guesses. One file removes the choice.
        /// <para>
        /// The prose comes from the page TREE, not from the rendered HTML on disk: rendering is
        /// skipped for pages that are not stale, so the HTML is not in memory here, and reading
        /// it back would mean parsing chrome out of every document on every pass. The tree is
        /// already loaded, and it is the same source the renderer reads — including block
        /// instances, which are resolved through <see cref="OverrideApplier"/> exactly as
        /// <c>BlockInstanceView</c> resolves them, so a placed block contributes the words the
        /// page actually shows rather than the definition's originals.
        /// </para>
        /// <para>
        /// Default locale only, for the reason llms.txt lists one locale: a model asking what
        /// this site says needs one answer, not the same answer in every published language.
        /// </para>
        /// </remarks>
        private string BuildLlmsFullTxt(List<PagePlan> plans)
        {
            var text = new StringBuilder(64 * 1024);

            if (_llmsPreamble is { Length: > 0 } preamble)
            {
                text.Append(preamble.TrimEnd()).Append('\n');
            }
            else
            {
                text.Append("# ").Append(_siteName).Append('\n');
            }

            var (listable, excluded) = LlmsPages(plans);
            AppendExclusionNote(text, excluded);

            var included = 0;
            foreach (var plan in listable)
            {
                // Built aside so the budget decides on the finished section: appending first
                // and trimming after would leave a page cut mid-sentence, which reads as if
                // the site said something it did not.
                var title = PageTitle(plan.Page, _defaultLocale);
                var section = new StringBuilder(4096);
                section.Append("\n---\n\n## ").Append(title).Append('\n')
                    .Append('\n').Append(Absolute(DirectoryPath(plan.SlugPath!, _defaultLocale))).Append('\n');

                // MetaDescriptionOf falls back to the title when a page has no description.
                // In the index that fallback is better than an empty line; here it would
                // print the heading again, one line below itself.
                if (MetaDescriptionOf(plan.Page, _defaultLocale) is { Length: > 0 } description
                    && !string.Equals(description, title, StringComparison.Ordinal))
                {
                    section.Append('\n').Append(description).Append('\n');
                }

                AppendProse(section, plan.Page);

                if (text.Length + section.Length > MaxLlmsFullChars)
                {
                    break;
                }

                text.Append(section);
                included++;
            }

            // Same contract as llms.txt: a file that stops early without saying so reads as
            // the whole site, and a model would answer "the site does not mention it".
            if (included < listable.Count)
            {
                text.Append("\n---\n\n> ").Append(listable.Count - included)
                    .Append(" further pages are not included here. The complete set is in ")
                    .Append(Absolute("/sitemap.xml")).Append(".\n");
            }

            return text.ToString();
        }

        /// <summary>
        /// The pages the LLM files speak for, and how many were deliberately left out.
        /// </summary>
        /// <remarks>
        /// A site can publish thousands of generated pages that are entirely legitimate SEO
        /// and pure noise to a model trying to learn what the site is — and nothing about how
        /// a page was produced says which it is. Syndicated pages are not the dividing line:
        /// on the CAI site the rubric catalogues arrive the same way the survey pages do,
        /// and one is the standard while the other is a long tail. So the site declares the
        /// paths (<see cref="Site.SetLlmsExcludedPaths"/>) rather than the publisher guessing.
        /// <para>
        /// This filter is for the LLM files only. sitemap.xml still lists those pages: they
        /// exist to be indexed, which is exactly what a sitemap is for. A page that asks not
        /// to be listed at all (SyndicatedPage.Listed) is in neither.
        /// </para>
        /// </remarks>
        private (List<PagePlan> Listed, int Excluded) LlmsPages(List<PagePlan> plans)
        {
            var published = plans
                .Where(plan => plan.SlugPath is not null && !_failed.Contains(plan.Page.Id) && !_unlisted.Contains(plan.Page.Id))
                .ToList();

            if (_llmsExcludedPaths.Count == 0)
            {
                return (published, 0);
            }

            var listed = published.Where(plan => !IsLlmsExcluded(plan.SlugPath!)).ToList();
            return (listed, published.Count - listed.Count);
        }

        // A prefix covers itself and everything nested under it. The "/" guard is what keeps
        // "surveys" from also swallowing a page called "surveys-explained" — unless the site
        // asked for exactly that with a trailing "*", which matches by segment prefix and so
        // covers a family of generated names ("dimensions/rubric*") without naming each one.
        private bool IsLlmsExcluded(string slugPath) =>
            _llmsExcludedPaths.Any(prefix => prefix.EndsWith('*')
                ? slugPath.StartsWith(prefix[..^1], StringComparison.Ordinal)
                : slugPath.Equals(prefix, StringComparison.Ordinal)
                  || slugPath.StartsWith(prefix + "/", StringComparison.Ordinal));

        // Said out loud for the same reason the size caps are: a file that silently omits a
        // section of the site reads as the whole site. Worded as a choice, not a truncation,
        // so a model can tell "deliberately out of scope" from "did not fit".
        private void AppendExclusionNote(StringBuilder text, int excluded)
        {
            if (excluded == 0)
            {
                return;
            }

            text.Append("\n> ").Append(excluded)
                .Append(excluded == 1 ? " page under " : " pages under ")
                .Append(string.Join(", ", _llmsExcludedPaths.Select(
                    prefix => prefix.EndsWith('*') ? $"/{prefix}" : $"/{prefix}/")))
                .Append(excluded == 1 ? " is" : " are")
                .Append(" published for search engines and deliberately left out here. The complete set is in ")
                .Append(Absolute("/sitemap.xml")).Append(".\n");
        }

        /// <summary>The words a page renders, in document order, flattened to plain prose.</summary>
        private void AppendProse(StringBuilder text, PublishedPage page)
        {
            foreach (var node in ProseNodesOf(page))
            {
                switch (node)
                {
                    case HeadingNode heading when HeadingText.Plain(Localized(heading.Text)) is { Length: > 0 } value:
                        // The page owns "##", so its own headings start one level below it and
                        // stop at Markdown's floor rather than emitting "#######".
                        text.Append('\n').Append(new string('#', Math.Clamp(heading.Level + 1, 3, 6)))
                            .Append(' ').Append(value).Append('\n');
                        break;

                    case RichTextNode richText
                        when CanonicalHtml.ToPlainText(Localized(richText.Html)) is { Length: > 0 } prose:
                        text.Append('\n').Append(prose).Append('\n');
                        break;

                    case ButtonNode button when Localized(button.Label) is { Length: > 0 } label:
                        // A call to action is a link the page makes prominent — worth keeping as
                        // one, so a model can follow it instead of reading a verb with no object.
                        text.Append('\n')
                            .Append(HrefOf(button.LinkTo) is { } href ? $"[{label}]({href})" : label)
                            .Append('\n');
                        break;

                    // Alt text is the only thing an image contributes that survives being read
                    // aloud, which is the same test this file applies to everything in it.
                    case ImageNode image when Localized(image.Alt) is { Length: > 0 } alt:
                        text.Append("\n![").Append(alt).Append("]\n");
                        break;

                    case SvgNode svg when Localized(svg.Alt) is { Length: > 0 } alt:
                        text.Append("\n![").Append(alt).Append("]\n");
                        break;
                }
            }
        }

        /// <summary>
        /// Like <see cref="NodesOf"/>, but block instances carry their overrides. NodesOf is
        /// used to collect asset and widget references, which overrides cannot change, so it
        /// reads the definition directly; text is the one thing overrides DO change.
        /// </summary>
        private IEnumerable<Node> ProseNodesOf(PublishedPage page)
        {
            foreach (var node in page.Tree.All())
            {
                yield return node;
                if (node is BlockInstanceNode instance && blockLibrary.Get(instance.DefinitionId) is { } definition)
                {
                    foreach (var inner in PageTree.Flatten(OverrideApplier.Apply(definition.Spec, instance.Overrides)))
                    {
                        yield return inner;
                    }
                }
            }
        }

        private string Localized(LocalizedText text) => text.Resolve(_defaultLocale, _defaultLocale);

        private string? HrefOf(Link? link) => link switch
        {
            PageLink page when _slugPathOf.TryGetValue(page.PageId, out var target) =>
                page.Href(Absolute(DirectoryPath(target, _defaultLocale))),
            ExternalLink external when CanonicalHtml.IsAllowedHref(external.Url) => external.Url,
            _ => null,
        };

        private static string XmlEscape(string value) => value
            .Replace("&", "&amp;", StringComparison.Ordinal)
            .Replace("<", "&lt;", StringComparison.Ordinal)
            .Replace(">", "&gt;", StringComparison.Ordinal)
            .Replace("\"", "&quot;", StringComparison.Ordinal);

        private PublishManifest BuildManifest(List<PagePlan> plans, string cssHash)
        {
            var entries = new SortedDictionary<string, PublishManifest.PageEntry>(StringComparer.Ordinal);
            foreach (var plan in plans)
            {
                entries[plan.Page.Id.Compact] = new PublishManifest.PageEntry
                {
                    PublishedVersion = plan.Page.PublishedVersion,
                    // Sound for un-rendered pages too: staleness already proved their
                    // files equal what a render at this site version would produce.
                    RenderedAtSiteVersion = _siteVersion,
                    Paths = _failed.Contains(plan.Page.Id) ? [] : plan.Paths,
                    AssetHashes = plan.AssetHashes,
                    Dependencies = plan.Dependencies,
                    Error = _errors.GetValueOrDefault(plan.Page.Id),
                };
            }

            return new PublishManifest
            {
                SiteVersion = _siteVersion,
                Pages = entries,
                CssHash = cssHash,
                RendererVersion = RendererVersion,
                WidgetBundles = new SortedDictionary<string, string>(
                    _widgetFiles.ToDictionary(pair => pair.Key, pair => pair.Value.Hash), StringComparer.Ordinal),
            };
        }

        // ----------------------------------------------------- compression and sweep

        private HashSet<string> DesiredFiles(List<PagePlan> plans)
        {
            var desired = new HashSet<string>(StringComparer.Ordinal) { PublishManifest.FileName };

            void Keep(string relative)
            {
                desired.Add(relative);
                if (Precompressor.IsCompressible(relative))
                {
                    desired.Add(relative + ".br");
                    desired.Add(relative + ".gz");
                }
            }

            Keep(_cssFile);
            Keep("404.html");
            foreach (var file in _sitemapFiles)
            {
                Keep(file);
            }

            Keep("robots.txt");
            Keep("llms.txt");
            if (indexNowKey is not null)
            {
                Keep(indexNowKey + ".txt");
            }

            if (_faviconSvg is not null)
            {
                Keep("favicon.svg");
            }

            if (_posts.Count > 0)
            {
                // Written only when posts exist, so it may only be KEPT then — otherwise the
                // first post-free publish would leave yesterday's feed on disk forever.
                Keep("feed.xml");
            }

            if (_siteKind == SiteKind.ResourceCenter)
            {
                Keep(ResourceCenterSearchFile);
            }

            Keep("llms-full.txt");
            foreach (var redirect in _redirectFiles)
            {
                Keep(redirect);
            }

            foreach (var plan in plans)
            {
                if (plan.SlugPath is null || _failed.Contains(plan.Page.Id))
                {
                    continue;
                }

                foreach (var path in plan.Paths)
                {
                    Keep(IndexFileOf(path));
                }
            }

            foreach (var (_, file) in _widgetFiles)
            {
                Keep(file.RelativePath);
            }

            foreach (var file in _assets.Files)
            {
                desired.Add(file.RelativePath);
            }

            // Shipped static assets. woff2 is already compressed and gets no siblings, but the brand
            // SVG is text and Precompress WILL write .br/.gz for it — so those have to be desired
            // too, or Sweep deletes them and the next run rewrites them, breaking the zero-rewrite
            // guarantee with two files every single sync.
            foreach (var asset in ShippedAssets)
            {
                desired.Add(asset.RelativePath);
                if (Precompressor.IsCompressible(asset.RelativePath))
                {
                    desired.Add(asset.RelativePath + ".br");
                    desired.Add(asset.RelativePath + ".gz");
                }
            }

            return desired;
        }

        private async Task Precompress(HashSet<string> desired, CancellationToken ct)
        {
            var due = new List<(string Relative, string Full)>();
            foreach (var relative in desired.Where(f => Precompressor.IsCompressible(f)).Order(StringComparer.Ordinal))
            {
                var full = FullPath(relative);
                if (!File.Exists(full))
                {
                    continue; // a withdrawn (failed) page never got written
                }

                // Trust existing siblings only when they are at least as new as the
                // source. Mere existence is not enough: a crash between writing the
                // source (a prior pass) and compressing it leaves stale siblings that
                // WriteIfChanged never revisits, since the source isn't rewritten and
                // _written doesn't carry it. The source is always written before its
                // siblings, so in a healthy state sibling mtime >= source mtime.
                var br = new FileInfo(full + ".br");
                var gz = new FileInfo(full + ".gz");
                var sourceTime = File.GetLastWriteTimeUtc(full);
                var siblingsCurrent =
                    !_written.Contains(relative) &&
                    br.Exists && gz.Exists &&
                    br.LastWriteTimeUtc >= sourceTime &&
                    gz.LastWriteTimeUtc >= sourceTime;
                if (siblingsCurrent)
                {
                    continue;
                }

                due.Add((relative, full));
            }

            // Compressing is the cost of a pass that touches every page: brotli at quality 11 over the CAI site's
            // 27,102 pages took 16 minutes one file at a time, after a 30 s render (a navigation edit, 21 Dec 2026).
            // The bytes are computed in parallel, a batch at a time so memory stays bounded; the writes stay in
            // order on this thread, because WriteIfChanged keeps the pass's bookkeeping.
            const int batch = 512;
            var workers = Math.Max(1, Environment.ProcessorCount / 4);
            for (var start = 0; start < due.Count; start += batch)
            {
                var slice = due.GetRange(start, Math.Min(batch, due.Count - start));
                var compressed = new (byte[] Br, byte[] Gz)[slice.Count];
                await Parallel.ForAsync(0, slice.Count,
                    new ParallelOptions { MaxDegreeOfParallelism = workers, CancellationToken = ct },
                    async (i, token) =>
                    {
                        var content = await File.ReadAllBytesAsync(slice[i].Full, token);
                        compressed[i] = (Precompressor.Brotli(content), Precompressor.Gzip(content));
                    });

                for (var i = 0; i < slice.Count; i++)
                {
                    await WriteIfChanged(slice[i].Relative + ".br", compressed[i].Br, ct);
                    await WriteIfChanged(slice[i].Relative + ".gz", compressed[i].Gz, ct);
                }
            }
        }

        private void Sweep(HashSet<string> desired)
        {
            foreach (var file in Directory.EnumerateFiles(_outputRoot, "*", SearchOption.AllDirectories))
            {
                var relative = Path.GetRelativePath(_outputRoot, file).Replace('\\', '/');
                if (!desired.Contains(relative))
                {
                    File.Delete(file);
                }
            }

            // Longest paths first so nested empty directories collapse bottom-up.
            foreach (var directory in Directory
                         .EnumerateDirectories(_outputRoot, "*", SearchOption.AllDirectories)
                         .OrderByDescending(path => path.Length))
            {
                if (!Directory.EnumerateFileSystemEntries(directory).Any())
                {
                    Directory.Delete(directory);
                }
            }
        }

        private async Task<bool> WriteIfChanged(string relative, byte[] content, CancellationToken ct)
        {
            var full = FullPath(relative);
            if (File.Exists(full))
            {
                var existing = await File.ReadAllBytesAsync(full, ct);
                if (existing.AsSpan().SequenceEqual(content))
                {
                    return false; // byte-identical: the zero-rewrite guarantee in action
                }
            }

            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            await File.WriteAllBytesAsync(full, content, ct);
            _written.Add(relative);
            _filesWritten++;
            _bytesWritten += content.Length;
            return true;
        }
    }
}
