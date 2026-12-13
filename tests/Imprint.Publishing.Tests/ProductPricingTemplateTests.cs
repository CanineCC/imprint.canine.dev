namespace Imprint.Publishing.Tests;

/// <summary>
/// The product pricing templates (Assert, Assure, CCA) render the product's own prices from its <c>/api/public/pricing/{product}</c>
/// payload, print each price exactly as the product formatted it, and render nothing when nothing is on sale, so a page never reads as
/// free. The payloads are the shapes the product serves (Kennel's <c>PublicProductPricingEndpoint</c>).
/// </summary>
public sealed class ProductPricingTemplateTests
{
    private const string AssertJson = """
        {"product":"assert","currency":"EUR","vatIncluded":false,"plans":[
          {"key":"assert-standard","name":"Standard","tagline":"For the team doing the work.","priceEur":200,"price":"€200",
           "unit":"month","priceText":"€200 a month","teams":1,"maxPeoplePerTeam":20,"features":["Core survey","Agent-fix loop"]},
          {"key":"assert-pro","name":"Pro","tagline":"For a team that answers to someone outside it.","priceEur":400,"price":"€400",
           "unit":"team","priceText":"€400 per team a month","teams":null,"maxPeoplePerTeam":20,"features":["Core survey","Compliance"]}]}
        """;

    /// <summary>A payload from before priceText: the unit falls back to the team, never to a developer.</summary>
    private const string AssertJsonWithoutPriceText = """
        {"product":"assert","plans":[{"key":"assert-pro","name":"Pro","price":"€400"}]}
        """;

    private const string AssureJson = """
        {"product":"assure","currency":"EUR","vatIncluded":true,"onSale":true,"pricePerRepositoryEur":10,"price":"€10","repositoryLineCap":500000}
        """;

    private const string CcaJson = """
        {"product":"cca","currency":"EUR","vatIncluded":false,"freeGrantLines":50000,"pricePerMillionEur":50,"pricePerMillion":"€50",
         "minimumPurchaseLines":1000000,"creditValidityMonths":12,"tiers":[
          {"key":"cca-5m","name":"CCA 5M","monthlyPriceEur":100,"price":"€100","linesPerMonth":5000000,"requestsPerMinute":60},
          {"key":"cca-25m","name":"CCA 25M","monthlyPriceEur":500,"price":"€500","linesPerMonth":25000000,"requestsPerMinute":120}]}
        """;

    private const string AssayJson = """
        {"product":"assay","currency":"EUR","vatIncluded":false,"flatFeeEur":1000,"flatFee":"€1,000","rateOfRebuildCost":0.0025,
         "ratePercent":"0.25 %","perReportDivisor":3}
        """;

    [Fact]
    public void Assay_renders_the_yearly_fee_per_repository_and_the_single_report_share()
    {
        var html = ProductPricingTemplate.RenderAssay(AssayJson);
        Assert.NotNull(html);
        Assert.Contains("€1,000", html);
        Assert.Contains("0.25 %", html);
        Assert.Contains("a third of the yearly fee", html);
        Assert.Contains("As many reports on that repository as you like that year", html);
        Assert.Null(ProductPricingTemplate.RenderAssay("""{"flatFee":null}"""));
        Assert.NotNull(PrerenderTemplates.Render("assay-pricing", AssayJson));
    }

    [Fact]
    public void Assert_renders_each_plan_in_the_unit_its_price_text_states_with_its_tagline_and_never_the_catalogue_s_module_names()
    {
        // Assert is priced per team (owner, 3 December 2026): the unit comes from the product's own priceText,
        // so the page can never again say "per developer" while the product bills per team.
        var html = ProductPricingTemplate.RenderAssert(AssertJson);
        Assert.NotNull(html);
        Assert.Contains("<h3>Standard</h3>", html);
        Assert.Contains("€200<span class=\"ip-price-unit\">a month</span>", html);
        Assert.Contains("€400<span class=\"ip-price-unit\">per team a month</span>", html);
        Assert.DoesNotContain("developer", html);
        Assert.Contains("€400<span class=\"ip-price-unit\">per team a month</span>", ProductPricingTemplate.RenderAssert(AssertJsonWithoutPriceText));
        Assert.DoesNotContain("lines", html);   // only CCA is priced in lines, even when an older payload carries the figure
        // The payload's features are the catalogue's module names ("Core survey", "VIP queue"); the page states what each plan
        // includes in its own table, so the widget prints none (owner, 13 November 2026: one list, in the customer's words).
        Assert.DoesNotContain("Agent-fix loop", html);
        Assert.DoesNotContain("<li>", html);
    }

    [Fact]
    public void Assure_renders_its_one_price_with_vat_and_never_a_line_figure()
    {
        var html = ProductPricingTemplate.RenderAssure(AssureJson);
        Assert.NotNull(html);
        Assert.Contains("€10<span class=\"ip-price-unit\">a month for each repository we scan, VAT included</span>", html);
        Assert.DoesNotContain("lines", html);
    }

    [Fact]
    public void Assure_in_danish_keeps_the_products_price_and_says_the_rest_in_danish()
    {
        var html = ProductPricingTemplate.RenderAssure(AssureJson, "da");
        Assert.NotNull(html);
        Assert.Contains("€10<span class=\"ip-price-unit\">om måneden for hvert projekt, vi scanner, inkl. moms</span>", html);
        Assert.DoesNotContain("linjer", html);
        Assert.True(PrerenderTemplates.Speaks(ProductPricingTemplate.AssureName, "da"));
        Assert.False(PrerenderTemplates.Speaks(ProductPricingTemplate.AssertName, "da"));
    }

    [Fact]
    public void Cca_renders_the_free_lines_pay_as_you_go_and_every_tier()
    {
        var html = ProductPricingTemplate.RenderCca(CcaJson);
        Assert.NotNull(html);
        Assert.Contains("The first 50,000 lines, once per account", html);
        Assert.Contains("€50 per 1M lines", html);
        Assert.Contains("Credit is valid for 12 months.", html);
        Assert.Contains("<th scope=\"row\">CCA 5M</th><td>€100 a month</td><td>5,000,000 a month</td>", html);
        Assert.Contains("CCA 25M", html);
    }

    [Fact]
    public void Nothing_on_sale_renders_nothing_so_the_placeholder_stays()
    {
        Assert.Null(ProductPricingTemplate.RenderAssert("""{"plans":[]}"""));
        Assert.Null(ProductPricingTemplate.RenderAssure("""{"onSale":false,"price":null}"""));
        Assert.Null(ProductPricingTemplate.RenderCca("""{"freeGrantLines":50000,"pricePerMillion":null,"tiers":[]}"""));
        Assert.Null(ProductPricingTemplate.RenderCca("not json"));
        Assert.Null(ProductPricingTemplate.RenderAssure(""));
    }

    [Fact]
    public void A_price_is_printed_as_the_product_wrote_it_and_escaped()
    {
        var html = ProductPricingTemplate.RenderAssure("""{"onSale":true,"price":"€9.99 <b>","vatIncluded":true}""");
        Assert.NotNull(html);
        Assert.Contains("€9.99 &lt;b&gt;", html);
    }

    [Fact]
    public void The_three_templates_are_reachable_by_the_names_their_widgets_select()
    {
        Assert.NotNull(PrerenderTemplates.Render("assert-pricing", AssertJson));
        Assert.NotNull(PrerenderTemplates.Render("assure-pricing", AssureJson));
        Assert.NotNull(PrerenderTemplates.Render("cca-pricing", CcaJson));
    }
}
