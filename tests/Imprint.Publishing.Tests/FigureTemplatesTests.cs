using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Imprint.Publishing.Tests;

/// <summary>
/// The figures of a survey page, drawn from the numbers it was pushed with. What a reader sees has to be in the markup: these pages
/// stood empty for every reader without a script, search engines first among them.
/// </summary>
public sealed class FigureTemplatesTests
{
    private const string Bands = """
        "bands":[{"label":"Critical","key":"critical","floor":0},{"label":"Weak","key":"poor","floor":25},{"label":"Adequate","key":"fair","floor":50},
                 {"label":"Strong","key":"healthy","floor":70},{"label":"Exemplary","key":"exemplary","floor":90}]
        """;

    /// <summary>One of each, with the numbers psf/requests really has.</summary>
    public static TheoryData<string, string> All => new()
    {
        { FigureTemplates.Scale, $$"""{"score":73.1,"word":"Strong",{{Bands}}}""" },
        { FigureTemplates.Facts, """[{"label":"Measured","value":"26 November 2026"},{"label":"Rank among Python projects","value":"39 of 3,056"}]""" },
        { FigureTemplates.Bars, """[{"label":"Maturity","value":21.1},{"label":"Production-Readiness","value":3.5},{"label":"Code Health","value":0}]""" },
        { FigureTemplates.Checks, """[{"name":"Architecture documentation","where":"Maturity","note":"Whether key decisions are written down.","score":0}]""" },
        { FigureTemplates.Areas, """[{"label":"Maturity","score":55.4,"word":"Adequate","key":"fair","middle":56,"note":"Level with the middle (56).","checks":[{"name":"Readme","note":"Whether there is one.","score":10},{"name":"Architecture documentation","score":0}]}]""" },
        { FigureTemplates.History, """[{"date":"2026-07-20","score":69.5},{"date":"2026-07-29","score":72.9},{"date":"2026-11-26","score":73.1}]""" },
        { FigureTemplates.Place, """{"counts":[0,0,0,0,0,7,45,140,276,520,560,470,330,200,60,16,4,0,0,0],"mark":73.1,"name":"requests","of":"Python projects"}""" },
        { FigureTemplates.Scores, """[{"label":"pallets/flask","href":"/surveys/github/pallets/flask/","score":72.6},{"label":"django/django","href":"/surveys/github/django/django/","score":48.2}]""" },
    };

    private static string? Draw(string name, string? data) => PrerenderTemplates.RenderFromProps(name, prop => prop == "data" ? data : null);

    private static double[] Xs(string html, string pattern) =>
        [.. Regex.Matches(html, pattern).Select(m => double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture))];

    [Theory]
    [MemberData(nameof(All))]
    public void Every_figure_is_whole_markup_without_a_script(string name, string data)
    {
        var html = Draw(name, data);

        Assert.NotNull(html);
        XElement.Parse(html);
        Assert.DoesNotContain("<script", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("NaN", html, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(All))]
    public void A_figure_draws_the_same_on_a_machine_that_writes_a_decimal_comma(string name, string data)
    {
        var before = CultureInfo.CurrentCulture;
        var expected = Draw(name, data);
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("") { NumberFormat = { NumberDecimalSeparator = ",", NegativeSign = "~" } };
            Assert.Equal(expected, Draw(name, data));
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }

    [Theory]
    [MemberData(nameof(All))]
    public void Data_that_is_not_what_the_figure_needs_draws_nothing(string name, string data)
    {
        Assert.NotEmpty(data);
        foreach (var wrong in new[] { null, "", "not json", "null", "7", "[]", "{}", "[1,\"a\",null]", """[{"label":7,"score":"x","value":"","date":"soon","name":""}]""" })
        {
            Assert.Null(Draw(name, wrong));
        }
    }

    [Theory]
    [MemberData(nameof(All))]
    public void Words_from_the_data_never_become_markup(string name, string data)
    {
        const string Evil = "<img src=x onerror=alert(1)>\\\"'";
        var html = Draw(name, Regex.Replace(data, "(\"(?:label|value|name|note|where|word|key|of)\":\")[^\"]*\"", m => m.Groups[1].Value + Evil + "\""));

        Assert.NotNull(html);
        XElement.Parse(html);
        Assert.DoesNotContain("<img", html, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(25, 20)]
    [InlineData(60, 50)]        // halfway through the third of five bands
    [InlineData(80, 70)]
    [InlineData(100, 100)]
    [InlineData(130, 100)]
    public void The_pin_stands_in_its_own_band_as_far_as_the_score_does(double score, double at)
    {
        var html = Draw(FigureTemplates.Scale, $$"""{"score":{{score.ToString(CultureInfo.InvariantCulture)}},{{Bands}}}""")!;

        Assert.Equal(at, Assert.Single(Xs(html, "<svg x=\"([0-9.]+)%\"")), 2);
    }

    [Fact]
    public void The_scale_says_its_lines_and_the_word_the_page_was_given()
    {
        // 53.5 lies in Adequate and is read as Weak when a part of it is Critical: the word is the standard's, not the drawing's.
        var html = Draw(FigureTemplates.Scale, $$"""{"score":53.5,"word":"Weak",{{Bands}}}""")!;

        Assert.Contains("aria-label=\"53.5 on the scale from 0 to 100, read as Weak\"", html, StringComparison.Ordinal);
        foreach (var line in new[] { "Critical: 0 to 25", "Weak: 25 to 50", "Adequate: 50 to 70", "Strong: 70 to 90", "Exemplary: 90 to 100" })
        {
            Assert.Contains($"<title>{line}</title>", html, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void A_small_move_is_not_drawn_as_a_climb_and_time_is_drawn_as_time()
    {
        var html = Draw(FigureTemplates.History, """[{"date":"2026-01-01","score":70},{"date":"2026-01-11","score":71},{"date":"2026-04-11","score":70}]""")!;

        var y = Xs(html, "cy=\"([0-9.]+)\"");
        Assert.Equal(5, y[0] - y[1], 1);                        // one point of a hundred is one twentieth of the drawing
        Assert.Equal([4, 13.2, 96], Xs(html, "cx=\"([0-9.]+)%\""));
        Assert.Null(Draw(FigureTemplates.History, """[{"date":"2026-01-01","score":70}]"""));
    }

    [Fact]
    public void The_line_never_crosses_the_number_at_either_end()
    {
        foreach (var (first, second) in new[] { (50, 60), (60, 50), (50, 50) })
        {
            var html = Draw(FigureTemplates.History, $$"""[{"date":"2026-01-01","score":{{first}}},{"date":"2026-01-11","score":{{second}}}]""")!;

            var y = Xs(html, "cy=\"([0-9.]+)\"");
            var label = Xs(html, " y=\"([0-9.]+)\" text-anchor=\"middle\" class=\"ip-fig-mark\"");
            Assert.Equal(first < second ? [y[0] + 20, y[1] - 10] : first > second ? [y[0] - 10, y[1] + 20] : [y[0] - 10, y[1] - 10], label);
        }
    }

    [Fact]
    public void Only_the_named_ones_own_bar_is_marked()
    {
        var html = Draw(FigureTemplates.Place, """{"counts":[1,2,3,4],"mark":100,"name":"top","of":"projects"}""")!;

        Assert.Single(Regex.Matches(html, "fill=\"var\\(--accent\\)\""));
        Assert.Contains("fill=\"var(--accent)\"><title>4 score 75 to 100</title>", html, StringComparison.Ordinal);
    }

    [Fact]
    public void A_name_links_to_its_page_and_a_script_never_becomes_a_link()
    {
        var html = Draw(FigureTemplates.Scores, """[{"label":"a/b","href":"/surveys/github/a/b/","score":50},{"label":"c/d","href":"javascript:alert(1)","score":40}]""")!;

        Assert.Contains("<a href=\"/surveys/github/a/b/\">a/b</a>", html, StringComparison.Ordinal);
        Assert.Contains("<td>c/d</td>", html, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("[10]", "1 check, full marks")]
    [InlineData("[3]", "1 check")]
    [InlineData("[10,10]", "2 checks, full marks")]
    [InlineData("[10,3,2]", "3 checks, 1 with full marks")]
    public void An_area_says_how_many_checks_it_holds(string scores, string says)
    {
        var checks = string.Join(',', scores.Trim('[', ']').Split(',').Select(s => $$"""{"name":"x","score":{{s}}}"""));
        var html = Draw(FigureTemplates.Areas, $$"""[{"label":"A","score":50,"checks":[{{checks}}]}]""")!;

        Assert.Contains($"<summary>{says}</summary>", html, StringComparison.Ordinal);
    }
}
