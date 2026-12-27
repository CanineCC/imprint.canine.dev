using System.Text.Json;
using System.Text.Json.Serialization;

namespace Imprint.Publishing;

/// <summary>
/// The projection's durable checkpoint (docs/publishing.md §Publish manifest): per
/// page, the publish version and site (chrome) version it rendered, the public paths
/// it occupies and the content hashes of the assets it references. Staleness on the
/// next pass is "manifest vs. current read models"; deleting it (or the whole output
/// directory) is a full republish by construction. Serialization is deterministic —
/// sorted keys, stable formatting — because an unchanged site must produce an
/// unchanged manifest byte-for-byte (the zero-rewrite guarantee covers this file too).
/// </summary>
public sealed record PublishManifest
{
    public const string FileName = "publish-manifest.json";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public int SchemaVersion { get; init; } = 1;

    /// <summary>The Site stream version the whole output reflects — the chrome version.</summary>
    public long SiteVersion { get; init; }

    /// <summary>Keyed by the page id's compact ("N") form.</summary>
    public IReadOnlyDictionary<string, PageEntry> Pages { get; init; } =
        new SortedDictionary<string, PageEntry>(StringComparer.Ordinal);

    /// <summary>hash16 of the published stylesheet's content (also part of its file name).</summary>
    public string CssHash { get; init; } = "";

    /// <summary>
    /// Identity of the renderer that produced this output. The manifest already tracked
    /// every other input — content, chrome, assets, stylesheet, widget bundles — but not
    /// the code that turns them into markup. So a change to a view (a new attribute, a
    /// different element) reached no published page until something else happened to make
    /// that page stale, and the site kept serving markup its own renderer no longer
    /// produced. Recording the renderer makes a deploy that changes rendering republish
    /// everything, which is what "the output reflects the current code" has to mean.
    /// </summary>
    /// <remarks>
    /// Empty on a manifest written before this field existed. That reads as a mismatch and
    /// republishes once — the correct migration, and free, because re-rendering to
    /// byte-identical output writes nothing (the zero-rewrite guarantee).
    /// </remarks>
    public string RendererVersion { get; init; } = "";

    /// <summary>Tag → bundle content hash16, for widgets actually used on published pages.</summary>
    public IReadOnlyDictionary<string, string> WidgetBundles { get; init; } =
        new SortedDictionary<string, string>(StringComparer.Ordinal);

    public sealed record PageEntry
    {
        public long PublishedVersion { get; init; }

        public long RenderedAtSiteVersion { get; init; }

        /// <summary>Public directory paths this page occupies, default locale first (<c>/</c>, <c>/da/</c>).</summary>
        public IReadOnlyList<string> Paths { get; init; } = [];

        /// <summary>Sorted content hashes of every referenced publishable asset — the asset-staleness key.</summary>
        public IReadOnlyList<string> AssetHashes { get; init; } = [];

        /// <summary>
        /// Sorted tokens for cross-aggregate dependencies whose content the page's own
        /// version does not cover: the resolved path of every page it links to
        /// (<c>page:{id}={path|·unpublished}</c>) and the content hash of every block
        /// definition it instances (<c>block:{id}={hash}</c>). When a linked page's slug
        /// moves or a used block's content changes, this set differs and the page
        /// re-renders — the same mechanism as AssetHashes, one term wider.
        /// </summary>
        public IReadOnlyList<string> Dependencies { get; init; } = [];

        /// <summary>A render failure surfaced to the editor; null when the page published cleanly.</summary>
        public string? Error { get; init; }
    }

    /// <summary>
    /// The public paths whose page was added, changed or removed since <paramref name="before"/>, in order. Only what
    /// the page itself says counts: a new stylesheet, renderer or menu re-renders every page without making any of them
    /// news, and a figure fetched from another service (a <c>bake:</c> token) moves on its own all day. A page in
    /// <paramref name="unlisted"/> asks not to be listed, so it is never news either.
    /// </summary>
    public IReadOnlyList<string> PathsChangedSince(PublishManifest before, IReadOnlySet<string>? unlisted = null)
    {
        ArgumentNullException.ThrowIfNull(before);
        var changed = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var (id, page) in Pages)
        {
            if (unlisted?.Contains(id) == true)
            {
                continue;
            }

            var old = before.Pages.GetValueOrDefault(id);
            if (old is null
                || old.PublishedVersion != page.PublishedVersion
                || !old.Paths.SequenceEqual(page.Paths, StringComparer.Ordinal)
                || !old.AssetHashes.SequenceEqual(page.AssetHashes, StringComparer.Ordinal)
                || !Own(old).SequenceEqual(Own(page), StringComparer.Ordinal))
            {
                changed.UnionWith(page.Paths);
                changed.UnionWith(old?.Paths ?? []);
            }
        }

        foreach (var (id, old) in before.Pages)
        {
            if (!Pages.ContainsKey(id))
            {
                changed.UnionWith(old.Paths);
            }
        }

        return [.. changed];

        static IEnumerable<string> Own(PageEntry page) =>
            page.Dependencies.Where(token => !token.StartsWith("bake:", StringComparison.Ordinal));
    }

    public byte[] ToUtf8Json() => JsonSerializer.SerializeToUtf8Bytes(this, JsonOptions);

    /// <summary>
    /// Loads the checkpoint, tolerating absence and corruption: a manifest that cannot
    /// be trusted is treated as no manifest, which degrades to a full republish — the
    /// safe direction for a projection whose store is a directory.
    /// </summary>
    public static PublishManifest? Load(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return null;
            }

            var manifest = JsonSerializer.Deserialize<PublishManifest>(File.ReadAllBytes(path), JsonOptions);
            return manifest is { SchemaVersion: 1 } ? manifest : null;
        }
        catch (Exception e) when (e is IOException or JsonException or NotSupportedException)
        {
            return null;
        }
    }
}
