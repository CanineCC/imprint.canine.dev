using System.Text;
using System.Text.Json;
using Imprint.Authoring;
using Imprint.Authoring.Domain;
using Imprint.Authoring.Domain.Assets;
using Imprint.Authoring.Domain.Blocks;
using Imprint.Authoring.Domain.Pages;
using Imprint.Authoring.Domain.Sites;
using Imprint.Authoring.Domain.Widgets;
using Imprint.Authoring.Features.Assets;
using Imprint.EventSourcing;
using Imprint.TestKit;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Imprint.Publishing.Tests.Pipeline;

/// <summary>
/// The pipeline-test host: a REAL SQLite (in-memory) event store, real projections,
/// fake media ports, and a <see cref="SitePublisher"/> writing to a per-test temp
/// directory. Command slices are out of scope here, so scenarios drive the domain
/// aggregates directly through the real <see cref="IAggregateStore"/> and let the
/// projection engine catch up — the same event path production takes.
/// </summary>
internal sealed class PublishingTestHost : IAsyncDisposable
{
    public static readonly Locale En = new("en");
    public static readonly Locale Da = new("da");

    private readonly SqliteTestDatabase _database = new();
    private readonly DirectoryInfo _root;

    /// <param name="configure">Extra registrations for a test that needs a port this host does
    /// not wire by default — the widget catalog, for instance, which is deliberately not
    /// registered by AddImprintAuthoring so every host has to choose one.</param>
    public PublishingTestHost(
        string? baseUrl = null, bool sandboxDeploys = false, Action<IServiceCollection>? configure = null, int? sitemapAddressesPerFile = null)
    {
        _root = Directory.CreateTempSubdirectory("imprint-publish-");
        OutputPath = Path.Combine(_root.FullName, "output");
        WidgetsDirectory = Path.Combine(_root.FullName, "widgets");
        DeployRoot = sandboxDeploys ? Path.Combine(_root.FullName, "deploy-root") : null;
        Directory.CreateDirectory(WidgetsDirectory);
        File.WriteAllText(Path.Combine(WidgetsDirectory, "manifest.json"), "[]");

        var services = new ServiceCollection();
        services.AddLogging(builder => builder.SetMinimumLevel(LogLevel.Warning));
        services.AddImprintAuthoring(_database.ConnectionString);
        services.AddSingleton<IMediaStore, InMemoryMediaStore>();
        services.AddSingleton<IMediaProcessor, FakeMediaProcessor>();
        services.AddImprintPublishing(new PublishingOptions
        {
            OutputPath = OutputPath,
            DeployRoot = DeployRoot,
            WidgetsDirectory = WidgetsDirectory,
            BaseUrl = baseUrl,
            DebounceMilliseconds = 50,
            SitemapAddressesPerFile = sitemapAddressesPerFile ?? new PublishingOptions { OutputPath = "", WidgetsDirectory = "" }.SitemapAddressesPerFile,
        });
        configure?.Invoke(services);
        Services = services.BuildServiceProvider();
        Services.InitializeImprintEventSourcing().GetAwaiter().GetResult();
    }

    public ServiceProvider Services { get; }

    public string OutputPath { get; }

    public string WidgetsDirectory { get; }

    /// <summary>The temp root every per-test path lives under — build absolute environment folders from it.</summary>
    public string Root => _root.FullName;

    /// <summary>The sandbox root when the host was built with sandboxed deploys, else null (trust mode).</summary>
    public string? DeployRoot { get; }

    public SitePublisher Publisher => Services.GetRequiredService<SitePublisher>();
    public SiteDeployService Deploy => Services.GetRequiredService<SiteDeployService>();
    public PublisherStatus Status => Services.GetRequiredService<PublisherStatus>();
    public ProjectionEngine Projections => Services.GetRequiredService<ProjectionEngine>();
    public InMemoryMediaStore Media => (InMemoryMediaStore)Services.GetRequiredService<IMediaStore>();

    // -------------------------------------------------------- deploy environments

    /// <summary>Configure a site's ordered deploy environments through the real aggregate + projection path.</summary>
    public Task SetEnvironments(SiteId siteId, params (string Name, string Path)[] environments) =>
        SetEnvironments(siteId, [.. environments.Select(e => (e.Name, e.Path, (string?)null))]);

    /// <summary>Same, with each environment's optional public origin (BaseUrl).</summary>
    public async Task SetEnvironments(SiteId siteId, params (string Name, string Path, string? BaseUrl)[] environments)
    {
        var site = await Store.Load<Site>(siteId.Stream);
        site.SetEnvironments([.. environments.Select(e => new DeployEnvironment(e.Name, e.Path, e.BaseUrl))]);
        await Commit(site);
    }

    /// <summary>Every file under a folder, relative and ordered — for asserting on an environment's output.</summary>
    public static IReadOnlyList<string> FilesUnder(string folder) =>
        !Directory.Exists(folder)
            ? []
            :
            [
                .. Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
                    .Select(file => Path.GetRelativePath(folder, file).Replace('\\', '/'))
                    .Order(StringComparer.Ordinal),
            ];

    private IAggregateStore Store => Services.GetRequiredService<IAggregateStore>();

    // ------------------------------------------------------------- output helpers

    public string FullPath(string relative) => Path.Combine(OutputPath, relative);

    public bool FileExists(string relative) => File.Exists(FullPath(relative));

    public string ReadText(string relative) => File.ReadAllText(FullPath(relative));

    public byte[] ReadBytes(string relative) => File.ReadAllBytes(FullPath(relative));

    public IReadOnlyList<string> AllFiles() => FilesUnder(OutputPath);

    public IReadOnlyList<string> FilesMatching(string prefix, string suffix = "") =>
        [.. AllFiles().Where(f => f.StartsWith(prefix, StringComparison.Ordinal) && f.EndsWith(suffix, StringComparison.Ordinal))];

    /// <summary>Relative path → last write time, for zero-rewrite / untouched-file proofs.</summary>
    public Dictionary<string, DateTime> SnapshotWriteTimes() =>
        AllFiles().ToDictionary(file => file, file => File.GetLastWriteTimeUtc(FullPath(file)));

    public JsonDocument ReadManifest() => JsonDocument.Parse(ReadBytes("publish-manifest.json"));

    // ---------------------------------------------------------- aggregate drivers

    private async Task Commit(AggregateRoot aggregate)
    {
        await Store.Save(aggregate);
        await Projections.CatchUp();
    }

    public async Task<SiteId> CreateSite(
        string name = "Acme Studio", string defaultLocale = "en", SiteKind kind = SiteKind.Site)
    {
        var id = SiteId.New();
        await Commit(Site.Create(id, name, new Locale(defaultLocale), kind));
        return id;
    }

    public async Task ArchiveSite(SiteId siteId)
    {
        var site = await Store.Load<Site>(siteId.Stream);
        site.Archive();
        await Commit(site);
    }

    public async Task AddLocale(SiteId siteId, string locale)
    {
        var site = await Store.Load<Site>(siteId.Stream);
        site.AddLocale(new Locale(locale));
        await Commit(site);
    }

    public async Task SetNavigation(SiteId siteId, params PageId[] pages)
    {
        var site = await Store.Load<Site>(siteId.Stream);
        site.SetNavigation([.. pages.Select(page => NavigationItem.Page(page))]);
        await Commit(site);
    }

    public async Task SetNavigation(SiteId siteId, IReadOnlyList<NavigationItem> items)
    {
        var site = await Store.Load<Site>(siteId.Stream);
        site.SetNavigation(items);
        await Commit(site);
    }

    public async Task SetFooter(SiteId siteId, IReadOnlyList<FooterLinkGroup> groups)
    {
        var site = await Store.Load<Site>(siteId.Stream);
        site.SetFooter(groups);
        await Commit(site);
    }

    public async Task SetHeaderActions(SiteId siteId, HeaderAction? cta, HeaderAction? quiet)
    {
        var site = await Store.Load<Site>(siteId.Stream);
        site.SetHeaderActions(cta, quiet);
        await Commit(site);
    }

    public async Task SetHomePage(SiteId siteId, PageId? homePageId)
    {
        var site = await Store.Load<Site>(siteId.Stream);
        site.SetHomePage(homePageId);
        await Commit(site);
    }

    public async Task SetFavicon(SiteId siteId, AssetId? faviconAssetId)
    {
        var site = await Store.Load<Site>(siteId.Stream);
        site.SetFavicon(faviconAssetId);
        await Commit(site);
    }

    public async Task SetHeaderLogo(SiteId siteId, AssetId? headerLogoAssetId)
    {
        var site = await Store.Load<Site>(siteId.Stream);
        site.SetHeaderLogo(headerLogoAssetId);
        await Commit(site);
    }

    public async Task SetSocialImage(SiteId siteId, AssetId? socialImageAssetId)
    {
        var site = await Store.Load<Site>(siteId.Stream);
        site.SetSocialImage(socialImageAssetId);
        await Commit(site);
    }

    public async Task SetLlmsPreamble(SiteId siteId, string? preamble)
    {
        var site = await Store.Load<Site>(siteId.Stream);
        site.SetLlmsPreamble(preamble);
        await Commit(site);
    }

    public async Task SetLlmsExcludedPaths(SiteId siteId, params string[] paths)
    {
        var site = await Store.Load<Site>(siteId.Stream);
        site.SetLlmsExcludedPaths(paths);
        await Commit(site);
    }

    public async Task SetRobotsDisallowedPaths(SiteId siteId, params string[] paths)
    {
        var site = await Store.Load<Site>(siteId.Stream);
        site.SetRobotsDisallowedPaths(paths);
        await Commit(site);
    }

    public async Task SetCopyLine(SiteId siteId, CopyLine? copyLine)
    {
        var site = await Store.Load<Site>(siteId.Stream);
        site.SetCopyLine(copyLine);
        await Commit(site);
    }

    public async Task SetThemeToken(SiteId siteId, string token, string light, string dark)
    {
        var site = await Store.Load<Site>(siteId.Stream);
        site.SetThemeToken(token, light, dark);
        await Commit(site);
    }

    public async Task<PageId> CreatePage(SiteId siteId, string slug, string title)
    {
        var id = PageId.New();
        Assert.True(Slug.TryCreate(slug, out var parsed, out var error), error);
        await Commit(Page.Create(id, siteId, parsed, En, title));
        return id;
    }

    public async Task AddSection(PageId pageId, SectionNode section)
    {
        var page = await Store.Load<Page>(pageId.Stream);
        page.AddNode(NodeId.Root, page.Tree.Roots.Count, section);
        await Commit(page);
    }

    public async Task SetTitle(PageId pageId, string locale, string title)
    {
        var page = await Store.Load<Page>(pageId.Stream);
        page.ChangeTitle(new Locale(locale), title);
        await Commit(page);
    }

    public async Task SetMeta(PageId pageId, string locale, string? metaTitle, string? metaDescription)
    {
        var page = await Store.Load<Page>(pageId.Stream);
        page.ChangeMeta(new Locale(locale), metaTitle, metaDescription);
        await Commit(page);
    }

    public async Task SetArticle(PageId pageId, string? author, DateOnly? published)
    {
        var page = await Store.Load<Page>(pageId.Stream);
        page.SetArticle(author, published);
        await Commit(page);
    }

    public async Task ChangeSlug(PageId pageId, string slug)
    {
        Assert.True(Slug.TryCreate(slug, out var parsed, out var error), error);
        var page = await Store.Load<Page>(pageId.Stream);
        page.ChangeSlug(parsed);
        await Commit(page);
    }

    public async Task Publish(PageId pageId)
    {
        var page = await Store.Load<Page>(pageId.Stream);
        page.Publish();
        await Commit(page);
    }

    public async Task Unpublish(PageId pageId)
    {
        var page = await Store.Load<Page>(pageId.Stream);
        page.Unpublish();
        await Commit(page);
    }

    public async Task<long> SiteVersion(SiteId siteId) => (await Store.Load<Site>(siteId.Stream)).Version;

    // --------------------------------------------------------------- media assets

    public async Task<AssetId> CreateImageAsset(string name = "photo", params int[] widths)
    {
        if (widths.Length == 0)
        {
            widths = [480, 960, 1440];
        }

        var id = AssetId.New();
        var originalKey = $"originals/{id.Compact}/{name}.jpg";
        Media.Seed(originalKey, Bytes($"{name}-original"));
        await Commit(Asset.Upload(id, $"{name}.jpg", "image/jpeg", AssetKind.Image, 1000, originalKey));

        var variants = new List<ImageVariant>();
        foreach (var width in widths)
        {
            var key = $"derived/{id.Compact}/{width}.webp";
            Media.Seed(key, Bytes($"{name}-{width}"));
            variants.Add(new ImageVariant(width, width * 2 / 3, key, 1000));
        }

        var asset = await Store.Load<Asset>(id.Stream);
        asset.CompleteImageVariants(variants);
        await Commit(asset);
        return id;
    }

    /// <summary>
    /// Simulates a re-process: the derived storage keys stay, their content changes —
    /// which is exactly what the publisher's content-hash staleness must detect.
    /// </summary>
    public void MutateImageVariants(AssetId id, string salt)
    {
        foreach (var key in Media.Files.Keys.Where(k => k.StartsWith($"derived/{id.Compact}/", StringComparison.Ordinal)).ToList())
        {
            Media.Seed(key, Bytes(key + salt));
        }
    }

    /// <summary>A plain file upload (a PDF) — Ready the moment it lands, no processing pipeline.</summary>
    public async Task<AssetId> CreateFileAsset(string name = "paper", string extension = ".pdf")
    {
        var id = AssetId.New();
        var originalKey = $"originals/{id.Compact}/{name}{extension}";
        Media.Seed(originalKey, Bytes($"{name}-file"));
        await Commit(Asset.Upload(id, $"{name}{extension}", "application/pdf", AssetKind.File, 1000, originalKey));
        return id;
    }

    public async Task<AssetId> CreateSvgAsset(
        string svg = "<svg viewBox=\"0 0 10 10\"><path d=\"M0 0h10v10z\"/></svg>")
    {
        var id = AssetId.New();
        var originalKey = $"originals/{id.Compact}/icon.svg";
        Media.Seed(originalKey, Encoding.UTF8.GetBytes(svg));
        await Commit(Asset.Upload(id, "icon.svg", "image/svg+xml", AssetKind.Vector, svg.Length, originalKey));

        var cleanKey = $"derived/{id.Compact}/clean.svg";
        Media.Seed(cleanKey, Encoding.UTF8.GetBytes(svg));
        var asset = await Store.Load<Asset>(id.Stream);
        asset.CompleteSvgSanitize(cleanKey, 0);
        await Commit(asset);
        return id;
    }

    /// <summary>
    /// Attaches a ready dark-mode variant to an existing image asset. Its derived files
    /// live under a distinct <c>dark/{id}/</c> namespace so they never collide with (or
    /// get mutated alongside) the base variants under <c>derived/{id}/</c>.
    /// </summary>
    public async Task AddDarkImageVariant(AssetId id, params int[] widths)
    {
        if (widths.Length == 0)
        {
            widths = [480, 960, 1440];
        }

        var darkOriginal = $"originals/{id.Compact}/dark-source.png";
        Media.Seed(darkOriginal, Bytes($"{id.Compact}-dark-original"));
        var asset = await Store.Load<Asset>(id.Stream);
        asset.UploadDarkVariant(AssetKind.Image, darkOriginal, "image/png");
        await Commit(asset);

        var variants = new List<ImageVariant>();
        foreach (var width in widths)
        {
            var key = $"dark/{id.Compact}/{width}.webp";
            Media.Seed(key, Bytes($"{id.Compact}-dark-{width}"));
            variants.Add(new ImageVariant(width, width * 2 / 3, key, 1000));
        }

        asset = await Store.Load<Asset>(id.Stream);
        asset.CompleteDarkImageVariants(variants);
        await Commit(asset);
    }

    /// <summary>Re-processes the dark variant: same keys, new content — the content-hash staleness trigger.</summary>
    public void MutateDarkImageVariants(AssetId id, string salt)
    {
        foreach (var key in Media.Files.Keys
                     .Where(k => k.StartsWith($"dark/{id.Compact}/", StringComparison.Ordinal)).ToList())
        {
            Media.Seed(key, Bytes(key + salt));
        }
    }

    /// <summary>Reverts an asset to neutral by dropping its dark-mode variant.</summary>
    public async Task RemoveDarkVariant(AssetId id)
    {
        var asset = await Store.Load<Asset>(id.Stream);
        asset.RemoveDarkVariant();
        await Commit(asset);
    }

    /// <summary>Attaches a ready dark-mode SVG variant to an existing vector asset (inlined, never a file).</summary>
    public async Task AddDarkSvgVariant(
        AssetId id, string svg = "<svg viewBox=\"0 0 10 10\"><circle cx=\"5\" cy=\"5\" r=\"4\"/></svg>")
    {
        var darkOriginal = $"originals/{id.Compact}/dark-icon.svg";
        Media.Seed(darkOriginal, Encoding.UTF8.GetBytes(svg));
        var asset = await Store.Load<Asset>(id.Stream);
        asset.UploadDarkVariant(AssetKind.Vector, darkOriginal, "image/svg+xml");
        await Commit(asset);

        var cleanKey = $"dark/{id.Compact}/clean.svg";
        Media.Seed(cleanKey, Encoding.UTF8.GetBytes(svg));
        asset = await Store.Load<Asset>(id.Stream);
        asset.CompleteDarkSvg(cleanKey, 0);
        await Commit(asset);
    }

    public async Task<BlockDefinitionId> DefineBlock(string name, Node spec)
    {
        var id = BlockDefinitionId.New();
        await Commit(BlockDefinition.Define(id, name, spec));
        return id;
    }

    public async Task UpdateBlockSpec(BlockDefinitionId id, Node spec)
    {
        var block = await Store.Load<BlockDefinition>(id.Stream);
        block.ChangeSpec(spec);
        await Commit(block);
    }

    public async Task SetBlockOverride(
        PageId pageId, NodeId instanceId, NodeId definitionNodeId, string field, string value)
    {
        var page = await Store.Load<Page>(pageId.Stream);
        page.SetBlockOverride(instanceId, definitionNodeId, field, En, value);
        await Commit(page);
    }

    // -------------------------------------------------------------------- widgets

    /// <summary>
    /// Submits a widget through the real aggregate + projection path (not a shortcut), so the
    /// <see cref="WidgetRegistry"/> folds it exactly as production does. Left pending unless
    /// <paramref name="approve"/> is set. Returns the id for later approve/reject drivers.
    /// </summary>
    public async Task<WidgetSubmissionId> SubmitWidget(
        string tag,
        string bundleSource,
        string name = "Widget",
        IReadOnlyList<WidgetPropSpec>? props = null,
        bool approve = false,
        string requestedBy = "alice")
    {
        var id = WidgetSubmissionId.New();
        await Commit(WidgetSubmission.Submit(
            id, tag, name, description: "", placeholder: "", aspectRatio: null,
            eager: false, props ?? [], bundleSource, requestedBy));
        if (approve)
        {
            await ApproveWidget(id);
        }

        return id;
    }

    public async Task ApproveWidget(WidgetSubmissionId id, string approvedBy = "admin")
    {
        var submission = await Store.Load<WidgetSubmission>(id.Stream);
        submission.Approve(approvedBy);
        await Commit(submission);
    }

    /// <summary>Rewrites the widgets directory: manifest plus one bundle file per entry.</summary>
    public void WriteWidgets(params (string Tag, string Js)[] widgets)
    {
        var manifest = widgets.Select(widget => new
        {
            tag = widget.Tag,
            name = widget.Tag,
            bundle = $"{widget.Tag}.js",
            placeholder = $"{widget.Tag} placeholder",
            props = new[] { new { name = "text", label = "Text" } },
        });
        File.WriteAllText(Path.Combine(WidgetsDirectory, "manifest.json"), JsonSerializer.Serialize(manifest));
        foreach (var (tag, js) in widgets)
        {
            File.WriteAllText(Path.Combine(WidgetsDirectory, $"{tag}.js"), js);
        }
    }

    private static byte[] Bytes(string seed) => Encoding.UTF8.GetBytes($"imprint-test-content:{seed}");

    public async ValueTask DisposeAsync()
    {
        await Services.DisposeAsync();
        _database.Dispose();
        try
        {
            _root.Delete(recursive: true);
        }
        catch (IOException)
        {
            // Temp cleanup is best effort.
        }
    }
}
