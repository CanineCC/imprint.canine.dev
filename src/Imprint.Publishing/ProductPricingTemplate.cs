using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;

namespace Imprint.Publishing;

/// <summary>
/// Renders one product's prices — Assert, Assure or CCA, fetched as JSON from the product's
/// <c>/api/public/pricing/{product}</c> — into imprint's own markup, as <see cref="PricingTemplate"/> does for Watchdog.
/// </summary>
/// <remarks>
/// <para>★ WHY. The three product sites had their prices typed into the page, so a price changed in the
/// product's console changed none of them, and nothing said so. Here the product supplies the numbers,
/// the bake's hash is a page dependency, and the product's "look again" after a price edit re-renders
/// exactly the pages whose prices moved.</para>
/// <para>A price is printed exactly as the product formatted it (its <c>price</c> text): formatting a
/// currency twice is how two pages come to disagree about what something costs. A payload with nothing
/// on sale renders nothing, so the widget's placeholder stays rather than a page reading as free.</para>
/// <para>★ ONLY CCA IS IN LINES (owner, 2026-11-01). Assert is priced per team, Assure per repository, Assay per repository's report or
/// year, so their prices never print a line figure, even when an older payload carries one.</para>
/// </remarks>
public static class ProductPricingTemplate
{
    /// <summary>Assert: the plans, priced per team a month, or a month for the plan that is one team.</summary>
    public const string AssertName = "assert-pricing";

    /// <summary>Assure: one price per repository a month.</summary>
    public const string AssureName = "assure-pricing";

    /// <summary>CCA: the free lines, pay as you go, and the monthly tiers.</summary>
    public const string CcaName = "cca-pricing";

    /// <summary>Assay: a yearly fee per repository from its rebuild cost, or a single report at a share of it.</summary>
    public const string AssayName = "assay-pricing";

    /// <summary>A base product's price with one extension on it (ID0 on Assert or Assure), as one line for a card.</summary>
    public const string ExtensionName = "extension-price";

    /// <summary>
    /// What a base product costs with one extension on it, or null when the payload has no such price. The base product serves it (its
    /// catalogue price plus the extension's uplift, as billing works it out), so nothing is typed or added up here.
    /// </summary>
    /// <param name="json">The base product's <c>/api/public/pricing/{product}</c>.</param>
    /// <param name="url">Where it was fetched: its query names the extension and, for a product with plans, the plan
    /// (<c>?plan=assert-pro&amp;extension=ascertain</c>). It is in the url because a bake is keyed by the url and cannot see props.</param>
    public static string? RenderExtension(string? json, string? url)
    {
        if (Parse(json) is not { } root || !Uri.TryCreate(url, UriKind.Absolute, out var from) || Query(from, "extension") is not { } extension)
        {
            return null;
        }

        var priced = root;
        var unit = "per repository a month";
        if (Query(from, "plan") is { } plan)
        {
            if (Named(root, "plans", "key", plan) is not { } sold)
            {
                return null;
            }

            priced = sold;
            unit = Unit(sold);
        }

        if (Named(priced, "extensions", "slug", extension) is not { } one || Str(one, "price") is not { Length: > 0 } price)
        {
            return null;
        }

        var vat = !root.TryGetProperty("vatIncluded", out var v) ? "" : v.ValueKind == JsonValueKind.True ? ", VAT included" : ", excluding VAT";
        return $"<p class=\"ip-price\">{Esc(price)}<span class=\"ip-price-unit\">{unit}{vat}</span></p>";
    }

    /// <summary>What an Assert plan's price is for: a team, or the plan's one team, a month.</summary>
    private static string Unit(JsonElement plan) =>
        Str(plan, "unit") == "team" ? "per team a month" : Long(plan, "teams") == 1 ? "a month for one team" : "a month";

    /// <summary>What one package costs in the customer's own network, as one line for a card.</summary>
    public const string OwnNetworkName = "own-network-price";

    /// <summary>
    /// One self-hosted package's price, or null when the payload does not offer it: the first year, updates included, and a renewal.
    /// </summary>
    /// <param name="json">The product's <c>/api/public/pricing</c>, whose <c>onPrem</c> rows the console's Enterprise page sets.</param>
    /// <param name="url">Where it was fetched: its query names the package (<c>?package=CCA-ASSERT</c>), as <see cref="RenderExtension"/>.</param>
    public static string? RenderOwnNetwork(string? json, string? url)
    {
        if (Parse(json) is not { } root || !Uri.TryCreate(url, UriKind.Absolute, out var from) || Query(from, "package") is not { } package
            || Named(root, "onPrem", "key", package) is not { } row || Eur(row, "purchasePriceEur") is not { } first)
        {
            return null;
        }

        var per = row.TryGetProperty("perTeam", out var t) && t.ValueKind == JsonValueKind.True ? "per team " : "";
        var renewal = Eur(row, "renewalPriceEur") is { } half ? $", then {half} a year if you renew" : "";
        return $"<p class=\"ip-price\">{Esc(first)}<span class=\"ip-price-unit\">{per}for the first year{Esc(renewal)}</span></p>";
    }

    /// <summary>A positive amount as every price here is printed: whole euros, or to the cent when it has cents.</summary>
    private static string? Eur(JsonElement row, string name) =>
        row.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDecimal(out var eur) && eur > 0
            ? "€" + eur.ToString(eur == decimal.Truncate(eur) ? "#,##0" : "#,##0.00", CultureInfo.InvariantCulture)
            : null;

    private static JsonElement? Named(JsonElement root, string list, string key, string value) =>
        root.TryGetProperty(list, out var items) && items.ValueKind == JsonValueKind.Array
            ? items.EnumerateArray().Where(x => Str(x, key) == value).Select(static x => (JsonElement?)x).FirstOrDefault()
            : null;

    private static string? Query(Uri url, string name) =>
        url.Query.TrimStart('?').Split('&').Select(static p => p.Split('=', 2)).FirstOrDefault(p => p.Length == 2 && p[0] == name && p[1].Length > 0)
            is { } pair ? Uri.UnescapeDataString(pair[1]) : null;

    /// <summary>Assert's plans as cards, or null when none is on sale.</summary>
    public static string? RenderAssert(string? json)
    {
        if (Parse(json) is not { } root || !root.TryGetProperty("plans", out var plans) || plans.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var cards = plans.EnumerateArray().Where(p => Str(p, "name").Length > 0 && Str(p, "price").Length > 0).ToList();
        if (cards.Count == 0)
        {
            return null;
        }

        var html = new StringBuilder("<div class=\"ip-grid ip-grid-3up\">");
        foreach (var plan in cards)
        {
            html.Append("<div class=\"ip-stack\"><h3>").Append(Esc(Str(plan, "name"))).Append("</h3>");
            html.Append("<p class=\"ip-price\">").Append(Esc(Str(plan, "price")))
                .Append("<span class=\"ip-price-unit\">").Append(Unit(plan)).Append("</span></p>");
            if (Str(plan, "tagline") is { Length: > 0 } tagline)
            {
                html.Append("<div class=\"ip-prose\"><p>").Append(Esc(tagline)).Append("</p></div>");
            }

            // No feature list: the payload's features are the catalogue's module names, and the page says what each plan includes.
            html.Append("</div>");
        }

        html.Append("</div>");
        return html.ToString();
    }

    /// <summary>The languages Assure's price has its own words in, besides English.</summary>
    public static readonly IReadOnlySet<string> AssureLanguages = new HashSet<string>(StringComparer.Ordinal) { "da" };

    /// <summary>Assure's price, or null when it is not on sale. <paramref name="language"/> <c>da</c> writes
    /// the words around the price in Danish; the price itself is printed as the product formatted it.</summary>
    public static string? RenderAssure(string? json, string? language = null)
    {
        if (Parse(json) is not { } root || root.TryGetProperty("onSale", out var onSale) && onSale.ValueKind == JsonValueKind.False
            || Str(root, "price") is not { Length: > 0 } price)
        {
            return null;
        }

        var danish = language == "da";
        var vat = root.TryGetProperty("vatIncluded", out var v) && v.ValueKind == JsonValueKind.True;
        // ★ Assure has one price and it is the headline (owner, 2026-11-05): ip-price-hero centres it,
        // gives it room above and draws it large.
        var html = new StringBuilder("<div class=\"ip-stack ip-price-hero\">");
        html.Append("<p class=\"ip-price\">").Append(Esc(price))
            .Append("<span class=\"ip-price-unit\">")
            .Append(danish ? "om måneden for hvert projekt, vi scanner" : "a month for each repository we scan")
            .Append(vat ? danish ? ", inkl. moms" : ", VAT included" : "").Append("</span>");
        html.Append("</p></div>");
        return html.ToString();
    }

    /// <summary>CCA's prices as one table, or null when nothing is on sale: no rate and no tier.</summary>
    public static string? RenderCca(string? json)
    {
        if (Parse(json) is not { } root)
        {
            return null;
        }

        var tiers = root.TryGetProperty("tiers", out var t) && t.ValueKind == JsonValueKind.Array
            ? t.EnumerateArray().Where(x => Str(x, "name").Length > 0 && Str(x, "price").Length > 0).ToList()
            : [];
        var perMillion = Str(root, "pricePerMillion");
        if (tiers.Count == 0 && perMillion.Length == 0)
        {
            return null;
        }

        var html = new StringBuilder("<table class=\"ip-price-table ip-price-table-wide\"><caption class=\"sr-only\">CCA prices</caption>");
        html.Append("<thead><tr><th scope=\"col\">Plan</th><th scope=\"col\">Price</th><th scope=\"col\">Lines scanned</th><th scope=\"col\">Notes</th></tr></thead><tbody>");
        if (Long(root, "freeGrantLines") is { } grant and > 0)
        {
            html.Append("<tr><th scope=\"row\">Free</th><td>€0</td><td>The first ").Append(Esc(Lines(grant)))
                .Append(" lines, once per account</td><td>The full scanner.</td></tr>");
        }

        if (perMillion.Length > 0)
        {
            var validity = Long(root, "creditValidityMonths") is { } months and > 0
                ? $"Credit is valid for {months.ToString(CultureInfo.InvariantCulture)} months."
                : "";
            var minimum = Long(root, "minimumPurchaseLines") is { } min and > 0 ? $" The smallest purchase is {Lines(min)} lines." : "";
            html.Append("<tr><th scope=\"row\">Pay as you go</th><td>").Append(Esc(perMillion)).Append(" per 1M lines</td><td>Prepaid</td><td>")
                .Append(Esc((validity + minimum).Trim())).Append("</td></tr>");
        }

        foreach (var tier in tiers)
        {
            var rate = Long(tier, "requestsPerMinute") is { } r and > 0 ? $"{r.ToString(CultureInfo.InvariantCulture)} API requests a minute. " : "";
            html.Append("<tr><th scope=\"row\">").Append(Esc(Str(tier, "name"))).Append("</th><td>").Append(Esc(Str(tier, "price")))
                .Append(" a month</td><td>").Append(Long(tier, "linesPerMonth") is { } l ? Esc(Lines(l)) + " a month" : "")
                .Append("</td><td>").Append(Esc(rate + "Unused lines lapse at the end of the month.")).Append("</td></tr>");
        }

        html.Append("</tbody></table>");
        return html.ToString();
    }

    /// <summary>Assay's base prices per repository, or null when the payload names no flat fee.</summary>
    public static string? RenderAssay(string? json)
    {
        if (Parse(json) is not { } root || Str(root, "flatFee") is not { Length: > 0 } flat || Str(root, "ratePercent") is not { Length: > 0 } rate)
        {
            return null;
        }

        var share = Long(root, "perReportDivisor") switch
        {
            2 => "half of the yearly fee",
            3 => "a third of the yearly fee",
            4 => "a quarter of the yearly fee",
            { } n and > 1 => $"1/{n.ToString(CultureInfo.InvariantCulture)} of the yearly fee",
            _ => "the yearly fee",
        };
        var html = new StringBuilder("<div class=\"ip-grid ip-grid-3up\">");
        html.Append("<div class=\"ip-stack\"><h3>A year for a repository</h3><p class=\"ip-price\">").Append(Esc(flat))
            .Append("<span class=\"ip-price-unit\">plus ").Append(Esc(rate)).Append(" of the repository's estimated rebuild cost, a year</span>")
            .Append("<span class=\"ip-price-allowance\">As many reports on that repository as you like that year</span></p></div>");
        html.Append("<div class=\"ip-stack\"><h3>One report</h3><p class=\"ip-price\">").Append(Esc(share))
            .Append("<span class=\"ip-price-allowance\">For a single decision report on a repository</span></p></div>");
        html.Append("</div>");
        return html.ToString();
    }

    private static JsonElement? Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            var root = JsonDocument.Parse(json).RootElement.Clone();
            return root.ValueKind == JsonValueKind.Object ? root : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private static long? Long(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n) ? n : null;

    /// <summary>A line count as people read it: <c>1,000,000</c>.</summary>
    private static string Lines(long lines) => lines.ToString("N0", CultureInfo.InvariantCulture);

    private static string Esc(string s) => WebUtility.HtmlEncode(s);
}
