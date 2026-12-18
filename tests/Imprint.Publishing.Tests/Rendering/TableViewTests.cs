using Imprint.Authoring.Domain;
using Imprint.Authoring.Domain.Pages;
using Imprint.Rendering;

namespace Imprint.Publishing.Tests.Rendering;

/// <summary>
/// The table's contract: cells are CONTENT (escaped, never markup), the header row is
/// optional, cells resolve per locale with default-locale fallback, and the wrapper owns
/// horizontal overflow so a wide table never makes the page body scroll sideways.
/// </summary>
public sealed class TableViewTests
{
    private static readonly RenderContext Static = RenderHarness.Context(RenderMode.Static);

    private static LocalizedText En(string value) => LocalizedText.Of(RenderHarness.En, value);

    [Fact]
    public async Task Head_and_rows_render_as_a_real_table_inside_the_scroll_wrapper()
    {
        var node = new TableNode
        {
            Id = NodeId.New(),
            Head = [En("Term"), En("Meaning")],
            Rows = [[En("Producer"), En("The organisation responsible for the codebase.")]],
        };

        var html = await RenderHarness.RenderNode(Static, node);

        Assert.Contains("<div class=\"ip-table-wrap\"", html);
        Assert.Contains("<table class=\"ip-table\">", html);
        // scope="col": each header cell names its column to a screen reader.
        Assert.Contains("<th scope=\"col\">Term</th><th scope=\"col\">Meaning</th>", html);
        Assert.Contains("<td>Producer</td>", html);
    }

    [Fact]
    public async Task The_scroll_wrapper_is_a_named_region_a_keyboard_can_reach()
    {
        // axe scrollable-region-focusable: at 320 px a wide table scrolls inside its wrapper, and a keyboard
        // user can only scroll what can take focus. A focusable box needs a name, so it is a labelled region.
        var node = new TableNode
        {
            Id = NodeId.New(),
            Head = [En("Rule"), En("Reports")],
            Rows = [[En("CCL0001"), En("12")]],
        };

        var html = await RenderHarness.RenderNode(Static, node);

        Assert.Contains("<div class=\"ip-table-wrap\" tabindex=\"0\" role=\"region\" aria-label=\"Table: Rule, Reports\"", html);
    }

    [Fact]
    public async Task A_headless_tables_region_is_still_named()
    {
        var html = await RenderHarness.RenderNode(Static, new TableNode { Id = NodeId.New(), Rows = [[En("x")]] });

        Assert.Contains("tabindex=\"0\" role=\"region\" aria-label=\"Table\"", html);
    }

    [Fact]
    public async Task A_headless_table_emits_no_thead()
    {
        var node = new TableNode { Id = NodeId.New(), Rows = [[En("only body")]] };

        var html = await RenderHarness.RenderNode(Static, node);

        Assert.DoesNotContain("<thead>", html);
        Assert.Contains("<td>only body</td>", html);
    }

    [Fact]
    public async Task Cell_content_is_escaped_never_markup()
    {
        var node = new TableNode { Id = NodeId.New(), Rows = [[En("<script>alert(1)</script>")]] };

        var html = await RenderHarness.RenderNode(Static, node);

        Assert.DoesNotContain("<script>", html);
        Assert.Contains("&lt;script&gt;", html);
    }

    [Fact]
    public async Task Inline_cells_render_their_formatting_as_markup()
    {
        var node = new TableNode
        {
            Id = NodeId.New(),
            CellMarkup = TableCellMarkup.Inline,
            Head = [En("<strong>Kind</strong>")],
            Rows = [[En("<em>essay</em> &amp; <a href=\"https://example.test/\">guide</a>")]],
        };

        var html = await RenderHarness.RenderNode(Static, node);

        Assert.Contains("<th scope=\"col\"><strong>Kind</strong></th>", html);
        // Through the prose link resolver, so an external link gets the same rel="noopener".
        Assert.Contains("<td><em>essay</em> &amp; <a href=\"https://example.test/\" rel=\"noopener\">guide</a></td>", html);
    }

    [Fact]
    public async Task A_page_link_in_an_inline_cell_resolves_like_one_in_prose()
    {
        var target = PageId.New();
        var node = new TableNode
        {
            Id = NodeId.New(),
            CellMarkup = TableCellMarkup.Inline,
            Rows = [[En($"<a href=\"page:{target.Value}\">the method</a>")]],
        };
        var ctx = Static with { ResolvePagePath = id => id == target ? "/method/" : null };

        var html = await RenderHarness.RenderNode(ctx, node);

        Assert.Contains("<a href=\"/method/\">the method</a>", html);
        Assert.DoesNotContain("page:", html);
    }

    [Fact]
    public async Task A_plain_text_table_never_renders_its_cells_as_markup()
    {
        // The flag is the only thing that turns markup on: a pre-existing table holding the same
        // characters stays text.
        var node = new TableNode { Id = NodeId.New(), Rows = [[En("<strong>not bold</strong>")]] };

        var html = await RenderHarness.RenderNode(Static, node);

        Assert.Contains("<td>&lt;strong&gt;not bold&lt;/strong&gt;</td>", html);
    }

    [Fact]
    public async Task Cells_fall_back_to_the_default_locale()
    {
        var node = new TableNode { Id = NodeId.New(), Rows = [[En("English cell")]] };
        var ctx = Static with { Locale = RenderHarness.Da };

        var html = await RenderHarness.RenderNode(ctx, node);

        Assert.Contains("<td>English cell</td>", html);
    }

    [Fact]
    public async Task A_wide_tables_cells_carry_their_columns_label_and_say_whether_they_hold_a_figure()
    {
        // Four or more columns cannot fit a phone. Each cell then names its column and says whether it holds a
        // figure, so a site sheet can show a row as a block of labelled lines on a narrow screen.
        var node = new TableNode
        {
            Id = NodeId.New(),
            Head = [En("Rule"), En("Reports as"), En("Whole repositories"), En("Past pull requests")],
            Rows = [[En("async-void"), En("warning"), En("7 judged, 1 wrong"), En("none judged")]],
        };

        var html = await RenderHarness.RenderNode(Static, node);

        Assert.Contains("<td data-label=\"Rule\">async-void</td>", html);
        Assert.Contains("<td data-label=\"Reports as\">warning</td>", html);
        Assert.Contains("<td data-label=\"Whole repositories\" data-num=\"1\">7 judged, 1 wrong</td>", html);
        Assert.Contains("<td data-label=\"Past pull requests\">none judged</td>", html);
    }

    [Fact]
    public async Task A_table_of_three_columns_is_rendered_as_before()
    {
        var node = new TableNode
        {
            Id = NodeId.New(),
            Head = [En("Rule"), En("Reports as"), En("Past pull requests")],
            Rows = [[En("SA1006"), En("note"), En("2 judged, 2 wrong")]],
        };

        var html = await RenderHarness.RenderNode(Static, node);

        Assert.Contains("<td>SA1006</td><td>note</td><td>2 judged, 2 wrong</td>", html);
        Assert.DoesNotContain("data-label", html);
    }
}
