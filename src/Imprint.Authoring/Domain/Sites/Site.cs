using Imprint.Authoring.Domain.Pages;
using Imprint.Authoring.Domain.Sites.Events;
using Imprint.EventSourcing;

namespace Imprint.Authoring.Domain.Sites;

/// <summary>
/// Site identity, locales, theme and navigation. The stream version doubles as the
/// "chrome version" in the publish manifest — any theme or navigation change marks
/// every published page stale — which is why unchanged-value edits deliberately raise
/// nothing: a no-op must not trigger a full republish.
/// </summary>
public sealed class Site : AggregateRoot
{
    public const int MaxNameLength = 100;
    public const int MaxLocales = 10;

    // Top-level nav entries and per-group children are capped separately: a grouped menu
    // (dropdowns) legitimately holds far more links than a flat bar, so the flat 20 became
    // 20 top-level entries × up to 12 children each (matches the marketing header's shape).
    public const int MaxNavigationItems = 20;
    public const int MaxNavigationChildren = 12;

    public const int MaxFooterGroups = 8;
    public const int MaxFooterLinksPerGroup = 20;
    public const int MaxEnvironments = 8;
    public const int MaxEnvironmentNameLength = 40;
    public const int MaxCollaborators = 20;
    public const int MaxCollaboratorEmailLength = 254;

    // Generous, because this is prose a site writes about itself, but bounded: llms.txt is
    // read whole by a model, and an unbounded preamble is the same defect as an unbounded
    // page list.
    public const int MaxLlmsPreambleLength = 20_000;

    // A handful of prefixes is a policy; a hundred is a page list by another name, and the
    // publisher would be filtering every page against all of them on every pass.
    public const int MaxLlmsExcludedPaths = 20;

    // A crawl policy is a few lines; more than this is a site map written backwards.
    public const int MaxRobotsDisallowedPaths = 20;

    private readonly List<Locale> _locales = [];
    private readonly List<string> _collaborators = [];
    private readonly List<SiteReviewer> _reviewers = [];
    private IReadOnlyList<NavigationItem> _navigation = [];
    private IReadOnlyList<FooterLinkGroup> _footerGroups = [];
    private IReadOnlyList<DeployEnvironment> _environments = [];

    public SiteId Id { get; private set; }
    public string Name { get; private set; } = string.Empty;

    // What this site publishes, and therefore how an author enters it — a page tree or a
    // stream of posts. Everything else on this aggregate applies to both.
    public SiteKind Kind { get; private set; } = SiteKind.Site;

    // Insertion order is preserved deliberately: the first locale is the created
    // default, and the editor lists locales in the order editors added them.
    public IReadOnlyList<Locale> Locales => _locales;
    public Locale DefaultLocale { get; private set; }
    public Theme Theme { get; private set; } = Theme.Default;
    public IReadOnlyList<NavigationItem> Navigation => _navigation;

    // Marketing chrome around the page content. All optional: a site with none renders the
    // plain shell (site name → home, flat nav, minimal footer), exactly as before.
    public IReadOnlyList<FooterLinkGroup> FooterGroups => _footerGroups;
    public HeaderAction? HeaderCta { get; private set; }
    public HeaderAction? HeaderQuiet { get; private set; }
    public CopyLine? CopyLine { get; private set; }

    /// <summary>The footer attribution, or null to keep the publisher default.</summary>
    public Byline? Byline { get; private set; }

    // Brand imagery, both optional. The favicon is the tab/bookmark icon; the header logo
    // replaces the CSS brand dot in the published header and footer. Each points at an
    // asset in the shared library (validated to exist by the slice), or null for "none".
    /// <summary>
    /// The page served at "/", when the site has chosen one. Null means the nav-first page,
    /// which is how every site behaved before this was explicit.
    /// </summary>
    public PageId? HomePageId { get; private set; }

    public AssetId? FaviconAssetId { get; private set; }
    public AssetId? HeaderLogoAssetId { get; private set; }

    // The share card image. Not the logo: og:image wants a wide picture (1200x630-ish) and
    // platforms reject the wrong shape rather than cropping it, so this is its own choice.
    public AssetId? SocialImageAssetId { get; private set; }

    // What llms.txt says about this site before the generated page index. A page list
    // alone tells a model what pages exist and nothing about what the site IS.
    public string? LlmsPreamble { get; private set; }

    // Path prefixes whose pages are published for search engines but kept out of llms.txt
    // and llms-full.txt: each prefix and everything nested under it. A site can serve
    // thousands of generated pages that are perfectly good SEO and pure noise to a model
    // trying to learn what the site is — and only the site knows which those are, because
    // nothing about how a page was produced says whether it is worth reading.
    public IReadOnlyList<string> LlmsExcludedPaths { get; private set; } = [];

    // robots.txt path patterns (RFC 9309: from the root, '*' anywhere, a query string allowed) this site asks crawlers
    // to skip. Owner 2026-11-18: cca.canine.dev shares its host with a public survey gallery served by another
    // application, and a crawler fetched every old run and raw file of it. Empty is the normal case: allow everything.
    public IReadOnlyList<string> RobotsDisallowedPaths { get; private set; } = [];

    /// <summary>Old addresses on this site and where each now lives (see <see cref="SetRedirects"/>).</summary>
    public IReadOnlyList<SiteRedirect> Redirects { get; private set; } = [];

    public const int MaxRedirects = 500;

    /// <summary>The LinkedIn senders the site's articles may post as (see <see cref="SetLinkedInSenders"/>).</summary>
    public IReadOnlyList<LinkedInSender> LinkedInSenders { get; private set; } = [];

    /// <summary>
    /// Replaces the LinkedIn senders: each a key an article or update names (lower-cased), a display name, and the
    /// author URN that posts: a page (<c>urn:li:organization:{digits}</c>) or a member (<c>urn:li:person:{id}</c>).
    /// Refused: any other URN, a key listed twice, and a sender with no name.
    /// </summary>
    public void SetLinkedInSenders(IReadOnlyList<LinkedInSender>? senders)
    {
        var list = new List<LinkedInSender>();
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var sender in senders ?? [])
        {
            var key = (sender.Key ?? "").Trim().ToLowerInvariant();
            var name = (sender.Name ?? "").Trim();
            var urn = (sender.OrganizationUrn ?? "").Trim();
            if (key.Length == 0 || !key.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-'))
            {
                throw new DomainException($"'{sender.Key}' is not a sender key: lower-case letters, digits and hyphens.");
            }

            if (name.Length == 0)
            {
                throw new DomainException($"Sender '{key}' needs a name, shown to the author choosing it.");
            }

            if (!System.Text.RegularExpressions.Regex.IsMatch(urn, @"^(urn:li:organization:\d+|urn:li:person:[A-Za-z0-9_-]+)$"))
            {
                throw new DomainException(
                    $"'{urn}' is neither a LinkedIn page nor a member: give it as urn:li:organization:{{id}} or urn:li:person:{{id}}.");
            }

            if (!keys.Add(key))
            {
                throw new DomainException($"Sender '{key}' is listed twice.");
            }

            list.Add(new LinkedInSender(key, name, urn));
        }

        if (list.SequenceEqual(LinkedInSenders))
        {
            return;
        }

        Raise(new SiteLinkedInSendersChanged(list));
    }

    // Emails of the people who may edit this site besides its owner, in the order they
    // were added. The owner is not in this list — it lives on the site.created envelope
    // actor (see SiteOverview), so the two never drift.
    public IReadOnlyList<string> Collaborators => _collaborators;

    /// <summary>
    /// The people who sign posts off before they go public, in the order they were named; empty when the
    /// site has none. Each is mailed when a post is submitted, and any one of them may approve it.
    /// </summary>
    public IReadOnlyList<SiteReviewer> Reviewers => _reviewers;

    /// <summary>Whether posts on this site need a sign-off at all.</summary>
    public bool HasReviewer => _reviewers.Count > 0;

    /// <summary>Whether <paramref name="login"/> is one of the site's reviewers (emails match without regard to case).</summary>
    public bool IsReviewer(string? login) => ReviewerFor(login) is not null;

    /// <summary>The reviewer who signs in as <paramref name="login"/>, or null when that login reviews nothing here.</summary>
    public SiteReviewer? ReviewerFor(string? login) =>
        login is { Length: > 0 }
            ? _reviewers.FirstOrDefault(r => string.Equals(r.Email, login, StringComparison.OrdinalIgnoreCase))
            : null;

    /// <summary>
    /// The reviewers as one phrase for a sentence, by name (the email when a reviewer has no name):
    /// "Jimmy Borch", "Jimmy Borch or Lasse Overgaard". Null when the site has no reviewer.
    /// </summary>
    public string? ReviewerLabels(string conjunction) =>
        HasReviewer ? SiteReviewer.Join([.. _reviewers.Select(r => r.Label)], conjunction) : null;

    /// <summary>The site's posts in the order its editors put them; posts not in it come after, newest first.</summary>
    public IReadOnlyList<PostId> PostOrder { get; private set; } = [];

    /// <summary>A retired site: out of the lists, and nothing of it may be published until it is restored.</summary>
    public bool IsArchived { get; private set; }

    // The site's deploy targets, in promotion order (e.g. Test → Staging → Production).
    // A site with none has never been given a publish destination; the dashboard's gear
    // is where they are configured.
    public IReadOnlyList<DeployEnvironment> Environments => _environments;

    public override string StreamId => Id.Stream;

    public static Site Create(SiteId id, string name, Locale defaultLocale, SiteKind kind = SiteKind.Site)
    {
        var site = new Site();
        site.Raise(new SiteCreated(id, ValidName(name), defaultLocale, kind));
        return site;
    }

    public void Rename(string name)
    {
        var newName = ValidName(name);
        if (newName == Name)
        {
            return;
        }

        Raise(new SiteRenamed(newName));
    }

    public void AddLocale(Locale locale)
    {
        if (_locales.Contains(locale))
        {
            throw new DomainException($"The locale '{locale}' is already on this site.");
        }

        if (_locales.Count >= MaxLocales)
        {
            throw new DomainException($"A site can have at most {MaxLocales} locales.");
        }

        Raise(new SiteLocaleAdded(locale));
    }

    public void RemoveLocale(Locale locale)
    {
        if (!_locales.Contains(locale))
        {
            throw new DomainException($"The locale '{locale}' is not on this site.");
        }

        if (locale == DefaultLocale)
        {
            throw new DomainException(
                $"'{locale}' is the default locale and cannot be removed. Make another locale the default first.");
        }

        // Content already written in this locale stays in the page streams — that is
        // event sourcing working as intended (history is never rewritten), not an
        // oversight: re-adding the locale later brings every translation back. It is
        // also fine that navigation label overrides may still carry this locale —
        // labels resolve with fallback, so those values simply stop being used.
        Raise(new SiteLocaleRemoved(locale));
    }

    /// <summary>
    /// Copy the site chrome's text — navigation labels, footer headings and links, the
    /// header actions and the fine-print line — from <paramref name="source"/> into
    /// <paramref name="target"/> wherever the target has nothing yet.
    /// </summary>
    /// <remarks>
    /// The page counterpart of this lives on <c>Page</c>; chrome needs its own because it
    /// is a different aggregate, and leaving it out is the more visible half of the bug:
    /// unseeded chrome resolves to the default locale, so a translated page would carry a
    /// header and footer in the wrong language.
    /// <para>
    /// It rebuilds the structures and hands them to the ordinary setters, so every
    /// invariant those enforce — a group needs a label, an external link needs a label —
    /// is enforced here too, and no new event is introduced.
    /// </para>
    /// </remarks>
    public void SeedChromeLocale(Locale target, Locale source)
    {
        if (target == source)
        {
            throw new DomainException("A locale cannot be seeded from itself.");
        }

        SetNavigation([.. _navigation.Select(item => item with
        {
            Label = Seeded(item.Label, target, source),
            Children = [.. item.Children.Select(child => child with
            {
                Label = Seeded(child.Label, target, source),
                Description = Seeded(child.Description, target, source),
            })],
        })]);

        SetFooter([.. _footerGroups.Select(group => new FooterLinkGroup(
            Seeded(group.Heading, target, source) ?? group.Heading,
            [.. group.Links.Select(link => link with { Label = Seeded(link.Label, target, source) })]))]);

        SetHeaderActions(
            HeaderCta is null ? null : HeaderCta with { Label = Seeded(HeaderCta.Label, target, source)! },
            HeaderQuiet is null ? null : HeaderQuiet with { Label = Seeded(HeaderQuiet.Label, target, source)! });

        if (CopyLine is not null)
        {
            SetCopyLine(new CopyLine(Seeded(CopyLine.Text, target, source)!));
        }
    }

    /// <summary>The text with the target locale filled from the source, or unchanged when there is nothing to fill.</summary>
    private static LocalizedText? Seeded(LocalizedText? text, Locale target, Locale source) =>
        text is null || text.Has(target) || !text.Has(source)
            ? text
            : text.With(target, text.Get(source)!);

    public void ChangeDefaultLocale(Locale locale)
    {
        if (!_locales.Contains(locale))
        {
            throw new DomainException(
                $"'{locale}' is not one of this site's locales. Add it before making it the default.");
        }

        Raise(new SiteDefaultLocaleChanged(locale));
    }

    public void SetThemeToken(string token, string light, string dark)
    {
        if (!ThemeTokens.IsKnown(token))
        {
            throw new DomainException(
                $"'{token}' is not a theme token. Known tokens: {string.Join(", ", ThemeTokens.All)}.");
        }

        var lightValue = light.Trim();
        var darkValue = dark.Trim();
        if (!CssColor.IsValid(lightValue))
        {
            throw new DomainException($"'{light}' is not a valid CSS color for the light value of '{token}'.");
        }

        if (!CssColor.IsValid(darkValue))
        {
            throw new DomainException($"'{dark}' is not a valid CSS color for the dark value of '{token}'.");
        }

        if (new ThemeToken(lightValue, darkValue) == Theme.Tokens.Get(token))
        {
            return;
        }

        Raise(new SiteThemeTokenChanged(token, lightValue, darkValue));
    }

    public void SetTypography(Typography typography)
    {
        if (!typography.IsValid)
        {
            throw new DomainException(
                $"Typography is out of range: base size {Typography.MinBaseSizePx}–{Typography.MaxBaseSizePx} px, " +
                $"scale ratio {Typography.MinScaleRatio}–{Typography.MaxScaleRatio}, radius 0–{Typography.MaxRadiusPx} px.");
        }

        if (typography == Theme.Typography)
        {
            return;
        }

        Raise(new SiteTypographyChanged(typography));
    }

    public void SetNavigation(IReadOnlyList<NavigationItem> items)
    {
        if (items.Count > MaxNavigationItems)
        {
            throw new DomainException($"Navigation can hold at most {MaxNavigationItems} items.");
        }

        foreach (var item in items)
        {
            ValidateNavigationItem(item);
        }

        // A same-site destination may appear at most once as a top-level DIRECT link — that
        // is what makes navigation order and the home page (nav-first page) well-defined.
        // Compared as links, so three sections of the front page are three destinations while
        // the page itself stays unique. Group children and external links are exempt.
        var topLevelPages = items.Select(i => i.Link).OfType<PageLink>().ToList();
        if (topLevelPages.Distinct().Count() != topLevelPages.Count)
        {
            throw new DomainException("Navigation cannot contain the same page twice.");
        }

        // Whether each PageId points at an existing, undeleted page is a cross-aggregate
        // question, checked by the slice against the PageList read model. Accepted race:
        // a page deleted in the same instant leaves a dangling item, which the renderer
        // skips — never a broken link in the published output.
        if (_navigation.SequenceEqual(items))
        {
            return;
        }

        Raise(new SiteNavigationChanged([.. items]));
    }

    private static void ValidateNavigationItem(NavigationItem item)
    {
        if (item.IsGroup)
        {
            // A group is a heading + its dropdown children: it needs a label and at least
            // one child, and neither a direct link (it is not one) nor too many children.
            if (item.Link is not null)
            {
                throw new DomainException("A navigation group cannot also be a direct link.");
            }

            if (item.Label is null || item.Label.IsEmpty)
            {
                throw new DomainException("A navigation group must have a label.");
            }

            if (item.Children.Count > MaxNavigationChildren)
            {
                throw new DomainException($"A navigation group can hold at most {MaxNavigationChildren} links.");
            }

            foreach (var child in item.Children)
            {
                // An external child link's label is the only text it has, so require it;
                // a page child may omit the label and inherit the page title.
                if (NeedsOwnLabel(child.Link) && (child.Label is null || child.Label.IsEmpty))
                {
                    throw new DomainException("An external navigation link must have a label.");
                }
            }

            return;
        }

        // A direct entry must have a link; an external one must carry its own label.
        if (item.Link is null)
        {
            throw new DomainException("A navigation entry must be either a link or a group with children.");
        }

        if (NeedsOwnLabel(item.Link) && (item.Label is null || item.Label.IsEmpty))
        {
            throw new DomainException("An external navigation link must have a label.");
        }
    }

    /// <summary>
    /// Which links cannot borrow their text. An external one has no page to borrow from; a link
    /// into a section of a page could borrow the page's title, but then a menu of three sections
    /// of the front page would read "Home, Home, Home" — the section is the point, so it has to
    /// be named.
    /// </summary>
    private static bool NeedsOwnLabel(Link? link) => link is ExternalLink or PageLink { Fragment: not null };

    /// <summary>Replace the footer's named link columns. Empty clears the footer.</summary>
    public void SetFooter(IReadOnlyList<FooterLinkGroup> groups)
    {
        if (groups.Count > MaxFooterGroups)
        {
            throw new DomainException($"The footer can hold at most {MaxFooterGroups} link groups.");
        }

        foreach (var group in groups)
        {
            if (group.Heading.IsEmpty)
            {
                throw new DomainException("A footer link group must have a heading.");
            }

            if (group.Links.Count > MaxFooterLinksPerGroup)
            {
                throw new DomainException($"A footer link group can hold at most {MaxFooterLinksPerGroup} links.");
            }

            foreach (var link in group.Links)
            {
                if (link.Link is ExternalLink && (link.Label is null || link.Label.IsEmpty))
                {
                    throw new DomainException("An external footer link must have a label.");
                }
            }
        }

        if (_footerGroups.SequenceEqual(groups))
        {
            return;
        }

        Raise(new SiteFooterChanged([.. groups]));
    }

    /// <summary>
    /// Set (or clear, with two nulls) the header's primary CTA and quiet link. They share
    /// a slot and the editor sets them together, so one call carries both.
    /// </summary>
    public void SetHeaderActions(HeaderAction? cta, HeaderAction? quiet)
    {
        foreach (var action in new[] { cta, quiet })
        {
            if (action is not null && action.Label.IsEmpty)
            {
                throw new DomainException("A header action must have a label.");
            }
        }

        if (Equals(HeaderCta, cta) && Equals(HeaderQuiet, quiet))
        {
            return;
        }

        Raise(new SiteHeaderActionsChanged(cta, quiet));
    }

    /// <summary>
    /// Set (or clear, with null) the page served at the site root. Clearing restores the
    /// legacy behaviour — the nav-first page — which is what a site that has never set one
    /// still does. Whether the page exists and belongs to this site is a cross-aggregate
    /// question the slice checks; the aggregate only records the choice. No-op idempotent
    /// on an unchanged value.
    /// </summary>
    public void SetHomePage(PageId? homePageId)
    {
        if (Equals(HomePageId, homePageId))
        {
            return;
        }

        Raise(new SiteHomePageChanged(homePageId));
    }

    /// <summary>
    /// Set (or clear, with null) the site's favicon — the tab/bookmark icon. Whether the
    /// asset id exists is a cross-aggregate question the slice checks against the asset
    /// library; the aggregate only records the choice. No-op idempotent on an unchanged value.
    /// </summary>
    public void SetFavicon(AssetId? faviconAssetId)
    {
        if (Equals(FaviconAssetId, faviconAssetId))
        {
            return;
        }

        Raise(new SiteFaviconChanged(faviconAssetId));
    }

    /// <summary>
    /// Set (or clear, with null) the site's header logo — rendered in place of the brand
    /// dot in the published header and footer. Same cross-aggregate note as
    /// <see cref="SetFavicon"/>. No-op idempotent on an unchanged value.
    /// </summary>
    public void SetHeaderLogo(AssetId? headerLogoAssetId)
    {
        if (Equals(HeaderLogoAssetId, headerLogoAssetId))
        {
            return;
        }

        Raise(new SiteHeaderLogoChanged(headerLogoAssetId));
    }

    /// <summary>
    /// Set (or clear, with null) the site's share card image — the <c>og:image</c> every
    /// page carries. Same cross-aggregate note as <see cref="SetFavicon"/>. No-op
    /// idempotent on an unchanged value.
    /// </summary>
    public void SetSocialImage(AssetId? socialImageAssetId)
    {
        if (Equals(SocialImageAssetId, socialImageAssetId))
        {
            return;
        }

        Raise(new SiteSocialImageChanged(socialImageAssetId));
    }

    /// <summary>
    /// Set (or clear, with null) the llms.txt preamble — the site's own account of itself,
    /// emitted above the generated page index. No-op idempotent on an unchanged value.
    /// </summary>
    public void SetLlmsPreamble(string? preamble)
    {
        var trimmed = string.IsNullOrWhiteSpace(preamble) ? null : preamble.Trim();
        if (LlmsPreamble == trimmed)
        {
            return;
        }

        if (trimmed is { Length: > MaxLlmsPreambleLength })
        {
            throw new DomainException(
                $"The llms.txt preamble is limited to {MaxLlmsPreambleLength} characters.");
        }

        Raise(new SiteLlmsPreambleChanged(trimmed));
    }

    /// <summary>
    /// Declare which path prefixes are published for search engines only, and therefore
    /// stay out of llms.txt and llms-full.txt. Each prefix covers itself and everything
    /// nested under it: <c>surveys/github</c> excludes <c>surveys/github/…</c> but leaves
    /// <c>surveys/</c> itself listed. Null or empty clears the policy. Nothing here touches
    /// sitemap.xml — these pages exist to be indexed, which is the whole point.
    /// <para>
    /// A trailing <c>*</c> on the last segment matches by segment prefix rather than by
    /// whole segment: <c>dimensions/rubric*</c> covers every dated
    /// <c>dimensions/rubric-2026.08.19</c> snapshot. Without it a site that mints one of
    /// those a week would have to re-declare its policy every time, and would silently
    /// keep listing the ones nobody remembered to add.
    /// </para>
    /// </summary>
    /// <summary>
    /// Replaces the redirect table: each old address (a site path, stored as <c>/a/b/</c>) and where it
    /// now lives (an https URL, or a site path). The publisher writes a redirect page at an old address
    /// only where no published page occupies it, so a redirect can never hide live content; adding
    /// one is how a page is retired AFTER it has been unpublished. Refused: the root, anything that is
    /// not a plain path (<c>..</c>, <c>?</c>, <c>#</c>, <c>//</c>), a target that is neither https nor a
    /// site path (a redirect target is a script sink: <c>javascript:</c> in one runs on load), a source
    /// listed twice, and a redirect to itself.
    /// </summary>
    public void SetRedirects(IReadOnlyList<SiteRedirect>? redirects)
    {
        var table = new List<SiteRedirect>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var redirect in redirects ?? [])
        {
            var from = RedirectSource(redirect.From);
            var to = (redirect.To ?? "").Trim();
            var siteRelative = to.StartsWith('/') && !to.StartsWith("//", StringComparison.Ordinal);
            var https = Uri.TryCreate(to, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps;
            if (!siteRelative && !https)
            {
                throw new DomainException($"'{to}' is not a redirect target: give an https URL or a path on this site (/new/).");
            }

            if (!seen.Add(from))
            {
                throw new DomainException($"'{from}' is listed twice: one old address can only lead to one place.");
            }

            if (siteRelative && RedirectSource(to) == from)
            {
                throw new DomainException($"'{from}' redirects to itself.");
            }

            table.Add(new SiteRedirect(from, to));
        }

        if (table.Count > MaxRedirects)
        {
            throw new DomainException($"A site can carry at most {MaxRedirects} redirects.");
        }

        if (table.SequenceEqual(Redirects))
        {
            return;
        }

        Raise(new SiteRedirectsChanged(table));
    }

    private static string RedirectSource(string? path)
    {
        var trimmed = (path ?? "").Trim();
        var segments = trimmed.Trim('/').Split('/');
        if (trimmed.StartsWith("//", StringComparison.Ordinal) || trimmed.Trim('/').Length == 0
            || trimmed.IndexOfAny(['?', '#', '\\', ' ']) >= 0 || segments.Any(s => s is "" or "." or ".."))
        {
            throw new DomainException($"'{path}' is not an old address: give a path on this site such as /guide-read-only-by-design/ (not the root).");
        }

        return "/" + string.Join('/', segments) + "/";
    }

    public void SetLlmsExcludedPaths(IReadOnlyList<string>? paths)
    {
        var cleaned = new List<string>();
        foreach (var path in paths ?? [])
        {
            var trimmed = path?.Trim().Trim('/').ToLowerInvariant();
            if (string.IsNullOrEmpty(trimmed))
            {
                continue;
            }

            if (!IsPathPrefixShaped(trimmed))
            {
                throw new DomainException(
                    $"'{path}' is not a valid path prefix: use slug-shaped segments separated by '/', e.g. 'surveys/github'.");
            }

            if (!cleaned.Contains(trimmed, StringComparer.Ordinal))
            {
                cleaned.Add(trimmed);
            }
        }

        if (cleaned.Count > MaxLlmsExcludedPaths)
        {
            throw new DomainException(
                $"At most {MaxLlmsExcludedPaths} excluded path prefixes are allowed.");
        }

        if (LlmsExcludedPaths.SequenceEqual(cleaned, StringComparer.Ordinal))
        {
            return;
        }

        Raise(new SiteLlmsExcludedPathsChanged(cleaned));
    }

    public void SetRobotsDisallowedPaths(IReadOnlyList<string>? paths)
    {
        var cleaned = new List<string>();
        foreach (var path in paths ?? [])
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                continue;
            }

            var trimmed = path.Trim();
            if (!trimmed.StartsWith('/') || trimmed.Any(c => char.IsControl(c) || char.IsWhiteSpace(c)) || trimmed.Contains('#'))
            {
                throw new DomainException(
                    $"'{path}' is not a robots.txt path: start at the root with '/', one line, no spaces or '#', e.g. '/api/oss/*/artifacts/'.");
            }

            if (trimmed.TrimEnd('*', '$') == "/")
            {
                throw new DomainException(
                    $"'{path}' would ask robots to skip the whole site, which takes it out of every search index; unpublish instead.");
            }

            if (!cleaned.Contains(trimmed, StringComparer.Ordinal))
            {
                cleaned.Add(trimmed);
            }
        }

        if (cleaned.Count > MaxRobotsDisallowedPaths)
        {
            throw new DomainException($"At most {MaxRobotsDisallowedPaths} robots.txt paths are allowed.");
        }

        if (RobotsDisallowedPaths.SequenceEqual(cleaned, StringComparer.Ordinal))
        {
            return;
        }

        Raise(new SiteRobotsDisallowedPathsChanged(cleaned));
    }

    private static bool IsPathPrefixShaped(string path)
    {
        // One trailing wildcard, on the last segment only. Anything richer would be a glob
        // language, and the publisher matches these against every page on every pass.
        if (path.EndsWith('*'))
        {
            path = path[..^1];
        }

        if (path.Contains('*', StringComparison.Ordinal))
        {
            return false;
        }

        foreach (var segment in path.Split('/'))
        {
            // Dots are allowed inside a segment because real syndicated paths carry them
            // (rubric-2026.08.19), but a segment made only of punctuation is not a path
            // segment — ".." above all, which is traversal-shaped and matches nothing.
            if (!segment.Any(char.IsAsciiLetterOrDigit)
                || !segment.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '.'))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Set (or clear, with null) the footer's fine-print copy line.</summary>
    public void SetCopyLine(CopyLine? copyLine)
    {
        if (copyLine is not null && copyLine.Text.IsEmpty)
        {
            throw new DomainException("The copy line cannot be empty (pass null to clear it).");
        }

        if (Equals(CopyLine, copyLine))
        {
            return;
        }

        Raise(new SiteCopyLineChanged(copyLine));
    }

    /// <summary>Set (or clear, with null) the footer attribution shown as "by &lt;name&gt;".</summary>
    /// <remarks>Null restores the publisher's default line. A Byline whose name is empty renders NO
    /// attribution at all — the two are different answers and the caller has to be able to say which.</remarks>
    public void SetByline(Byline? byline)
    {
        if (Equals(Byline, byline))
        {
            return;
        }

        Raise(new SiteBylineChanged(byline));
    }

    /// <summary>
    /// Replace the site's ordered deploy targets. Names identify an environment in the UI
    /// and in promotion ("promote Test → Staging"), so they must be present and unique;
    /// the path is where static output is written. Whether the path is a <em>safe</em>
    /// place to write (sandbox root, traversal) is a filesystem-policy question the deploy
    /// infrastructure answers — the aggregate only guarantees the config is well-formed.
    /// The optional site address (<see cref="DeployEnvironment.BaseUrl"/>) must be an
    /// absolute http(s) URL when given — see <see cref="ValidBaseUrl"/>.
    /// </summary>
    public void SetEnvironments(IReadOnlyList<DeployEnvironment> environments)
    {
        if (environments.Count > MaxEnvironments)
        {
            throw new DomainException($"A site can have at most {MaxEnvironments} deploy environments.");
        }

        var normalized = new List<DeployEnvironment>(environments.Count);
        foreach (var environment in environments)
        {
            var name = environment.Name?.Trim() ?? string.Empty;
            if (name.Length == 0)
            {
                throw new DomainException("A deploy environment must have a name.");
            }

            if (name.Length > MaxEnvironmentNameLength)
            {
                throw new DomainException(
                    $"A deploy environment name must be {MaxEnvironmentNameLength} characters or fewer.");
            }

            var path = environment.Path?.Trim() ?? string.Empty;
            if (path.Length == 0)
            {
                throw new DomainException($"The '{name}' environment must have a publish folder.");
            }

            normalized.Add(new DeployEnvironment(name, path, ValidBaseUrl(name, environment.BaseUrl)));
        }

        if (normalized.Select(e => e.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != normalized.Count)
        {
            throw new DomainException("Deploy environment names must be unique (case-insensitive).");
        }

        if (_environments.SequenceEqual(normalized))
        {
            return;
        }

        Raise(new SiteEnvironmentsChanged(normalized));
    }

    /// <summary>
    /// The environment's optional public origin, normalized. Blank means "not set" (the
    /// publish stays root-relative). When present it is prepended verbatim to every
    /// canonical/hreflang/sitemap URL the publish renders, so it must be an absolute
    /// http(s) URL; trailing slashes are trimmed so origin + rooted path never doubles
    /// the slash. Whether the origin actually serves the folder is the operator's
    /// concern — like folder collisions, the aggregate only guarantees well-formedness.
    /// </summary>
    private static string? ValidBaseUrl(string environmentName, string? baseUrl)
    {
        var trimmed = baseUrl?.Trim() ?? string.Empty;
        if (trimmed.Length == 0)
        {
            return null;
        }

        trimmed = trimmed.TrimEnd('/');
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new DomainException(
                $"The '{environmentName}' environment's site address must be an absolute http(s) URL, " +
                "like https://example.com.");
        }

        return trimmed;
    }

    /// <summary>
    /// Record that the signed-in user takes ownership of this site. Ownership itself is
    /// envelope metadata (the claim event's actor becomes the owner — see SiteOverview),
    /// so the aggregate carries no owner state and the event no payload. Whether a claim
    /// is allowed (the site is unclaimed) is the read model's question, guarded at the UI.
    /// </summary>
    public void ClaimOwnership() => Raise(new SiteOwnershipClaimed());

    public void Archive()
    {
        if (!IsArchived)
        {
            Raise(new SiteArchived());
        }
    }

    public void Restore()
    {
        if (IsArchived)
        {
            Raise(new SiteRestored());
        }
    }

    /// <summary>Puts the site's posts in an order (the whole order, each post once). That each is a post of this site
    /// is the slice's check: the aggregate does not see posts.</summary>
    public void SetPostOrder(IReadOnlyList<PostId> posts)
    {
        if (posts.Distinct().Count() != posts.Count)
        {
            throw new DomainException("A post is in the order more than once.");
        }

        if (!posts.SequenceEqual(PostOrder))
        {
            Raise(new SitePostOrderChanged([.. posts]));
        }
    }

    /// <summary>The site half of every publish: pages, posts and their schedules all pass through it.</summary>
    public void EnsureMayPublish()
    {
        if (IsArchived)
        {
            throw new DomainException($"'{Name}' is archived: restore it in its settings before anything of it is published.");
        }
    }

    /// <summary>
    /// Grant another person edit access by the email they sign in with. The aggregate
    /// validates shape only — whether the address belongs to a real, reachable person is
    /// the operator's concern (access simply never matches a mistyped email).
    /// </summary>
    public void AddCollaborator(string email)
    {
        var address = ValidCollaboratorEmail(email);
        if (_collaborators.Contains(address, StringComparer.OrdinalIgnoreCase))
        {
            throw new DomainException($"'{address}' is already a collaborator on this site.");
        }

        if (_collaborators.Count >= MaxCollaborators)
        {
            throw new DomainException($"A site can have at most {MaxCollaborators} collaborators.");
        }

        Raise(new SiteCollaboratorAdded(address));
    }

    /// <summary>
    /// Names the ONE person who reviews posts before they go public, replacing every reviewer the
    /// site had, or clears the role when the email is blank. Validates shape only, like
    /// <see cref="AddCollaborator"/> — and note that naming a reviewer does NOT grant them access:
    /// they need to be a collaborator too, which is a separate, visible decision rather than a side
    /// effect of filling in a field. A second reviewer is added with <see cref="AddReviewer"/>.
    /// </summary>
    public void SetReviewer(string? name, string? email)
    {
        var address = string.IsNullOrWhiteSpace(email) ? null : ValidCollaboratorEmail(email);
        var person = string.IsNullOrWhiteSpace(name) ? null : name.Trim();
        if (address is null)
        {
            person = null;   // a name with nobody to mail is not a reviewer
        }

        var unchanged = address is null
            ? _reviewers.Count == 0
            : _reviewers is [var only]
              && string.Equals(only.Email, address, StringComparison.OrdinalIgnoreCase)
              && only.Name == person;
        if (unchanged)
        {
            return;
        }

        Raise(new SiteReviewerSet(person, address));
    }

    /// <summary>
    /// Names a further reviewer, beside the ones the site already has: each of them is mailed when a post
    /// is submitted, and any one of them may approve it. The name is what an article they sign prints.
    /// Shape-only validation and no access granted, exactly as <see cref="SetReviewer"/>.
    /// </summary>
    public void AddReviewer(string? name, string email)
    {
        var address = ValidCollaboratorEmail(email);
        var person = string.IsNullOrWhiteSpace(name) ? null : name.Trim();
        if (IsReviewer(address))
        {
            throw new DomainException($"'{address}' already reviews posts on this site.");
        }

        if (_reviewers.Count >= MaxCollaborators)
        {
            throw new DomainException($"A site can have at most {MaxCollaborators} reviewers.");
        }

        Raise(new SiteReviewerAdded(person, address));
    }

    /// <summary>Takes one reviewer off the site. Removing the last one makes posts publish without review again.</summary>
    public void RemoveReviewer(string email)
    {
        var address = ValidCollaboratorEmail(email);
        if (!IsReviewer(address))
        {
            throw new DomainException($"'{address}' is not a reviewer on this site.");
        }

        Raise(new SiteReviewerRemoved(address));
    }

    public void RemoveCollaborator(string email)
    {
        var address = ValidCollaboratorEmail(email);
        if (!_collaborators.Contains(address, StringComparer.OrdinalIgnoreCase))
        {
            throw new DomainException($"'{address}' is not a collaborator on this site.");
        }

        Raise(new SiteCollaboratorRemoved(address));
    }

    private static string ValidCollaboratorEmail(string email)
    {
        var trimmed = email?.Trim() ?? string.Empty;
        if (trimmed.Length == 0)
        {
            throw new DomainException("The collaborator email cannot be empty.");
        }

        if (trimmed.Length > MaxCollaboratorEmailLength)
        {
            throw new DomainException(
                $"A collaborator email must be {MaxCollaboratorEmailLength} characters or fewer.");
        }

        // Deliberately loose: one '@' with something on both sides, no whitespace. The
        // check exists to catch obvious typos, not to adjudicate RFC 5322 — the IdP is
        // the authority on what a valid login email is.
        var at = trimmed.IndexOf('@');
        if (at <= 0 || at == trimmed.Length - 1 || trimmed.IndexOf('@', at + 1) >= 0 ||
            trimmed.Any(char.IsWhiteSpace))
        {
            throw new DomainException($"'{trimmed}' does not look like an email address.");
        }

        return trimmed;
    }

    protected override void When(object @event)
    {
        switch (@event)
        {
            case SiteCreated e:
                Id = e.SiteId;
                Name = e.Name;
                Kind = e.Kind;
                DefaultLocale = e.DefaultLocale;
                _locales.Add(e.DefaultLocale);
                Theme = Theme.Default;
                break;
            case SiteRenamed e:
                Name = e.Name;
                break;
            case SiteLocaleAdded e:
                _locales.Add(e.Locale);
                break;
            case SiteLocaleRemoved e:
                _locales.Remove(e.Locale);
                break;
            case SiteDefaultLocaleChanged e:
                DefaultLocale = e.Locale;
                break;
            case SiteThemeTokenChanged e:
                Theme = Theme with { Tokens = Theme.Tokens.With(e.Token, new ThemeToken(e.Light, e.Dark)) };
                break;
            case SiteTypographyChanged e:
                Theme = Theme with { Typography = e.Typography };
                break;
            case SiteNavigationChanged e:
                _navigation = [.. e.Items];
                break;
            case SiteFooterChanged e:
                _footerGroups = [.. e.Groups];
                break;
            case SiteHeaderActionsChanged e:
                HeaderCta = e.Cta;
                HeaderQuiet = e.Quiet;
                break;
            case SiteCopyLineChanged e:
                CopyLine = e.CopyLine;
                break;
            case SiteBylineChanged e:
                Byline = e.Byline;
                break;
            case SiteHomePageChanged e:
                HomePageId = e.HomePageId;
                break;

            case SiteFaviconChanged e:
                FaviconAssetId = e.FaviconAssetId;
                break;
            case SiteHeaderLogoChanged e:
                HeaderLogoAssetId = e.HeaderLogoAssetId;
                break;
            case SiteSocialImageChanged e:
                SocialImageAssetId = e.SocialImageAssetId;
                break;
            case SiteLlmsPreambleChanged e:
                LlmsPreamble = e.Preamble;
                break;
            case SiteLlmsExcludedPathsChanged e:
                LlmsExcludedPaths = [.. e.Paths];
                break;
            case SiteRobotsDisallowedPathsChanged e:
                RobotsDisallowedPaths = [.. e.Paths];
                break;
            case SiteLinkedInSendersChanged e:
                LinkedInSenders = [.. e.Senders];
                break;
            case SiteRedirectsChanged e:
                Redirects = [.. e.Redirects];
                break;
            case SiteEnvironmentsChanged e:
                _environments = [.. e.Environments];
                break;
            case SiteOwnershipClaimed:
                break; // ownership lives in the envelope actor; no aggregate state changes
            case SiteArchived:
                IsArchived = true;
                break;
            case SiteRestored:
                IsArchived = false;
                break;
            case SitePostOrderChanged e:
                PostOrder = [.. e.Posts];
                break;
            case SiteReviewerSet e:
                // One person, replacing every reviewer before them; a blank email clears them all.
                _reviewers.Clear();
                if (e.Email is { Length: > 0 } email)
                {
                    _reviewers.Add(new SiteReviewer(e.Name, email));
                }

                break;
            case SiteReviewerAdded e:
                _reviewers.Add(new SiteReviewer(e.Name, e.Email));
                break;
            case SiteReviewerRemoved e:
                _reviewers.RemoveAll(r => string.Equals(r.Email, e.Email, StringComparison.OrdinalIgnoreCase));
                break;
            case SiteCollaboratorAdded e:
                _collaborators.Add(e.Email);
                break;
            case SiteCollaboratorRemoved e:
                _collaborators.RemoveAll(c => string.Equals(c, e.Email, StringComparison.OrdinalIgnoreCase));
                break;
            default:
                throw new InvalidOperationException($"Site cannot apply unknown event {@event.GetType().Name}.");
        }
    }

    private static string ValidName(string name)
    {
        var trimmed = name?.Trim() ?? string.Empty;
        if (trimmed.Length == 0)
        {
            throw new DomainException("The site name cannot be empty.");
        }

        if (trimmed.Length > MaxNameLength)
        {
            throw new DomainException($"The site name must be {MaxNameLength} characters or fewer.");
        }

        return trimmed;
    }
}
