# Imprint — Publishing & Delivery Specification

The publisher (`Imprint.Publishing`) is a projection whose store is a directory.
It subscribes to domain events and keeps `<output>/` equal to "the published state of
the site, rendered". Deleting the directory and replaying produces the same bytes
(modulo content hashes, which are content-derived and therefore also identical).

## Output layout

```
<output>/
├── index.html                      # default locale, nav-first page (or /{slug}/)
├── {slug}/index.html               # default locale pages
├── {locale}/{slug}/index.html      # other locales (locale root: /{locale}/index.html)
├── 404.html
├── css/site.{hash}.css             # tokens + structural styles, one file, hashed
├── js/theme-toggle.js              # ~15 lines, only if… no: always inline instead — see §JS
├── assets/{assetId}-{width}.{hash}.webp
├── assets/{assetId}.{hash}.webm|svg|<original ext>
├── widgets/{tag}.{hash}.js         # only widgets actually used on published pages
├── sitemap.xml, robots.txt
├── llms.txt                        # the index a model reads: what this site is, page by page
├── llms-full.txt                   # the corpus: every page's prose, default locale, one file
├── {key}.txt                      # the site's IndexNow key (production only, see §IndexNow)
├── publish-manifest.json           # the projection's durable checkpoint
└── *.br / *.gz                     # precompressed siblings for text files
```

## The HTML contract (verified by tests)

Every published page:

- Valid HTML5, `<html lang="{locale}">`, UTF-8, viewport meta,
  `<title>` + meta description from page meta (fallback: title), canonical URL,
  `hreflang` alternates for every locale the page has content in (plus
  `x-default` → default locale).
- One stylesheet link (`css/site.{hash}.css`, immutable-cacheable).
- **Inline scripts only, and only these five, all tiny and optional**
  (`PublisherScripts`, pinned by `HtmlContractTests`):
  1. Theme toggle (~15 lines): reads `localStorage.imprintTheme`, sets
     `data-theme` on `<html>` before first paint (placed in `<head>`, blocking by
     design to avoid flash), wires the toggle button if the page has one.
  2. Language preference (~20 lines, `<head>`): picks the visitor's language from
     the page's own hreflang alternates before first paint.
  3. Nav toggle (~45 lines, every page): the mobile menu sheet and its accordions.
  4. Diagram enlarger (~120 lines, only when the page inlines an SVG): on a phone, a
     diagram drawn wider than the screen shrinks to fit and gets a "Tap to enlarge"
     button that opens it full-screen at its drawn size (a `<dialog>`; the back
     gesture closes it). Without it the diagram simply stays shrunk.
  5. Island loader (~1 KB, only when the page contains widgets): finds
     `[data-island]`, `IntersectionObserver` with 200px rootMargin, injects
     `<script type="module" src>` once per bundle. `data-island-eager` skips the
     observer.
  No other JavaScript. No framework. No external requests of any kind (fonts are
  system stacks; analytics is your problem, deliberately).
- Widgets render as
  `<x-tag prop-a="…" data-island="/widgets/x-tag.{hash}.js">…fallback content…</x-tag>`
  (server-rendered fallback/placeholder content comes from the widget manifest's
  `placeholder` setting; custom elements upgrade in place — no layout shift for
  fixed-aspect widgets).
- Images: `<img src="…960.webp" srcset="480w, 960w, 1440w, 1920w (as available)"
  sizes="…computed from the column context…" width height loading="lazy"
  decoding="async" alt="…">`. First image in the first section gets
  `loading="eager" fetchpriority="high"` (LCP care). `width`/`height` always present
  (from variant metadata) — zero CLS.
- Videos: `<video>` WebM source; Ambient mode = `autoplay muted loop playsinline`
  (+`disableremoteplayback`), Player mode = `controls preload="metadata"`.
- SVGs: inlined (sanitized at ingest, re-checked at publish), `role="img"` +
  `aria-label` from alt, or `aria-hidden="true"` when alt empty. On a phone they
  shrink to the column; the diagram enlarger (script 4) offers the full-size view.
- Navigation: `<nav>` with `aria-current="page"`; skip-link; exactly one `<h1>` per
  page is the editor's job (the inspector warns), landmarks: `header/main/footer`.

## The machine layer: `llms.txt` and `llms-full.txt`

Both are generated from the same content the pages render, never authored on the
server. That is the point: a hand-written file drifts silently, because nothing
compares it to the site. These go stale only if the site does.

- **`llms.txt`** — the index. The site's own preamble if it has set one
  (`Site.LlmsPreamble`, `set_llms_preamble`), otherwise a generated header, then
  every page as title + URL + meta description. Capped at 200 pages; past that it
  states how many it left out and points at `sitemap.xml`.
- **`llms-full.txt`** — the corpus. The same header, then every page's body prose:
  headings as Markdown (as plain words: a heading's `<em>` accent mark is removed, as it is
  for anchors and the contents list), rich text as plain text, buttons as resolved links, images
  as their alt text. Sourced from the page **tree**, not the rendered HTML — pages
  that are not stale are never rendered, so their HTML is not in memory, and block
  instances are resolved through `OverrideApplier` so the file quotes what the page
  shows rather than what its block definitions say. Bounded at ~1M characters,
  cutting between pages and stating the omission.

Both are default-locale only: a model asking what a site says needs one answer, not
the same answer per language. Both are swept, precompressed and cached like any
other text output.

**SEO-only paths.** A site can serve thousands of generated pages that are perfectly
good search-engine content and pure noise to a model trying to learn what the site
is. Nothing about how a page was produced says which it is — on the CAI site the
rubric catalogues are syndicated exactly like the survey long tail — so the site
declares the paths: `Site.SetLlmsExcludedPaths(["surveys", "dimensions/rubric*"])`,
MCP tool `set_llms_excluded_paths`. Each prefix covers itself and everything under it,
so `surveys/github` would still leave the `/surveys/` index page listed. A trailing
`*` on the last segment matches by segment prefix instead — `dimensions/rubric*` covers
every dated `rubric-2026.08.19` snapshot, including ones minted after the policy was
written, which a literal list would silently miss. Both LLM files then state how many
pages were left out and point at the sitemap: a file that silently drops a section of
the site reads as the whole site.

`sitemap.xml` is never affected, and neither is `robots.txt`. Those pages exist to be
indexed, which is precisely what a sitemap is for. Note the scope of this setting: it
governs what the two curated files *say*, not what any crawler is *allowed to fetch*.
Keeping a path out of llms.txt does not keep GPTBot out of it — that is a robots.txt
decision, and a different one, because the AI crawlers that answer questions about a
site are not the same as the ones that train on it.

## Theme → CSS

`ThemeCss.Emit(theme)` produces:

```css
:root { color-scheme: light dark;
  --ip-background: light-dark(#fff, #111); …one custom prop per token… ;
  --ip-font-heading: …stack…; --ip-text-base: clamp(…fluid from BaseSizePx/Scale…); … }
:root[data-theme=light] { color-scheme: light } /* explicit override via toggle */
:root[data-theme=dark]  { color-scheme: dark }
```

plus the structural styles for layout primitives (authored once in
`Imprint.Rendering/styles/imprint-base.css`, appended verbatim):
`.ip-section` (container-type: inline-size; width variants map to max-width tracks),
`.ip-stack` (flex column, gap variants), `.ip-columns` (grid, `--cols-template` from
ratios, collapses to single column under its `CollapseBelowPx` via container query
classes `.ip-collapse-480/640/768`), `.ip-grid`
(`repeat(auto-fill, minmax(min(var(--min-item), 100%), 1fr))`), typography scale,
buttons, prose styles for richtext. The same file styles the editor canvas —
**pixel-identical preview by construction**.

`light-dark()` requires the modern baseline (2024+ browsers) — accepted and documented;
the graceful floor is "light theme everywhere" because the light values are the
function's first argument evaluated under `color-scheme: light`.

## Publish manifest (the checkpoint)

```json
{ "schemaVersion": 1,
  "siteVersion": 42,
  "pages": { "<pageId>": { "publishedVersion": 17, "renderedAtSiteVersion": 42,
                            "paths": ["/", "/da/"], "assetHashes": ["…"] } },
  "cssHash": "…", "widgetBundles": { "x-countdown": "…hash…" } }
```

Staleness rules (drive both auto-republish and the editor's badges):

- page stale ⇔ `publishedVersion < page.PublishedVersion` (a newer publish decision)
  — republish page.
- chrome stale ⇔ `renderedAtSiteVersion < site.Version` — republish all published
  pages (debounced 2 s so a theme-editing session doesn't re-render per keystroke).
- asset stale ⇔ a used asset re-processed — republish referencing pages
  (via `AssetUsage`).
- syndicated page stale ⇔ its stored content hash changed. A pushed page has no aggregate
  and so no publish version to compare (it is created at version 0 and stays there), which
  makes its hash its version. That hash covers everything a reader sees and deliberately
  *not* the node ids this side mints on every parse — hashing those made an unchanged
  re-push a new page, so the endpoint answered `changed: true` to every push and the
  publisher re-rendered the whole syndicated corpus on every producer sweep.
- `page.unpublished`/`page.deleted` — remove files (and locale variants) + manifest
  entry; stale-file sweep removes anything on disk not reachable from the manifest
  (hash rotation cleanup).

The publisher never throws at the editor: a page render failure (e.g. slug collision)
lands in the manifest as `"error": "…"` and surfaces in the editor status bar.

## IndexNow (telling search engines what changed)

After a publish, `IndexNowAnnouncer` tells the search engines behind [IndexNow](https://www.indexnow.org) (Bing and
others; Google does not take part) which pages were added, changed or removed.

- **The key** proves the site is ours. It is public by design, so it is derived from the site's id (`IndexNowKey`) and
  written to `{key}.txt` at the root of every real output. Nothing has to be set up.
- **What counts as changed** is what the page itself says: its content, address, pictures and links
  (`PublishManifest.PathsChangedSince`). A new stylesheet, menu or renderer re-renders every page and announces none,
  and neither does a figure fetched from another service. A site that is published for the first time is announced whole.
- **Only what readers see** is announced: the site's one environment, or the last one when there are several. A preview
  and a Test environment never are, and an address without `https` is not either.
- **The site must answer with its own key first.** A copy of the data on another machine announces nothing.
- **A publish never waits for it.** Changes are gathered for two minutes, sent in messages of at most 10,000 addresses,
  tried five times (a key is refused with 403 the first time it is seen, and looked up afterwards) and then dropped with a warning in the log: the sitemap lists the same pages.
- It runs in production only. Turn it off with `Imprint:IndexNow=false`.

## Imprint.Site (the host)

Kestrel static file host over `<output>/`: content-hash pattern ⇒
`Cache-Control: public, max-age=31536000, immutable`; HTML/manifest ⇒
`no-cache` + ETag; serves precompressed `.br`/`.gz` when acceptable;
maps `/{path}/` → `index.html`; custom 404 → `404.html`; correct MIME for
webp/webm/svg/js modules. ~150 lines including comments — the point is to show the
whole delivery story fits in one file you can read.

## Performance budget (enforced in E2E)

Published page with images and one widget, over the wire (brotli): HTML ≤ 15 KB,
CSS ≤ 12 KB, inline JS ≤ 1.5 KB, zero external requests, zero CLS from images,
no JS parse cost until a widget approaches the viewport.
