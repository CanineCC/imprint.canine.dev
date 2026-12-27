using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using static Imprint.Publishing.TemplateJson;

namespace Imprint.Publishing;

/// <summary>
/// What a figure drawn by a script says, written into the page: the same numbers from the same props as headings, tables and simple bars.
/// </summary>
/// <remarks>
/// <para>★★ A reader who runs no script (most AI services, some search engines) saw only the figure's name where a table of fifty countries
/// stands. The script still draws the figure and takes this markup's place when it runs; see <c>WidgetDescriptor.PropFallback</c>.</para>
/// <para>★ It repeats what it is handed and works nothing out, and a row that was not measured says so and has no bar, as in the script.</para>
/// </remarks>
internal static partial class IslandTextTemplates
{
    public const string Overview = "text-overview";
    public const string FigureBand = "text-figure-band";
    public const string ShareBars = "text-share-bars";
    public const string CutBoard = "text-cut-board";
    public const string KindPanels = "text-kind-panels";
    public const string Trend = "text-trend";
    public const string SurveyList = "text-survey-list";
    public const string LanguageBoard = "text-language-board";

    /// <summary>The most projects written out: three thousand rows would double a page that is a megabyte already.</summary>
    internal const int MostProjects = 300;

    public static string? Render(string name, Func<string, string?> props)
    {
        ArgumentNullException.ThrowIfNull(props);
        var body = name switch
        {
            Overview => DrawOverview(props),
            FigureBand => DrawFigureBand(Data(props, "figures")),
            ShareBars => DrawShareBars(props),
            CutBoard => DrawCutBoard(Data(props, "board")),
            KindPanels => DrawKindPanels(props),
            Trend => DrawTrend(props),
            SurveyList => DrawSurveyList(Data(props, "projects")),
            LanguageBoard => DrawLanguageBoard(props),
            _ => "",
        };
        if (body.Length == 0)
        {
            return null;
        }

        // The words around the figure: its heading, what it is about, how to read it, and what stands under it.
        var title = new[] { props("heading"), props("kicker") }.FirstOrDefault(t => !string.IsNullOrWhiteSpace(t));
        return "<div class=\"ip-fig-text\">" + (title is null ? "" : $"<h2>{Esc(title.Trim())}</h2>")
            + Paragraph(props("lede")) + body + Paragraph(props("depth-note")) + Paragraph(props("footnote")) + Paragraph(props("caption"))
            + More("How to read this", props("tip")) + "</div>";
    }

    // ── each figure ─────────────────────────────────────────────────────────────────────────────────────────

    private static string DrawOverview(Func<string, string?> props)
    {
        var cards = Rows(Data(props, "cards")).Where(c => Str(c, "label").Length > 0).ToList();
        var legend = Rows(Data(props, "legend")).Select(l => Str(l, "text")).Where(t => t.Length > 0).ToList();
        return List(cards.Select(c => $"{Linked(c)}: " + string.Join(", ", Array(c, "figures").Select(f => $"<b>{Esc(Str(f, "value"))}</b> {Esc(Str(f, "text"))}"))))
            + (legend.Count == 0 ? "" : $"<p>{Esc($"{props("legend-heading")} {string.Join(". ", legend)}.".Trim())}</p>");
    }

    private static string DrawFigureBand(JsonElement? figures) =>
        List(Rows(figures).Where(f => Str(f, "lead").Length > 0).Select(f =>
            $"<b>{Esc(Str(f, "lead"))}</b> {Esc(Str(f, "label"))}" + (Str(f, "support") is { Length: > 0 } of ? $" ({Esc(of)})" : "") + More("About this number", Str(f, "tip"))));

    private static string DrawShareBars(Func<string, string?> props)
    {
        var columns = Rows(Data(props, "columns")).Select(c => c.ValueKind == JsonValueKind.String ? c.GetString() ?? "" : "").ToList();
        var rows = Rows(Data(props, "rows")).Where(r => Str(r, "label").Length > 0).Select(r =>
        {
            var parts = Array(r, "parts").Where(p => Number(p, "weight") is > 0).ToList();
            var whole = parts.Sum(p => Number(p, "weight")!.Value);
            var says = string.Join(", ", parts.Select(p => $"{Str(p, "count")} {Str(p, "label")}".Trim()).Where(s => s.Length > 0));
            var note = Str(r, "unmeasured") is { Length: > 0 } un ? un : string.Join(" · ", new[] { says, Str(r, "note") }.Where(s => s.Length > 0));
            return new[] { Linked(r) + More("About this row", Str(r, "tip")) }
                .Concat(columns.Select((_, i) => Esc(Array(r, "cells").Select(c => c.ValueKind == JsonValueKind.String ? c.GetString() ?? "" : "").ElementAtOrDefault(i) ?? "")))
                .Append(Esc(note) + (Str(r, "unmeasured").Length > 0 || parts.Count == 0 ? "" : Bar(Number(parts[0], "weight")!.Value / whole)));
        }).ToList();
        return Table([props("label-heading") ?? "", .. columns, props("bar-heading") ?? ""], rows);
    }

    private static string DrawCutBoard(JsonElement? board)
    {
        if (board is not { ValueKind: JsonValueKind.Object } b)
        {
            return "";
        }

        return Table(
            [Str(b, "labelHeading"), Str(b, "medianHeading"), Str(b, "shareHeading")],
            [.. Array(b, "rows").Where(r => Str(r, "label").Length > 0).Select(r => new[]
            {
                Linked(r),
                Esc(Own(r, "medianText")),
                Str(r, "unmeasured") is { Length: > 0 } un ? Esc(un)
                    : Number(r, "share") is { } share ? Esc(Str(r, "shareTip") is { Length: > 0 } tip ? tip : Str(r, "shareText")) + Bar(share)
                    : "",
            })]) + (Child(b, "axis") is { } axis && Str(axis, "referenceText") is { Length: > 0 } all ? $"<p>{Esc($"Compared with {all}.")}</p>" : "");
    }

    private static string DrawKindPanels(Func<string, string?> props)
    {
        var html = new StringBuilder();
        foreach (var panel in Rows(Data(props, "panels")))
        {
            var rows = Array(panel, "rows").Where(r => Str(r, "label").Length > 0).Select(r => new[] { Esc(Str(r, "label")), Esc(Own(r, "tip")) }).ToList();
            html.Append($"<h3>{Esc(Str(panel, "heading"))}</h3>").Append(Table(["Kind", "What they score"], rows)).Append(Paragraph(Str(panel, "none")));
        }

        if (Data(props, "reference") is { } reference)
        {
            html.Append(Paragraph(Str(reference, "text")));
        }

        if (Data(props, "bands") is { ValueKind: JsonValueKind.Object } bands)
        {
            var rows = Array(bands, "rows").Where(r => Str(r, "label").Length > 0)
                .Select(r => new[] { Esc(Str(r, "label")), Esc(string.Join(", ", Array(r, "parts").Select(p => $"{Str(p, "band")} {Str(p, "text")}"))) }).ToList();
            html.Append($"<h3>{Esc(Str(bands, "heading"))}</h3>").Append(Paragraph(Str(bands, "lede"))).Append(Table(["Industry", "Share in each band"], rows)).Append(Paragraph(Str(bands, "after")));
        }

        return html.ToString();
    }

    private static string DrawTrend(Func<string, string?> props)
    {
        var series = Rows(Data(props, "series")).Select(p => p.ValueKind == JsonValueKind.Number && p.TryGetDouble(out var v) ? v : double.NaN).Where(double.IsFinite).ToList();
        var (first, last) = (props("first-date") ?? "", props("last-date") ?? "");
        var moved = List(Rows(Data(props, "figures")).Where(f => Str(f, "label").Length > 0).Select(f =>
            $"{Esc(Str(f, "label"))}: {Esc(Child(f, "from") is { } from ? Str(from, "value") : "")} → <b>{Esc(Child(f, "to") is { } to ? Str(to, "value") : "")}</b>"));
        return (series.Count < 2 ? "" : FigureTemplates.Line(
            [.. series.Select((score, i) => (100.0 * i / (series.Count - 1), score, ""))], first, last,
            $"The score from {FigureTemplates.One(series[0])} on {first} to {FigureTemplates.One(series[^1])} on {last}, in {series.Count} points")) + moved;
    }

    private static string DrawSurveyList(JsonElement? projects)
    {
        var all = Rows(projects).Where(p => Str(p, "name").Length > 0 && Number(p, "score") is not null).ToList();
        var html = Table(["Project", "Lines of code", "Measured", "Score"], [.. all.Take(MostProjects).Select(p => new[]
        {
            Linked(p, string.Join('/', new[] { Str(p, "owner"), Str(p, "name") }.Where(s => s.Length > 0))),
            Number(p, "loc") is { } loc ? loc.ToString("N0", CultureInfo.InvariantCulture) : "",
            Esc(Str(p, "day")),
            FigureTemplates.One(Number(p, "score")!.Value),
        })]);
        // ★ Only a project's name may break inside a word: on a phone a score or a date must stand whole.
        html = html.Length == 0 ? "" : $"<div class=\"ip-fig-names\">{html}</div>";
        return all.Count > MostProjects ? html + $"<p>The first {MostProjects} of {all.Count.ToString("N0", CultureInfo.InvariantCulture)}.</p>" : html;
    }

    private static string DrawLanguageBoard(Func<string, string?> props)
    {
        var rows = Rows(Data(props, "languages")).Where(l => Str(l, "name").Length > 0).Select(l => new[]
        {
            Linked(l, Str(l, "name")),
            Number(l, "count") is { } count ? count.ToString("N0", CultureInfo.InvariantCulture) : "",
            Number(l, "low") is { } low && Number(l, "high") is { } high ? $"{FigureTemplates.One(low)} to {FigureTemplates.One(high)}" : "",
            Number(l, "median") is { } median ? FigureTemplates.One(median) : "",
        }).ToList();
        var ungrouped = Data(props, "ungrouped") is { } u && Number(u, "count") is { } n && n > 0
            ? $"<p>{n.ToString("N0", CultureInfo.InvariantCulture)} more {(n == 1 ? "has" : "have")} no primary language the scan could name.</p>"
            : "";
        return Table(["Language", "Projects", "Middle half", "Median"], rows) + (rows.Count == 0 ? "" : ungrouped);
    }

    // ── shared ──────────────────────────────────────────────────────────────────────────────────────────────

    private static JsonElement? Data(Func<string, string?> props, string name) => Root(props(name));

    private static IEnumerable<JsonElement> Rows(JsonElement? data) => data is { ValueKind: JsonValueKind.Array } rows ? rows.EnumerateArray() : [];

    private static JsonElement? Child(JsonElement of, string name) =>
        of.ValueKind == JsonValueKind.Object && of.TryGetProperty(name, out var child) && child.ValueKind == JsonValueKind.Object ? child : null;

    /// <summary>A row's text without the row's own name in front, which stands in the cell beside it.</summary>
    private static string Own(JsonElement row, string name)
    {
        var (text, label) = (Str(row, name), Str(row, "label") + ": ");
        return text.StartsWith(label, StringComparison.Ordinal) ? text[label.Length..] : text;
    }

    private static string Linked(JsonElement row, string? text = null)
    {
        var (label, to) = (Esc(text ?? Str(row, "label")), Str(row, "href"));
        var href = SectionLink().IsMatch(to) ? to : LinkCardsTemplate.Href(to);
        return href is null ? label : $"<a href=\"{Esc(href)}\">{label}</a>";
    }

    private static string List(IEnumerable<string> items) => string.Concat(items.Select(i => $"<li>{i}</li>")) is { Length: > 0 } list ? $"<ul>{list}</ul>" : "";

    private static string Bar(double share) =>
        $"<div class=\"ip-fig-rail\"><span style=\"width:{(100 * Math.Clamp(share, 0, 1)).ToString("0.#", CultureInfo.InvariantCulture)}%;background:var(--accent)\"></span></div>";

    /// <summary>A table of already-escaped cells; empty when there are no rows, and without a head when no column has a name.</summary>
    private static string Table(IReadOnlyList<string> heads, IReadOnlyList<IEnumerable<string>> rows) =>
        rows.Count == 0
            ? ""
            : "<table class=\"ip-fig-table\">"
                + (heads.All(h => h.Length == 0) ? "" : $"<thead><tr>{string.Concat(heads.Select(h => $"<th scope=\"col\">{Esc(h)}</th>"))}</tr></thead>")
                + $"<tbody>{string.Concat(rows.Select(r => $"<tr>{string.Concat(r.Select(c => $"<td>{c}</td>"))}</tr>"))}</tbody></table>";

    private static string Paragraph(string? text) =>
        string.Concat((text ?? "").ReplaceLineEndings("\n").Split("\n\n", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(p => $"<p>{Inline(p)}</p>"));

    private static string More(string summary, string? text) =>
        Paragraph(text) is { Length: > 0 } said ? $"<details class=\"ip-fig-more\"><summary>{Esc(summary)}</summary>{said}</details>" : "";

    /// <summary>The scripts' own three marks (<c>**bold**</c>, <c>`code`</c>, <c>[text](link)</c>) over escaped text.</summary>
    private static string Inline(string text)
    {
        var html = new StringBuilder();
        var at = 0;
        foreach (Match m in Marks().Matches(text))
        {
            html.Append(Esc(text[at..m.Index]));
            html.Append(m.Groups["bold"].Success ? $"<strong>{Esc(m.Groups["bold"].Value)}</strong>"
                : m.Groups["code"].Success ? $"<code>{Esc(m.Groups["code"].Value)}</code>"
                : LinkCardsTemplate.Href(m.Groups["to"].Value) is { } href ? $"<a href=\"{Esc(href)}\">{Esc(m.Groups["text"].Value)}</a>"
                : Esc(m.Groups["text"].Value));
            at = m.Index + m.Length;
        }

        return html.Append(Esc(text[at..])).ToString();
    }

    [GeneratedRegex(@"\*\*(?<bold>[^*]+)\*\*|`(?<code>[^`]+)`|\[(?<text>[^\]]+)\]\((?<to>[^)]+)\)")]
    private static partial Regex Marks();

    [GeneratedRegex("^#[a-z0-9-]+$")]
    private static partial Regex SectionLink();
}
