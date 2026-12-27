using System.Net;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Imprint.Rendering;

namespace Imprint.Publishing.Tests;

/// <summary>A figure drawn by a script also stands in the page as text, so a reader without scripts finds the same numbers.</summary>
public sealed class IslandTextTemplatesTests
{
    private static readonly Dictionary<string, Dictionary<string, string>> Shown = new()
    {
        ["text-overview"] = new()
        {
            ["cards"] = """[{"label":"§2 Findings","href":"#findings","figures":[{"value":"72%","text":"have known-vulnerable dependencies"},{"value":"85%","text":"have no disclosure policy"}]}]""",
            ["legend-heading"] = "How sure each figure is:", ["legend"] = """[{"key":"green","text":"Sure: within ±2 points"},{"key":"red","text":"Too few to read"}]""",
        },
        ["text-figure-band"] = new()
        {
            ["kicker"] = "§2 Findings", ["footnote"] = "Each over its own population.",
            ["figures"] = """[{"lead":"72%","label":"carry a known-vulnerable component","support":"13,131 of 18,210 surveys","tip":"Matched from the lockfile.\n\nCounted **once** per survey."}]""",
        },
        ["text-share-bars"] = new()
        {
            ["kicker"] = "§1 Population", ["lede"] = "A survey with no graph is absent.",
            ["rows"] = """[{"label":"Surveys with a graph","parts":[{"weight":75,"count":"18,210","label":"resolved"},{"weight":25,"count":"6,442","label":"unmeasured"}],"note":"18,210 of 24,652"},{"label":"vbnet","unmeasured":"nothing resolvable"}]""",
        },
        ["text-cut-board"] = new()
        {
            ["kicker"] = "§4 By country", ["tip"] = "Read off its own counts.",
            ["board"] = """
                {"labelHeading":"Country","medianHeading":"Median CAI","shareHeading":"Vulnerable","axis":{"lo":30,"hi":70,"reference":53.6,"referenceText":"53.7, the median of all"},
                 "rows":[{"label":"Japan","href":"/state-of-the-corpus/country/japan/","median":56.2,"medianText":"Japan: median CAI 56.2 across 577 codebases","share":0.66,"shareText":"66%","shareTip":"66% of surveys here (297 of 449)"},
                         {"label":"Malta","median":50,"medianText":"Malta: median CAI 50.0 across 9 codebases","unmeasured":"nothing a scanner could resolve"}]}
                """,
        },
        ["text-kind-panels"] = new()
        {
            ["kicker"] = "§5 By kind", ["reference"] = """{"median":53.8,"text":"All 2,723 in this reading: median 53.8"}""",
            ["panels"] = """[{"heading":"Industry","rows":[{"label":"Education","median":52.1,"tip":"Education: median 52.1 across 40 codebases"}],"none":"No carrier yet: Mining."}]""",
            ["bands"] = """{"heading":"Each industry, by band","lede":"How they fall.","rows":[{"label":"Education","parts":[{"band":"Weak","count":4,"text":"40%"},{"band":"Adequate","count":6,"text":"60%"}]}],"after":"Too few: Transport."}""",
        },
        ["text-trend"] = new()
        {
            ["kicker"] = "§6 Series", ["series"] = "[56.04,56.32,53.65]", ["first-date"] = "24 September 2026", ["last-date"] = "27 December 2026",
            ["figures"] = """[{"label":"Median","from":{"value":"56.0"},"to":{"value":"53.7"}}]""",
        },
        ["text-survey-list"] = new()
        {
            ["heading"] = "The codebases",
            ["projects"] = """[{"owner":"pypa","name":"build","score":78.5,"loc":2104,"day":"30 November 2026","href":"/surveys/github/pypa/build/"}]""",
        },
        ["text-language-board"] = new()
        {
            ["heading"] = "By language", ["depth-note"] = "Depth is how many.", ["ungrouped"] = """{"count":45}""",
            ["languages"] = """[{"name":"Python","count":3055,"median":51.4,"low":44.6,"high":58.7,"href":"/surveys/lang/python/"}]""",
        },
    };

    public static TheoryData<string> Names => [.. Shown.Keys];

    private static string? Draw(string name, IReadOnlyDictionary<string, string> props) =>
        PrerenderTemplates.RenderFromProps(name, p => props.TryGetValue(p, out var value) ? value : null);

    private static string Words(string html) => WebUtility.HtmlDecode(Regex.Replace(Regex.Replace(html, "<[^>]+>", " "), @"\s+", " ")).Trim();

    [Theory]
    [MemberData(nameof(Names))]
    public void Every_one_is_whole_markup_without_a_script(string name)
    {
        var html = Draw(name, Shown[name])!;

        XElement.Parse($"<div>{html}</div>");
        Assert.DoesNotContain("<script", html, StringComparison.OrdinalIgnoreCase);
        Assert.Null(Draw(name, new Dictionary<string, string>()));
        Assert.Null(Draw(name, Shown[name].ToDictionary(p => p.Key, _ => "{not json")));
    }

    [Theory]
    [InlineData("text-overview", "§2 Findings : 72% have known-vulnerable dependencies, 85% have no disclosure policy How sure each figure is: Sure: within ±2 points. Too few to read.")]
    [InlineData("text-figure-band", "§2 Findings 72% carry a known-vulnerable component (13,131 of 18,210 surveys) About this number Matched from the lockfile. Counted once per survey. Each over its own population.")]
    [InlineData("text-share-bars", "§1 Population A survey with no graph is absent. Surveys with a graph 18,210 resolved, 6,442 unmeasured · 18,210 of 24,652 vbnet nothing resolvable")]
    [InlineData("text-cut-board", "§4 By country Country Median CAI Vulnerable Japan median CAI 56.2 across 577 codebases 66% of surveys here (297 of 449) Malta median CAI 50.0 across 9 codebases nothing a scanner could resolve Compared with 53.7, the median of all. How to read this Read off its own counts.")]
    [InlineData("text-kind-panels", "§5 By kind Industry Kind What they score Education median 52.1 across 40 codebases No carrier yet: Mining. All 2,723 in this reading: median 53.8 Each industry, by band How they fall. Industry Share in each band Education Weak 40%, Adequate 60% Too few: Transport.")]
    [InlineData("text-trend", "§6 Series 56.0 56.3 53.7 56.0 53.7 24 September 2026 27 December 2026 Median: 56.0 → 53.7")]
    [InlineData("text-survey-list", "The codebases Project Lines of code Measured Score pypa/build 2,104 30 November 2026 78.5")]
    [InlineData("text-language-board", "By language Language Projects Middle half Median Python 3,055 44.6 to 58.7 51.4 45 more have no primary language the scan could name. Depth is how many.")]
    public void It_says_what_the_figure_says(string name, string words) => Assert.Equal(words, Words(Draw(name, Shown[name])!));

    [Fact]
    public void What_was_not_measured_has_no_bar()
    {
        Assert.Single(Regex.Matches(Draw("text-share-bars", Shown["text-share-bars"])!, "ip-fig-rail"));
        Assert.Contains("width:75%", Draw("text-share-bars", Shown["text-share-bars"])!, StringComparison.Ordinal);
        Assert.Single(Regex.Matches(Draw("text-cut-board", Shown["text-cut-board"])!, "ip-fig-rail"));
    }

    [Fact]
    public void A_link_goes_to_a_page_or_a_section_and_never_to_a_script()
    {
        Assert.Contains("<a href=\"#findings\">&#167;2 Findings</a>", Draw("text-overview", Shown["text-overview"])!, StringComparison.Ordinal);
        Assert.Contains("<a href=\"/surveys/github/pypa/build/\">pypa/build</a>", Draw("text-survey-list", Shown["text-survey-list"])!, StringComparison.Ordinal);

        var bad = Draw("text-survey-list", new Dictionary<string, string>
        {
            ["projects"] = """[{"owner":"<img>","name":"x","score":1,"href":"javascript:alert(1)"}]""",
            ["tip"] = "See [this](javascript:alert(1)) and <b>that</b>",
        })!;
        Assert.DoesNotContain("href", bad, StringComparison.Ordinal);
        Assert.DoesNotContain("<img", bad, StringComparison.Ordinal);
        Assert.DoesNotContain("<b>", bad, StringComparison.Ordinal);
    }

    [Fact]
    public void A_long_list_says_how_much_of_it_is_written_out()
    {
        var projects = "[" + string.Join(',', Enumerable.Range(0, 1234).Select(i => $$"""{"owner":"a","name":"p{{i}}","score":50}""")) + "]";

        var html = Draw("text-survey-list", new Dictionary<string, string> { ["projects"] = projects })!;

        Assert.Equal(IslandTextTemplates.MostProjects + 1, Regex.Matches(html, "<tr>").Count);
        Assert.Contains("<div class=\"ip-fig-names\"><table", html, StringComparison.Ordinal);
        Assert.EndsWith("<p>The first 300 of 1,234.</p></div>", html, StringComparison.Ordinal);
    }

    /// <summary>★ The script still draws the figure: the text is in its place until then, and is never styled as something still loading.</summary>
    [Fact]
    public void The_widgets_that_have_it_keep_their_script_and_name_a_template_that_exists()
    {
        var widgets = WidgetManifest.Load(ShippedWidgetsManifestTests.ManifestPath()).Where(w => w.PropFallback is { Length: > 0 }).ToList();

        Assert.Equal(Shown.Keys.Order(), widgets.Select(w => w.PropFallback!).Order());
        Assert.All(widgets, w => Assert.Equal($"{w.Tag}.js", w.Bundle));
        Assert.All(widgets, w => Assert.Null(w.PropTemplate));
        Assert.All(widgets, w => Assert.All(Shown[w.PropFallback!].Keys, prop => Assert.Contains(w.Props, p => p.Name == prop)));
    }
}
