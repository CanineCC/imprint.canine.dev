namespace Imprint.Publishing;

/// <summary>
/// The named server-side templates a widget may select with
/// <c>WidgetDescriptor.PrerenderTemplate</c>. One lookup, so an unknown name fails by rendering
/// nothing rather than by rendering something unexpected.
/// </summary>
public static class PrerenderTemplates
{
    /// <summary>
    /// The markup for <paramref name="name"/> over <paramref name="body"/>, or null when the name is
    /// unknown or the payload did not render — both of which leave the widget's fallback in place
    /// rather than publishing an empty section.
    /// </summary>
    /// <param name="name">The template the widget's descriptor selected.</param>
    /// <param name="body">What the fetch returned.</param>
    /// <param name="url">
    /// The URL the body was fetched FROM. ★ This is how a template resolves the relative links its
    /// payload carries — a report path is `/api/oss/…`, and the origin that serves it is the origin
    /// that served the payload, by construction. It is not passed as a widget prop because the bake is
    /// keyed by (url, template) and cannot see props: a prop that changed the output would produce one
    /// fragment shared by instances that disagreed about it.
    /// </param>
    /// <param name="language">
    /// The language to write the template's own words in (<c>da</c>), for a template that
    /// <see cref="Speaks"/> it; null for the site's default language.
    /// </param>
    public static string? Render(string? name, string? body, string? url = null, string? context = null, string? language = null) => name switch
    {
        PricingTemplate.Name => PricingTemplate.Render(body),
        PricingTemplate.OnPremName => PricingTemplate.RenderOnPrem(body),
        ProductPricingTemplate.AssertName => ProductPricingTemplate.RenderAssert(body),
        ProductPricingTemplate.AssureName => ProductPricingTemplate.RenderAssure(body, language),
        ProductPricingTemplate.CcaName => ProductPricingTemplate.RenderCca(body),
        ProductPricingTemplate.AssayName => ProductPricingTemplate.RenderAssay(body),
        // ★ The whole url: its query says which plan and which extension this card is about.
        ProductPricingTemplate.ExtensionName => ProductPricingTemplate.RenderExtension(body, url),
        ProductPricingTemplate.OwnNetworkName => ProductPricingTemplate.RenderOwnNetwork(body, url),
        PricingTemplate.PlansName => PricingTemplate.RenderPlans(body),
        ScoreCardTemplate.Name => ScoreCardTemplate.Render(body, OriginOf(url)),
        ScoreCardTemplate.FullName => ScoreCardTemplate.RenderFull(body, OriginOf(url)),
        ScoreCardTemplate.OneName => ScoreCardTemplate.RenderOne(body, OriginOf(url)),
        FindingsTemplate.Name => FindingsTemplate.Render(body, OriginOf(url)),
        CompositionTemplate.Name => CompositionTemplate.Render(body, OriginOf(url)),
        BandScaleTemplate.Name => BandScaleTemplate.Render(body, OriginOf(url)),
        // ★ The whole url: this feed can be asked for ONE repository by `?repo=`, and the card
        //   must refuse to draw a different one if a deployment ignores that parameter.
        SurveyDetailTemplate.Name => SurveyDetailTemplate.Render(body, OriginOf(url), url, context),
        SurveyDetailTemplate.StripName => SurveyDetailTemplate.RenderStrip(body, OriginOf(url), context),
        // ★ The WHOLE url, not just its origin: this payload does not name the repository it
        //   describes, and the url does — `/api/public/oss/{owner}/{name}/evidence`.
        SurveyCardTemplate.Name => SurveyCardTemplate.Render(body, OriginOf(url), url, context),
        ExamPoolTemplate.Name => ExamPoolTemplate.Render(body, OriginOf(url)),
        LanguageSupportTemplate.Name => LanguageSupportTemplate.Render(body),
        ArchitectureSvgTemplate.Name => ArchitectureSvgTemplate.Render(body),
        _ => null,
    };

    /// <summary>
    /// Whether template <paramref name="name"/> has its own words in <paramref name="language"/>. The
    /// publisher bakes a second rendering for each such language the site has; every other template
    /// renders once, in the default language, and every locale shows that.
    /// </summary>
    public static bool Speaks(string? name, string language) =>
        name == ProductPricingTemplate.AssureName && ProductPricingTemplate.AssureLanguages.Contains(language);

    /// <summary>
    /// The markup for a widget rendered from its OWN props. Same shape of answer as
    /// <see cref="Render"/> — an unknown name renders nothing rather than something unexpected — and
    /// a separate lookup because these templates take no fetched body at all.
    /// </summary>
    public static string? RenderFromProps(string? name, Func<string, string?> props, string? site = null) => name switch
    {
        LinkCardsTemplate.Name => LinkCardsTemplate.Render(props, site),
        FlowTemplate.Name => FlowTemplate.Render(props),
        ResourceCenterTemplates.Hub or ResourceCenterTemplates.ArticleHead
            or ResourceCenterTemplates.Context or ResourceCenterTemplates.Toc => ResourceCenterTemplates.Render(name, props),
        FigureTemplates.Scale or FigureTemplates.Facts or FigureTemplates.Bars or FigureTemplates.Checks
            or FigureTemplates.Areas or FigureTemplates.History or FigureTemplates.Place
            or FigureTemplates.Scores => FigureTemplates.Render(name, props),
        IslandTextTemplates.Overview or IslandTextTemplates.FigureBand or IslandTextTemplates.ShareBars
            or IslandTextTemplates.CutBoard or IslandTextTemplates.KindPanels or IslandTextTemplates.Trend
            or IslandTextTemplates.SurveyList or IslandTextTemplates.LanguageBoard => IslandTextTemplates.Render(name, props),
        _ => null,
    };

    /// <summary>Scheme and host of the fetch URL, or null when there isn't one to trust.</summary>
    private static string? OriginOf(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps
            ? uri.GetLeftPart(UriPartial.Authority)
            : null;
}
