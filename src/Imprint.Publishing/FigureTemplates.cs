using System.Globalization;
using System.Text;
using System.Text.Json;
using static Imprint.Publishing.TemplateJson;

namespace Imprint.Publishing;

/// <summary>
/// The figures a survey page is made of, drawn here from the numbers the page was pushed with: the scale with its pin, facts,
/// bars, checks, areas, a score over time, a place among many, and a list of scores.
/// </summary>
/// <remarks>
/// <para>★★ DRAWN INTO THE PAGE, NOT BY A SCRIPT ON IT. These figures were islands: a reader with the script saw the scores and a
/// search engine saw a heading over nothing, on twenty-five thousand pages. Every number here is text or carries its own title.</para>
/// <para>★ An SVG here has no viewBox: x is a percentage of the column and y is in pixels, so the drawing follows the width of any
/// screen while its words keep their size.</para>
/// <para>★ Each takes one JSON prop, <c>data</c>, which the manifest keeps private: the drawing says what it holds, so it does not travel
/// a second time as an attribute. Data that is not what the figure needs draws nothing.</para>
/// </remarks>
public static class FigureTemplates
{
    public const string Scale = "figure-scale";
    public const string Facts = "figure-facts";
    public const string Bars = "figure-bars";
    public const string Checks = "figure-checks";
    public const string Areas = "figure-areas";
    public const string History = "figure-history";
    public const string Place = "figure-place";
    public const string Scores = "figure-scores";

    private const string DataProp = "data";

    public static string? Render(string name, Func<string, string?> props)
    {
        ArgumentNullException.ThrowIfNull(props);
        if (Root(props(DataProp)) is not { } data)
        {
            return null;
        }

        return name switch
        {
            Scale => DrawScale(data),
            Facts => DrawFacts(data),
            Bars => DrawBars(data),
            Checks => DrawChecks(data),
            Areas => DrawAreas(data),
            History => DrawHistory(data),
            Place => DrawPlace(data),
            Scores => DrawScores(data),
            _ => null,
        };
    }

    // ── the scale: {score, word, bands: [{label, key, floor}]}, worst first ──────────────────────────────────

    private static string? DrawScale(JsonElement data)
    {
        var bands = Array(data, "bands").Where(b => Number(b, "floor") is not null && Str(b, "label").Length > 0)
            .Select(b => (Label: Str(b, "label"), Key: Key(Str(b, "key")), Floor: Number(b, "floor")!.Value)).ToList();
        if (Number(data, "score") is not { } score || bands.Count < 2 || !bands.Zip(bands.Skip(1), (a, b) => a.Floor < b.Floor).All(up => up))
        {
            return null;
        }

        // Every band is drawn equally wide, and the pin stands inside its band as far as the score does.
        var width = 100.0 / bands.Count;
        double End(int i) => i + 1 < bands.Count ? bands[i + 1].Floor : 100;
        var at = Math.Max(0, bands.FindLastIndex(b => b.Floor <= score));
        var pin = (at + Math.Clamp((score - bands[at].Floor) / Math.Max(1, End(at) - bands[at].Floor), 0, 1)) * width;

        var svg = new StringBuilder();
        for (var i = 0; i < bands.Count; i++)
        {
            var (label, key, floor) = bands[i];
            svg.Append($"<rect x=\"{N(i * width + 0.15)}%\" y=\"34\" width=\"{N(width - 0.3)}%\" height=\"12\" fill=\"var(--band-{key})\"><title>{Esc(label)}: {Score(floor)} to {Score(End(i))}</title></rect>")
                .Append($"<text x=\"{N(i * width)}%\" y=\"64\" class=\"ip-fig-num\" text-anchor=\"{(i == 0 ? "start" : "middle")}\">{Score(floor)}</text>")
                .Append($"<text x=\"{N((i + 0.5) * width)}%\" y=\"84\" class=\"ip-fig-word\" text-anchor=\"middle\" fill=\"var(--band-{key}-text)\">{Esc(label)}</text>");
        }

        svg.Append("<text x=\"100%\" y=\"64\" class=\"ip-fig-num\" text-anchor=\"end\">100</text>")
            .Append($"<svg x=\"{N(pin)}%\" y=\"0\" overflow=\"visible\"><rect x=\"-25\" y=\"0\" width=\"50\" height=\"24\" rx=\"5\" fill=\"var(--heading)\"/>")
            .Append($"<text y=\"17\" text-anchor=\"middle\" class=\"ip-fig-pin\">{One(score)}</text><path d=\"M-5 24h10l-5 6z\" fill=\"var(--heading)\"/>")
            .Append("<path d=\"M0 31v18\" stroke=\"var(--heading)\" stroke-width=\"3\"/></svg>");

        var word = Str(data, "word") is { Length: > 0 } said ? said : bands[at].Label;
        return Figure($"{One(score)} on the scale from 0 to 100, read as {word}", 92, svg);
    }

    // ── facts: [{label, value}] ─────────────────────────────────────────────────────────────────────────────

    private static string? DrawFacts(JsonElement data)
    {
        var rows = Rows(data).Where(r => Str(r, "label").Length > 0 && Str(r, "value").Length > 0).ToList();
        return rows.Count == 0
            ? null
            : "<dl class=\"ip-fig-facts\">" + string.Concat(rows.Select(r =>
                $"<div><dt>{Esc(Str(r, "label"))}</dt><dd>{Esc(Str(r, "value"))}</dd></div>")) + "</dl>";
    }

    // ── bars of one measure: [{label, value}], drawn against the longest ────────────────────────────────────

    private static string? DrawBars(JsonElement data)
    {
        var rows = Rows(data).Where(r => Str(r, "label").Length > 0 && Number(r, "value") is >= 0).ToList();
        if (rows.Count == 0)
        {
            return null;
        }

        var most = Math.Max(1, rows.Max(r => Number(r, "value")!.Value));
        return "<div class=\"ip-fig-bars\">" + string.Concat(rows.Select(r =>
        {
            var value = Number(r, "value")!.Value;
            return $"<div class=\"ip-fig-bar\"><span class=\"ip-fig-label\">{Esc(Str(r, "label"))}</span>"
                + $"<span class=\"ip-fig-track\"><span class=\"ip-fig-fill\" style=\"width:{N(Math.Max(0.6, 100 * value / most))}%\"></span></span>"
                + $"<span class=\"ip-fig-value\">{One(value)}</span></div>";
        })) + "</div>";
    }

    // ── checks: [{name, where, note, score}], each out of ten ───────────────────────────────────────────────

    private static string? DrawChecks(JsonElement data)
    {
        var rows = Rows(data).Where(IsCheck).ToList();
        return rows.Count == 0
            ? null
            : "<ul class=\"ip-fig-checks\">" + string.Concat(rows.Select(r =>
                $"<li><span class=\"ip-fig-ten\">{One(Number(r, "score")!.Value)}<small> of 10</small></span><span><strong>{Esc(Str(r, "name"))}</strong>"
                + (Str(r, "where") is { Length: > 0 } where ? $" <span class=\"ip-fig-where\">{Esc(where)}</span>" : "")
                + (Str(r, "note") is { Length: > 0 } note ? $"<br/>{Esc(note)}" : "") + "</span></li>")) + "</ul>";
    }

    // ── areas: [{label, score, word, key, middle, note, checks: [{name, note, score}]}] ─────────────────────

    private static string? DrawAreas(JsonElement data)
    {
        var rows = Rows(data).Where(r => Str(r, "label").Length > 0 && Number(r, "score") is not null).ToList();
        return rows.Count == 0 ? null : "<div class=\"ip-fig-areas\">" + string.Concat(rows.Select(Area)) + "</div>";
    }

    private static string Area(JsonElement area)
    {
        var score = Number(area, "score")!.Value;
        var key = Key(Str(area, "key"));
        var html = new StringBuilder("<div class=\"ip-fig-area\"><div class=\"ip-fig-area-head\">")
            .Append($"<h3>{Esc(Str(area, "label"))}</h3><span class=\"ip-fig-value\">{One(score)}</span>");
        if (Str(area, "word") is { Length: > 0 } word)
        {
            html.Append($"<span class=\"ip-chip ip-chip-{key}\">{Esc(word)}</span>");
        }

        html.Append($"</div><div class=\"ip-fig-rail\"><span style=\"width:{N(Math.Clamp(score, 0, 100))}%;background:var(--band-{key})\"></span>");
        if (Number(area, "middle") is { } middle)
        {
            html.Append($"<i style=\"left:{N(Math.Clamp(middle, 0, 100))}%\"></i>");
        }

        html.Append("</div>");
        if (Str(area, "note") is { Length: > 0 } note)
        {
            html.Append($"<p class=\"ip-fig-note\">{Esc(note)}</p>");
        }

        var checks = Array(area, "checks").Where(IsCheck).ToList();
        if (checks.Count > 0)
        {
            var full = checks.Count(c => Number(c, "score") >= 9.95);
            html.Append($"<details class=\"ip-fig-more\"><summary>{(checks.Count == 1 ? "1 check" : $"{checks.Count} checks")}")
                .Append(full == 0 ? "" : full == checks.Count ? ", full marks" : $", {full} with full marks").Append("</summary><table><tbody>")
                .Append(string.Concat(checks.Select(c =>
                    $"<tr><td><b>{Esc(Str(c, "name"))}</b>{(Str(c, "note") is { Length: > 0 } says ? $"<br/>{Esc(says)}" : "")}</td><td>{One(Number(c, "score")!.Value)}</td></tr>")))
                .Append("</tbody></table></details>");
        }

        return html.Append("</div>").ToString();
    }

    // ── a score over time: [{date: yyyy-MM-dd, score}], oldest first; at least two ──────────────────────────

    private static string? DrawHistory(JsonElement data)
    {
        var points = Rows(data)
            .Select(r => (Dated: DateOnly.TryParseExact(Str(r, "date"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day),
                Day: day, Score: Number(r, "score")))
            .Where(p => p.Dated && p.Score is not null).Select(p => (p.Day, Score: p.Score!.Value)).OrderBy(p => p.Day).ToList();
        if (points.Count < 2)
        {
            return null;
        }

        double days = Math.Max(1, points[^1].Day.DayNumber - points[0].Day.DayNumber);
        return Line(
            [.. points.Select(p => (100 * (p.Day.DayNumber - points[0].Day.DayNumber) / days, p.Score, Day(p.Day)))], Day(points[0].Day), Day(points[^1].Day),
            $"The score from {One(points[0].Score)} on {Day(points[0].Day)} to {One(points[^1].Score)} on {Day(points[^1].Day)}, over {points.Count} measurements");
    }

    /// <summary>A score as a line through its points, each so far along (0 to 100) and with its own day when it has one.</summary>
    internal static string Line(IReadOnlyList<(double Along, double Score, string Day)> points, string first, string last, string says)
    {
        // Never less than twenty points from bottom to top: a move of one point must not look like a climb.
        var middle = (points.Min(p => p.Score) + points.Max(p => p.Score)) / 2;
        var half = Math.Max(10, (points.Max(p => p.Score) - points.Min(p => p.Score)) / 2 + 2);
        var at = points.Select(p => (X: 4 + 92 * p.Along / 100, Y: 24 + 100 * (middle + half - p.Score) / (2 * half))).ToList();

        var svg = new StringBuilder();
        for (var i = 1; i < at.Count; i++)
        {
            svg.Append($"<line x1=\"{N(at[i - 1].X)}%\" y1=\"{N(at[i - 1].Y)}\" x2=\"{N(at[i].X)}%\" y2=\"{N(at[i].Y)}\" stroke=\"var(--accent)\" stroke-width=\"2\" stroke-linecap=\"round\"/>");
        }

        for (var i = 0; i < at.Count; i++)
        {
            var (_, score, day) = points[i];
            svg.Append($"<circle cx=\"{N(at[i].X)}%\" cy=\"{N(at[i].Y)}\" r=\"4.5\" fill=\"var(--accent)\" stroke=\"var(--bg)\" stroke-width=\"2\"><title>{Esc(day.Length > 0 ? $"{day}: {One(score)}" : One(score))}</title></circle>");
        }

        // Each end's number stands on the side its line does not leave from.
        foreach (var (i, next) in new[] { (0, 1), (at.Count - 1, at.Count - 2) })
        {
            svg.Append($"<text x=\"{N(at[i].X)}%\" y=\"{N(at[i].Y + (at[next].Y < at[i].Y ? 20 : -10))}\" text-anchor=\"middle\" class=\"ip-fig-mark\">{One(points[i].Score)}</text>");
        }

        svg.Append("<line x1=\"0\" x2=\"100%\" y1=\"136\" y2=\"136\" stroke=\"var(--hairline)\"/>")
            .Append($"<text x=\"4%\" y=\"154\" text-anchor=\"start\" class=\"ip-fig-num\">{Esc(first)}</text>")
            .Append($"<text x=\"96%\" y=\"154\" text-anchor=\"end\" class=\"ip-fig-num\">{Esc(last)}</text>");
        return Figure(says, 160, svg);
    }

    // ── a place among many: {counts: [n, …], mark, name, of}; the counts split 0 to 100 evenly ──────────────

    private static string? DrawPlace(JsonElement data)
    {
        var counts = Array(data, "counts").Select(c => c.ValueKind == JsonValueKind.Number && c.TryGetInt32(out var n) ? Math.Max(0, n) : 0).ToList();
        if (counts.Count is < 2 or > 100 || counts.Sum() == 0 || Number(data, "mark") is not { } mark)
        {
            return null;
        }

        var (step, most) = (100.0 / counts.Count, (double)counts.Max());
        var own = Math.Clamp((int)(mark / step), 0, counts.Count - 1);
        double Height(int i) => i < 0 || i >= counts.Count ? 0 : 150 * counts[i] / most;

        var svg = new StringBuilder();
        for (var i = 0; i < counts.Count; i++)
        {
            svg.Append($"<rect x=\"{N(i * step + 0.2)}%\" y=\"{N(178 - Height(i))}\" width=\"{N(step - 0.4)}%\" height=\"{N(Height(i))}\" rx=\"2\" fill=\"var({(i == own ? "--accent" : "--border-strong")})\">")
                .Append($"<title>{Group(counts[i])} score {Score(i * step)} to {Score((i + 1) * step)}</title></rect>");
        }

        // The name stands clear of its own bar and of the two beside it.
        var top = 178 - Math.Max(Height(own), Math.Max(Height(own - 1), Height(own + 1)));
        svg.Append($"<text x=\"{N((own + 0.5) * step)}%\" y=\"{N(top - 9)}\" text-anchor=\"{(own * step < 12 ? "start" : own * step > 85 ? "end" : "middle")}\" class=\"ip-fig-mark\">{Esc(Str(data, "name"))}</text>")
            .Append("<line x1=\"0\" x2=\"100%\" y1=\"178.5\" y2=\"178.5\" stroke=\"var(--border-strong)\"/>");
        foreach (var tick in new[] { 0, 20, 40, 60, 80, 100 })
        {
            svg.Append($"<text x=\"{tick}%\" y=\"196\" class=\"ip-fig-num\" text-anchor=\"{(tick == 0 ? "start" : tick == 100 ? "end" : "middle")}\">{tick}</text>");
        }

        return Figure($"How many of {Group(counts.Sum())} {Str(data, "of")} score in each range of {Score(step)} points, with {Str(data, "name")} at {One(mark)}", 200, svg);
    }

    // ── scores by name: [{label, href, score}] ──────────────────────────────────────────────────────────────

    private static string? DrawScores(JsonElement data)
    {
        var rows = Rows(data).Where(r => Str(r, "label").Length > 0 && Number(r, "score") is not null).ToList();
        return rows.Count == 0
            ? null
            : "<table class=\"ip-fig-scores\"><thead><tr><th scope=\"col\">Project</th><th scope=\"col\">Score</th></tr></thead><tbody>"
                + string.Concat(rows.Select(r =>
                {
                    var label = Esc(Str(r, "label"));
                    return $"<tr><td>{(LinkCardsTemplate.Href(Str(r, "href")) is { } href ? $"<a href=\"{Esc(href)}\">{label}</a>" : label)}</td><td>{One(Number(r, "score")!.Value)}</td></tr>";
                })) + "</tbody></table>";
    }

    // ── shared ──────────────────────────────────────────────────────────────────────────────────────────────

    private static string Figure(string says, int height, StringBuilder svg) =>
        $"<figure class=\"ip-fig\"><svg role=\"img\" aria-label=\"{Esc(says)}\" width=\"100%\" height=\"{height}\">{svg}</svg></figure>";

    private static IEnumerable<JsonElement> Rows(JsonElement data) =>
        data.ValueKind == JsonValueKind.Array ? data.EnumerateArray() : [];

    private static bool IsCheck(JsonElement row) => Str(row, "name").Length > 0 && Number(row, "score") is not null;

    /// <summary>One of the five band keys the stylesheet knows; anything else would be a class or a variable of the payload's choosing.</summary>
    private static string Key(string key) => key is "critical" or "poor" or "fair" or "healthy" or "exemplary" ? key : "fair";

    internal static string One(double value) => value.ToString("0.0", CultureInfo.InvariantCulture);

    private static string N(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);

    private static string Day(DateOnly day) => day.ToString("d MMMM yyyy", CultureInfo.InvariantCulture);
}
