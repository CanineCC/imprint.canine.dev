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
          {"key":"assert-standard","name":"Standard","tagline":"For the team doing the work.","priceEur":20,"price":"€20","unit":"month","teams":1,
           "linesPerAuthorPerMonth":1000000,"features":["Core survey","Agent-fix loop"],
           "extensions":[{"slug":"sample","name":"Sample Pro","priceEur":30,"price":"€30"}]},
          {"key":"assert-pro","name":"Pro","tagline":"For a team that answers to someone outside it.","priceEur":40,"price":"€40","unit":"team",
           "features":["Core survey","Compliance"],"extensions":[{"slug":"sample","name":"Sample Pro","priceEur":60,"price":"€60"}]}]}
        """;

    private const string AssureJson = """
        {"product":"assure","currency":"EUR","vatIncluded":true,"onSale":true,"pricePerRepositoryEur":10,"price":"€10","repositoryLineCap":500000,
         "extensions":[{"slug":"sample","name":"Sample Vibe","priceEur":15,"price":"€15"}]}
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
    public void Assert_renders_each_plan_in_its_own_unit_with_its_tagline_and_never_the_catalogue_s_module_names()
    {
        var html = ProductPricingTemplate.RenderAssert(AssertJson);
        Assert.NotNull(html);
        Assert.Contains("<h3>Standard</h3>", html);
        Assert.Contains("€20<span class=\"ip-price-unit\">a month for one team</span>", html);
        Assert.Contains("€40<span class=\"ip-price-unit\">per team a month</span>", html);
        Assert.DoesNotContain("lines", html);   // only CCA is priced in lines, even when an older payload carries the figure
        // The payload's features are the catalogue's module names ("Core survey", "VIP queue"); the page states what each plan
        // includes in its own table, so the widget prints none (owner, 13 November 2026: one list, in the customer's words).
        Assert.DoesNotContain("Agent-fix loop", html);
        Assert.DoesNotContain("<li>", html);
    }

    private const string OwnNetworkJson = """
        {"onPrem":[
          {"key":"CCA-ASSERT","name":"Assert Pro","purchasePriceEur":4800.0,"updateMonths":12,"renewalPriceEur":2400.0,"perTeam":true,"peoplePerTeam":20},
          {"key":"CCA","name":"CCA","purchasePriceEur":30000.0,"updateMonths":12,"renewalPriceEur":15000.5,"perTeam":false}]}
        """;

    [Theory]
    [InlineData("CCA-ASSERT", "€4,800", "per team for the first year, then €2,400 a year if you renew")]
    [InlineData("CCA", "€30,000", "for the first year, then €15,000.50 a year if you renew")]
    public void A_package_s_price_in_one_s_own_network_is_its_first_year_and_its_renewal(string package, string price, string unit) =>
        Assert.Equal($"<p class=\"ip-price\">{price}<span class=\"ip-price-unit\">{unit}</span></p>",
            PrerenderTemplates.Render("own-network-price", OwnNetworkJson, "https://app.example/api/public/pricing?package=" + package));

    [Theory]
    [InlineData("?package=GONE")]
    [InlineData("?package=")]
    [InlineData("")]
    public void A_package_that_is_not_offered_renders_nothing_so_the_placeholder_stays(string query)
    {
        Assert.Null(ProductPricingTemplate.RenderOwnNetwork(OwnNetworkJson, "https://app.example/api/public/pricing" + query));
        Assert.Null(ProductPricingTemplate.RenderOwnNetwork("""{"onPrem":[{"key":"CCA","purchasePriceEur":0}]}""", "https://app.example/api/public/pricing?package=CCA"));
    }

    [Theory]
    [InlineData("assert?plan=assert-pro&extension=sample", "€60", "per team a month, excluding VAT")]
    [InlineData("assert?plan=assert-standard&extension=sample", "€30", "a month for one team, excluding VAT")]
    [InlineData("assure?extension=sample", "€15", "per repository a month, VAT included")]
    public void An_extension_s_price_is_the_one_the_product_works_out(string path, string price, string unit)
    {
        var url = "https://app.example/api/public/pricing/" + path;
        Assert.Equal($"<p class=\"ip-price\">{price}<span class=\"ip-price-unit\">{unit}</span></p>",
            PrerenderTemplates.Render("extension-price", path.StartsWith("assert", StringComparison.Ordinal) ? AssertJson : AssureJson, url));
    }

    [Theory]
    [InlineData("?plan=assert-pro&extension=other")]
    [InlineData("?plan=gone&extension=sample")]
    [InlineData("?plan=assert-pro")]
    [InlineData("?extension=sample")]   // Assert has plans: with none named there is no one price
    [InlineData("")]
    public void An_extension_price_that_cannot_be_named_renders_nothing_so_the_placeholder_stays(string query) =>
        Assert.Null(ProductPricingTemplate.RenderExtension(AssertJson, "https://app.example/api/public/pricing/assert" + query));

    [Fact]
    public void An_extension_price_is_nothing_while_the_product_does_not_serve_one()
    {
        const string url = "https://app.example/api/public/pricing/assure?extension=sample";
        Assert.Null(ProductPricingTemplate.RenderExtension("""{"price":"€10","vatIncluded":true}""", url));
        Assert.Null(ProductPricingTemplate.RenderExtension("""{"vatIncluded":true,"extensions":[]}""", url));
        Assert.Null(ProductPricingTemplate.RenderExtension("not json", url));
        Assert.Null(ProductPricingTemplate.RenderExtension(AssureJson, null));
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
