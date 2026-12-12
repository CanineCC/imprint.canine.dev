using System.Text;
using Imprint.Authoring.Domain;
using Imprint.Authoring.Domain.Pages;

namespace Imprint.Authoring.Markdown;

/// <summary>One thing in the source this converter will not represent, and where it is.</summary>
/// <param name="Line">1-based line in the markdown source.</param>
/// <param name="Message">What is wrong, in the author's terms — it is shown in the editor.</param>
public sealed record MarkdownProblem(int Line, string Message);

/// <summary>The result of converting markdown: the nodes, and everything refused.</summary>
/// <remarks><see cref="Nodes"/> holds what DID convert even when <see cref="Problems"/> is
/// non-empty, so an editor can show a preview and the errors together rather than a blank pane.
/// A caller that is about to persist should refuse unless <see cref="Ok"/>.</remarks>
public sealed record MarkdownConversion(NodeList Nodes, IReadOnlyList<MarkdownProblem> Problems)
{
    public bool Ok => Problems.Count == 0;
}

/// <summary>
/// Converts a closed subset of markdown into the page node vocabulary.
///
/// <para><b>Why a subset, and why hand-written.</b> The node union is closed and the inline
/// grammar (<see cref="CanonicalHtml"/>) is closed with it, so most of CommonMark has nowhere
/// to land: there is no node for a blockquote or a nested list, and no inline element for code. A general parser would therefore spend its time producing constructs this system
/// must then drop — and silently dropping an author's blockquote is worse than refusing it. So the
/// grammar here is exactly what the vocabulary can hold, and everything else is REPORTED at its
/// line rather than fixed or discarded. That is the same rule <see cref="CanonicalHtml"/>
/// follows, for the same reason: a converter that rewrites is a parser differential waiting to
/// happen. It also keeps the runtime dependency allowlist closed (docs/conventions.md).</para>
///
/// <para><b>The grammar.</b> ATX headings <c>#</c>–<c>######</c>; paragraphs; unordered
/// (<c>- * +</c>) and ordered (<c>1.</c>) lists, one level; fenced code with an optional
/// language; thematic breaks (<c>---</c>, <c>***</c>, <c>___</c>); an image as its own
/// paragraph; GitHub pipe tables (see <see cref="ReadTable"/>). Inline: <c>**strong**</c>, <c>*em*</c>, <c>[text](href)</c>, a hard break from
/// two trailing spaces or a trailing backslash, and <c>\</c> escapes.</para>
///
/// <para><b>Links and images are addresses, not URLs.</b> An internal link is written
/// <c>page:{guid}</c>, a link to an uploaded file <c>asset:{guid}</c> (the publisher ships the file because
/// the link exists) and an image <c>media:{guid}</c>, because those are what resolve at render
/// — the first to the reader's own locale, the second to the WebP variant set. A relative path
/// would publish a link that breaks on every translation and an image with no <c>srcset</c>, so
/// both are refused with a message saying what to write instead.</para>
/// </summary>
public static class MarkdownToNodes
{
    /// <summary>Convert <paramref name="markdown"/> for <paramref name="locale"/>.</summary>
    /// <param name="newId">Node id source. Injectable so a test (or a re-import that wants stable
    /// ids) is not at the mercy of <see cref="NodeId.New"/>.</param>
    public static MarkdownConversion Convert(string markdown, Locale locale, Func<NodeId>? newId = null)
    {
        ArgumentNullException.ThrowIfNull(markdown);
        return ConvertBlocks(markdown, locale, newId ?? NodeId.New, lineOffset: 0, insideCallout: false);
    }

    /// <summary>The block loop. A callout's inside comes back through here with its quote markers
    /// stripped, so it obeys exactly the same grammar; <paramref name="lineOffset"/> maps its lines back
    /// to the source, so a problem names the line the author sees.</summary>
    private static MarkdownConversion ConvertBlocks(
        string markdown, Locale locale, Func<NodeId> id, int lineOffset, bool insideCallout)
    {
        var problems = new List<MarkdownProblem>();
        var nodes = new List<Node>();
        var lines = markdown.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');

        for (var i = 0; i < lines.Length;)
        {
            var line = lines[i];

            if (line.Trim().Length == 0)
            {
                i++;
                continue;
            }

            if (IndentOf(line) >= 4)
            {
                // An indented code block. Refused rather than converted because it is
                // indistinguishable from an over-indented paragraph, and the fence says what the
                // author meant.
                problems.Add(new MarkdownProblem(i + 1, "Indented code is not supported — fence it with ``` instead."));
                i = SkipWhile(lines, i, l => l.Trim().Length > 0);
                continue;
            }

            if (TryFence(line, out var fence, out var language))
            {
                i = ReadFencedCode(lines, i, fence, language, id, nodes, problems);
                continue;
            }

            if (IsWidgetDirective(line))
            {
                ReadWidget(line, i + 1, id, nodes, problems);
                i++;
                continue;
            }

            if (IsThematicBreak(line))
            {
                nodes.Add(new DividerNode { Id = id() });
                i++;
                continue;
            }

            if (TryHeading(line, out var level, out var headingText))
            {
                nodes.Add(new HeadingNode
                {
                    Id = id(),
                    Level = level,
                    // A heading is plain text on the node, so inline markup in it has no home.
                    Text = LocalizedText.Empty.With(locale, Unescape(headingText)),
                });
                i++;
                continue;
            }

            // A line that opens a table — or starts with '|' and so can only be a broken one — goes
            // to the table reader, which converts it or refuses it at the offending line.
            if (IsTableStart(lines, i))
            {
                i = ReadTable(lines, i, locale, id, nodes, problems);
                continue;
            }

            if (line.TrimStart().StartsWith('>'))
            {
                if (insideCallout)
                {
                    problems.Add(new MarkdownProblem(i + 1, "A callout cannot hold another callout inside a callout: use one level of '>'."));
                    i = SkipWhile(lines, i, l => l.TrimStart().StartsWith('>'));
                    continue;
                }

                i = ReadCallout(lines, i, locale, id, nodes, problems);
                continue;
            }

            if (RejectedBlockPrefix(line) is { } rejection)
            {
                problems.Add(new MarkdownProblem(i + 1, rejection));
                i = SkipWhile(lines, i, l => l.Trim().Length > 0);
                continue;
            }

            if (IsListItem(line, out _))
            {
                i = ReadList(lines, i, locale, id, nodes, problems);
                continue;
            }

            i = ReadParagraph(lines, i, locale, id, nodes, problems);
        }

        return new MarkdownConversion(
            NodeList.Of(nodes),
            lineOffset == 0 ? problems : [.. problems.Select(p => p with { Line = p.Line + lineOffset })]);
    }

    // ------------------------------------------------------------------ block readers

    /// <summary>
    /// <c>&gt; [!NOTE]</c> / <c>&gt; [!WARNING]</c> (GitHub's alert line, optional) and then quoted
    /// prose, up to the first line without a <c>&gt;</c>. One marker and one optional space are
    /// stripped from each line and the rest is converted by the same rules as the post itself.
    /// </summary>
    private static int ReadCallout(
        string[] lines, int start, Locale locale, Func<NodeId> id, List<Node> nodes, List<MarkdownProblem> problems)
    {
        var end = SkipWhile(lines, start, l => l.TrimStart().StartsWith('>'));
        var inner = lines[start..end].Select(StripQuoteMarker).ToList();

        var tone = CalloutTone.Plain;
        var first = inner[0].Trim();
        var bodyStart = 0;
        if (first.StartsWith("[!", StringComparison.Ordinal) && first.EndsWith(']'))
        {
            var label = first[2..^1].ToUpperInvariant();
            if (label is not ("NOTE" or "WARNING"))
            {
                problems.Add(new MarkdownProblem(start + 1, $"'{first}' is not a callout label: a callout is labelled NOTE or WARNING ([!NOTE], [!WARNING]), or not at all."));
                return end;
            }

            tone = label == "NOTE" ? CalloutTone.Note : CalloutTone.Warning;
            bodyStart = 1;
        }

        var body = string.Join("\n", inner.Skip(bodyStart));
        if (body.Trim().Length == 0)
        {
            problems.Add(new MarkdownProblem(start + 1, "This callout is empty: put the text it sets apart on the lines after '>'."));
            return end;
        }

        // The inside's first line is source line start + bodyStart + 1.
        var converted = ConvertBlocks(body, locale, id, lineOffset: start + bodyStart, insideCallout: true);
        problems.AddRange(converted.Problems);
        if (converted.Ok)
        {
            nodes.Add(new CalloutNode { Id = id(), Tone = tone, Children = converted.Nodes });
        }

        return end;
    }

    private static string StripQuoteMarker(string line)
    {
        var rest = line.TrimStart()[1..];
        return rest.StartsWith(' ') ? rest[1..] : rest;
    }

    /// <summary>
    /// <c>::: widget cai-score-card repo=acme/api :::</c> — the escape hatch from prose into an
    /// island, so a post can carry a live score card without leaving markdown.
    /// <para>Manifest-blind by design, exactly like <see cref="WidgetNode"/> itself: whether the
    /// tag exists and its props are declared is a slice question (<c>IWidgetCatalog</c>), answered
    /// where the catalog is visible. This checks only the SHAPE — that it is a usable custom
    /// element name and that every prop is a pair.</para>
    /// </summary>
    private static void ReadWidget(
        string line, int lineNumber, Func<NodeId> id, List<Node> nodes, List<MarkdownProblem> problems)
    {
        var body = line.Trim();
        body = body[WidgetOpen.Length..^WidgetClose.Length].Trim();

        var parts = SplitDirective(body);
        if (parts.Count == 0)
        {
            problems.Add(new MarkdownProblem(lineNumber, "A widget directive needs a widget name: ::: widget my-widget :::"));
            return;
        }

        var tag = parts[0];
        if (tag != tag.ToLowerInvariant())
        {
            problems.Add(new MarkdownProblem(lineNumber, $"'{tag}' must be lower case — custom element names are case-sensitive and always lower case."));
            return;
        }

        if (!tag.Contains('-', StringComparison.Ordinal) ||
            !tag.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
        {
            problems.Add(new MarkdownProblem(lineNumber, $"'{tag}' is not a custom element name — it must contain a hyphen (that is what makes the browser upgrade it)."));
            return;
        }

        var props = new List<KeyValuePair<string, string>>();
        foreach (var part in parts.Skip(1))
        {
            var eq = part.IndexOf('=', StringComparison.Ordinal);
            if (eq <= 0)
            {
                problems.Add(new MarkdownProblem(lineNumber, $"'{part}' is not a widget setting — write repo=value, or repo=\"a value with spaces\"."));
                return;
            }

            props.Add(new KeyValuePair<string, string>(part[..eq], Unquote(part[(eq + 1)..])));
        }

        nodes.Add(new WidgetNode { Id = id(), Tag = tag, Props = PropBag.Of(props) });
    }

    /// <summary>Splits on whitespace, but not inside double quotes — so a label may hold spaces.</summary>
    private static List<string> SplitDirective(string body)
    {
        var parts = new List<string>();
        var current = new StringBuilder();
        var quoted = false;

        foreach (var c in body)
        {
            if (c == '"')
            {
                quoted = !quoted;
                current.Append(c);
                continue;
            }

            if (char.IsWhiteSpace(c) && !quoted)
            {
                if (current.Length > 0)
                {
                    parts.Add(current.ToString());
                    current.Clear();
                }

                continue;
            }

            current.Append(c);
        }

        if (current.Length > 0)
        {
            parts.Add(current.ToString());
        }

        return parts;
    }

    private static string Unquote(string value) =>
        value.Length >= 2 && value[0] == '"' && value[^1] == '"' ? value[1..^1] : value;

    private static int ReadFencedCode(
        string[] lines, int start, string fence, string? language,
        Func<NodeId> id, List<Node> nodes, List<MarkdownProblem> problems)
    {
        if (language is not null && !CodeNode.IsValidLanguage(language))
        {
            problems.Add(new MarkdownProblem(start + 1, $"'{language}' is not a usable language tag (letters, digits, + # - only)."));
            language = null;
        }

        var body = new List<string>();
        var i = start + 1;
        for (; i < lines.Length; i++)
        {
            if (lines[i].TrimEnd().StartsWith(fence, StringComparison.Ordinal) && lines[i].Trim().All(c => c == fence[0]))
            {
                nodes.Add(new CodeNode { Id = id(), Text = string.Join('\n', body), Language = language });
                return i + 1;
            }

            body.Add(lines[i]);
        }

        // Running off the end means the fence was never closed. The text is kept — losing an
        // author's code because they forgot three backticks would be the worse failure — but the
        // problem is reported so it cannot be saved in that state.
        problems.Add(new MarkdownProblem(start + 1, "This code fence is never closed."));
        nodes.Add(new CodeNode { Id = id(), Text = string.Join('\n', body), Language = language });
        return i;
    }

    private static int ReadList(
        string[] lines, int start, Locale locale, Func<NodeId> id,
        List<Node> nodes, List<MarkdownProblem> problems)
    {
        IsListItem(lines[start], out var ordered);
        var items = new List<string>();
        var i = start;

        for (; i < lines.Length; i++)
        {
            var line = lines[i];
            if (line.Trim().Length == 0)
            {
                break;
            }

            if (IsListItem(line, out var itemOrdered))
            {
                if (IndentOf(line) >= 2)
                {
                    problems.Add(new MarkdownProblem(i + 1, "Nested lists are not supported — keep list items at one level."));
                    return SkipWhile(lines, i, l => l.Trim().Length > 0);
                }

                if (itemOrdered != ordered)
                {
                    break;  // a bulleted list touching a numbered one: two lists, not one
                }

                items.Add(ItemText(line));
                continue;
            }

            if (items.Count > 0)
            {
                items[^1] += " " + line.Trim();   // a continuation line belongs to the item above
                continue;
            }

            break;
        }

        var html = new StringBuilder();
        var tag = ordered ? "ol" : "ul";
        html.Append('<').Append(tag).Append('>');
        foreach (var item in items)
        {
            html.Append("<li>").Append(Inline(item, start + 1, problems)).Append("</li>");
        }

        html.Append("</").Append(tag).Append('>');
        AddRichText(html.ToString(), locale, start + 1, id, nodes, problems);
        return i;
    }

    private static int ReadParagraph(
        string[] lines, int start, Locale locale, Func<NodeId> id,
        List<Node> nodes, List<MarkdownProblem> problems)
    {
        var i = start;
        var text = new StringBuilder();

        for (; i < lines.Length; i++)
        {
            var line = lines[i];
            // A table may start directly under a paragraph line, as on GitHub — only when the next
            // line really is a delimiter row, so a paragraph that merely contains a '|' (or a line
            // starting with one) reads exactly as it always did.
            // A '>' line opens a callout even straight under a paragraph line, as in CommonMark.
            if (line.Trim().Length == 0 || IsThematicBreak(line) || IsListItem(line, out _) ||
                TryHeading(line, out _, out _) || TryFence(line, out _, out _) || line.TrimStart().StartsWith('>') ||
                (i > start && IsDelimitedHeader(lines, i)))
            {
                break;
            }

            if (IsSetextUnderline(line) && text.Length > 0)
            {
                // `Title` + `===` underneath. Refused rather than guessed at: the `---` form is
                // also a thematic break, and silently turning a paragraph into a heading (or a
                // heading into a rule) on the strength of the next line is exactly the kind of
                // reinterpretation this converter does not do.
                problems.Add(new MarkdownProblem(i + 1, "Underlined headings are not supported — write '## Title' instead."));
                return i + 1;
            }

            if (text.Length > 0)
            {
                text.Append(HasHardBreak(lines[i - 1]) ? "<br>" : " ");
            }

            text.Append(line.Trim());
        }

        var source = text.ToString();
        if (TryImageOnly(source, out var alt, out var assetRef))
        {
            AddImage(alt, assetRef, locale, start + 1, id, nodes, problems);
            return i;
        }

        AddRichText("<p>" + Inline(source, start + 1, problems) + "</p>", locale, start + 1, id, nodes, problems);
        return i;
    }

    /// <summary>
    /// A GitHub pipe table: a header row, a delimiter row (<c>|---|:--:|</c>), then body rows up
    /// to a blank line or the start of another block. Outer pipes are optional; <c>\|</c> is a
    /// pipe inside a cell; each cell goes through the same <see cref="Inline"/> conversion a
    /// paragraph does, so bold, italic and links survive and inline code is refused as anywhere.
    ///
    /// <para><b>Refused, never repaired.</b> GitHub pads a short row, drops a long row's extra
    /// cells, and treats a header with no delimiter row as a paragraph. Each of those invents or
    /// loses a cell the author did not mean, so here each is a problem at its own line: the header
    /// line for a missing delimiter row, the delimiter line for a column-count mismatch, every
    /// ragged row's own line. A table with a structural problem produces no node — there is no
    /// faithful partial table — while the text around it still converts.</para>
    ///
    /// <para><b>Column alignment is ignored.</b> The delimiter row's colons are parsed (they have to
    /// be, to recognise the row) and then dropped: <see cref="TableNode"/> has no alignment, and a
    /// node prop added for markdown alone would be one the props API, the editor and the renderer
    /// all have to carry. The stylesheet left-aligns every column, which reads correctly for the
    /// documentation tables this exists for.</para>
    /// </summary>
    private static int ReadTable(
        string[] lines, int start, Locale locale, Func<NodeId> id,
        List<Node> nodes, List<MarkdownProblem> problems)
    {
        var header = SplitRow(lines[start]);
        if (start + 1 >= lines.Length || !IsDelimiterRow(lines[start + 1]))
        {
            problems.Add(new MarkdownProblem(start + 1,
                "This table has no delimiter row — put a line like |---|---| directly under the header, one --- per column."));
            return SkipWhile(lines, start, l => l.Trim().Length > 0);
        }

        var columns = header.Count;
        var delimiter = SplitRow(lines[start + 1]);
        if (delimiter.Count != columns)
        {
            problems.Add(new MarkdownProblem(start + 2,
                $"The delimiter row has {Count(delimiter.Count, "column")} but the header has {Count(columns, "column")} — they must match."));
            return SkipWhile(lines, start, l => l.Trim().Length > 0);
        }

        var rows = new List<(List<string> Cells, int Line)>();
        var ragged = false;
        var i = start + 2;
        for (; i < lines.Length && !EndsTable(lines[i]); i++)
        {
            var cells = SplitRow(lines[i]);
            if (cells.Count != columns)
            {
                problems.Add(new MarkdownProblem(i + 1,
                    $"This row has {Count(cells.Count, "cell")} but the table has {Count(columns, "column")} — every row needs one cell per column (an empty cell is written | |)."));
                ragged = true;
                continue;
            }

            rows.Add((cells, i + 1));
        }

        if (ragged)
        {
            return i;
        }

        var valid = true;
        LocalizedText Cell(string source, int line)
        {
            var html = Inline(source, line, problems);
            if (!CanonicalHtml.TryValidateInline(html, out var error))
            {
                problems.Add(new MarkdownProblem(line, $"This cell could not be represented: {error}"));
                valid = false;
            }

            return LocalizedText.Empty.With(locale, html);
        }

        var head = header.Select(cell => Cell(cell, start + 1)).ToList();
        var body = rows.Select(row => (IReadOnlyList<LocalizedText>)[.. row.Cells.Select(cell => Cell(cell, row.Line))]).ToList();

        // A cell problem (inline code, a bad link) still leaves well-formed cells, so the preview
        // shows the table beside the error — the same courtesy a paragraph gets. Only html that
        // fails the grammar is kept out: that is content the aggregate would refuse to store.
        if (valid)
        {
            nodes.Add(new TableNode { Id = id(), Head = head, Rows = body, CellMarkup = TableCellMarkup.Inline });
        }

        return i;
    }

    private static string Count(int n, string noun) => n == 1 ? $"1 {noun}" : $"{n} {noun}s";

    /// <summary>Where a table's body stops: a blank line, or a line that opens another block. Any
    /// other line is a row — as on GitHub — so a sentence run into a table is a ragged row, not a
    /// paragraph quietly rendered somewhere GitHub never would.</summary>
    private static bool EndsTable(string line) =>
        line.Trim().Length == 0 || TryHeading(line, out _, out _) || TryFence(line, out _, out _) ||
        IsListItem(line, out _) || IsWidgetDirective(line) || line.TrimStart().StartsWith('>') ||
        (IsThematicBreak(line) && !HasUnescapedPipe(line));

    /// <summary>A table starts at a line that begins with a pipe (a table, or a refusal saying why
    /// not), or at any line with a cell boundary when a delimiter row follows it.</summary>
    private static bool IsTableStart(string[] lines, int i) =>
        lines[i].TrimStart().StartsWith('|') || IsDelimitedHeader(lines, i);

    private static bool IsDelimitedHeader(string[] lines, int i) =>
        HasUnescapedPipe(lines[i]) && i + 1 < lines.Length && IsDelimiterRow(lines[i + 1]);

    /// <summary><c>|---|:--:|--:|</c>: at least one cell boundary, and every cell dashes with an
    /// optional colon at either end.</summary>
    private static bool IsDelimiterRow(string line) =>
        HasUnescapedPipe(line) &&
        SplitRow(line) is { Count: > 0 } cells &&
        cells.All(cell =>
        {
            var dashes = cell.TrimStart(':').TrimEnd(':');
            return dashes.Length > 0 && dashes.All(c => c == '-') && cell.Length - dashes.Length <= 2;
        });

    private static bool HasUnescapedPipe(string line)
    {
        for (var i = 0; i < line.Length; i++)
        {
            if (line[i] == '\\' && i + 1 < line.Length && IsEscapable(line[i + 1]))
            {
                i++;
                continue;
            }

            if (line[i] == '|')
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The trimmed cell sources of one row. Escapes are KEPT (<c>\|</c> stays two
    /// characters) so the cell's own <see cref="Inline"/> pass turns them into text exactly once;
    /// only an unescaped pipe is a boundary. The leading and trailing pipe are optional.</summary>
    private static List<string> SplitRow(string line)
    {
        var trimmed = line.Trim();
        var cells = new List<string>();
        var current = new StringBuilder();
        var endedOnPipe = false;

        for (var i = 0; i < trimmed.Length; i++)
        {
            var c = trimmed[i];
            endedOnPipe = false;
            if (c == '\\' && i + 1 < trimmed.Length && IsEscapable(trimmed[i + 1]))
            {
                current.Append(c).Append(trimmed[++i]);
                continue;
            }

            if (c == '|')
            {
                cells.Add(current.ToString().Trim());
                current.Clear();
                endedOnPipe = true;
                continue;
            }

            current.Append(c);
        }

        if (!endedOnPipe)
        {
            cells.Add(current.ToString().Trim());
        }

        if (trimmed.StartsWith('|') && cells.Count > 0)
        {
            cells.RemoveAt(0);
        }

        return cells;
    }

    private static void AddImage(
        string alt, string assetRef, Locale locale, int line,
        Func<NodeId> id, List<Node> nodes, List<MarkdownProblem> problems)
    {
        if (!assetRef.StartsWith("media:", StringComparison.Ordinal) ||
            !Guid.TryParse(assetRef["media:".Length..], out var guid))
        {
            problems.Add(new MarkdownProblem(line,
                "An image must reference the media library as 'media:{id}' so it publishes with a srcset — a path or URL cannot."));
            return;
        }

        nodes.Add(new ImageNode
        {
            Id = id(),
            AssetId = AssetId.From(guid),
            Alt = LocalizedText.Empty.With(locale, Unescape(alt)),
        });
    }

    /// <summary>Adds a rich-text node after checking the html we just produced against the
    /// canonical grammar. The converter is the only writer that builds this html by hand, so
    /// validating its own output is what stops a subset bug from reaching the store as content the
    /// aggregate would reject (or worse, accept).</summary>
    private static void AddRichText(
        string html, Locale locale, int line, Func<NodeId> id,
        List<Node> nodes, List<MarkdownProblem> problems)
    {
        if (!CanonicalHtml.TryValidate(html, out var error))
        {
            problems.Add(new MarkdownProblem(line, $"This text could not be represented: {error}"));
            return;
        }

        nodes.Add(new RichTextNode { Id = id(), Html = LocalizedText.Empty.With(locale, html) });
    }

    // ----------------------------------------------------------------- inline conversion

    /// <summary>The start of the next run of EXACTLY <paramref name="length"/> backticks at or after
    /// <paramref name="from"/>, or -1. A longer or shorter run does not close the span.</summary>
    private static int FindBacktickRun(string source, int from, int length)
    {
        for (var j = from; j < source.Length; j++)
        {
            if (source[j] != '`')
            {
                continue;
            }

            var end = j;
            while (end < source.Length && source[end] == '`')
            {
                end++;
            }

            if (end - j == length)
            {
                return j;
            }

            j = end - 1;
        }

        return -1;
    }

    /// <summary>
    /// A backtick run at <paramref name="i"/>: CommonMark's code span (a run of n backticks opens a span
    /// that the next run of exactly n closes; one space each side is stripped when both are there), or,
    /// with no closing run, literal backticks. Appends to <paramref name="html"/> and returns the index of
    /// the last character consumed.
    /// </summary>
    private static int CodeSpan(string source, int i, StringBuilder html)
    {
        var run = 1;
        while (i + run < source.Length && source[i + run] == '`')
        {
            run++;
        }

        var close = FindBacktickRun(source, i + run, run);
        if (close < 0)
        {
            html.Append('`', run);
            return i + run - 1;
        }

        var code = source[(i + run)..close];
        if (code.Length >= 2 && code[0] == ' ' && code[^1] == ' ' && code.Trim().Length > 0)
        {
            code = code[1..^1];
        }

        html.Append("<code>");
        foreach (var ch in code)
        {
            Append(html, ch);
        }

        html.Append("</code>");
        return close + run - 1;
    }

    /// <summary>A link's words: text, with code spans (a link to a file or a commit is often one).
    /// Nothing else is markdown inside a link, as before.</summary>
    private static string LinkWords(string text)
    {
        var html = new StringBuilder();
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '`')
            {
                i = CodeSpan(text, i, html);
                continue;
            }

            html.Append(EscapeAll(text[i].ToString()));
        }

        return html.ToString();
    }

    private static string Inline(string source, int line, List<MarkdownProblem> problems)
    {
        var html = new StringBuilder();
        var strong = false;
        var em = false;

        for (var i = 0; i < source.Length; i++)
        {
            var c = source[i];

            if (c == '\\' && i + 1 < source.Length && IsEscapable(source[i + 1]))
            {
                Append(html, source[++i]);
                continue;
            }

            if (c == '`')
            {
                i = CodeSpan(source, i, html);
                continue;
            }

            // Checked BEFORE the raw-HTML guard below, which would otherwise reject it: this <br>
            // is ours, spliced in by the paragraph reader for a hard break, not something the
            // author typed.
            if (source.AsSpan(i).StartsWith("<br>", StringComparison.Ordinal))
            {
                html.Append("<br>");
                i += 3;
                continue;
            }

            if (c == '<' && i + 1 < source.Length && (char.IsAsciiLetter(source[i + 1]) || source[i + 1] is '/' or '!'))
            {
                problems.Add(new MarkdownProblem(line, "Raw HTML is not supported — write markdown, or use a widget."));
                return html.ToString();
            }

            if (c == '!' && i + 1 < source.Length && source[i + 1] == '[')
            {
                problems.Add(new MarkdownProblem(line, "An image must be its own paragraph — there is no inline image."));
                return html.ToString();
            }

            if (c == '[' && TryLink(source, i, out var text, out var href, out var length))
            {
                if (LinkProblem(href) is { } problem)
                {
                    problems.Add(new MarkdownProblem(line, problem));
                    return html.ToString();
                }

                html.Append("<a href=\"").Append(href).Append("\">").Append(LinkWords(text)).Append("</a>");
                i += length - 1;
                continue;
            }

            if (source.AsSpan(i).StartsWith("**", StringComparison.Ordinal) || source.AsSpan(i).StartsWith("__", StringComparison.Ordinal))
            {
                html.Append(strong ? "</strong>" : "<strong>");
                strong = !strong;
                i++;
                continue;
            }

            if (c is '*' or '_')
            {
                html.Append(em ? "</em>" : "<em>");
                em = !em;
                continue;
            }

            Append(html, c);
        }

        // An unmatched marker is reported at the author's line — far more use than the validator's
        // "unexpected </p>" — and then CLOSED, so the preview still renders and they get one clear
        // message instead of that message plus a grammar error describing the same mistake.
        if (strong || em)
        {
            problems.Add(new MarkdownProblem(line, "Unmatched emphasis marker (* or _) — close it, or escape it as \\*."));
            if (em) { html.Append("</em>"); }
            if (strong) { html.Append("</strong>"); }
        }

        return html.ToString();
    }

    private static string? LinkProblem(string href) =>
        href.StartsWith("https://", StringComparison.Ordinal) ||
        href.StartsWith("http://", StringComparison.Ordinal) ||
        href.StartsWith("mailto:", StringComparison.Ordinal) ||
        href.StartsWith('#') ||
        (href.StartsWith("page:", StringComparison.Ordinal) && Guid.TryParse(href["page:".Length..].Split('#')[0], out _)) ||
        AssetHref.TryParse(href, out _)
            ? null
            : $"'{href}' is not a link this site can resolve — use https:, mailto:, #section, page:{{id}} for another page here, or asset:{{id}} for an uploaded file.";

    // -------------------------------------------------------------------------- scanning

    private static bool TryLink(string source, int start, out string text, out string href, out int length)
    {
        text = href = "";
        length = 0;
        var close = source.IndexOf(']', start + 1);
        if (close < 0 || close + 1 >= source.Length || source[close + 1] != '(')
        {
            return false;
        }

        var end = source.IndexOf(')', close + 2);
        if (end < 0)
        {
            return false;
        }

        text = source[(start + 1)..close];
        href = source[(close + 2)..end].Trim();
        length = end - start + 1;
        return text.IndexOf('[', StringComparison.Ordinal) < 0;   // no nested anchors, per the grammar
    }

    private static bool TryImageOnly(string source, out string alt, out string assetRef)
    {
        alt = assetRef = "";
        var trimmed = source.Trim();
        if (!trimmed.StartsWith("![", StringComparison.Ordinal) || !trimmed.EndsWith(')'))
        {
            return false;
        }

        var close = trimmed.IndexOf(']', 2);
        if (close < 0 || close + 1 >= trimmed.Length || trimmed[close + 1] != '(')
        {
            return false;
        }

        alt = trimmed[2..close];
        assetRef = trimmed[(close + 2)..^1].Trim();
        return true;
    }

    private static bool TryHeading(string line, out int level, out string text)
    {
        level = 0;
        text = "";
        var trimmed = line.TrimStart();
        while (level < trimmed.Length && trimmed[level] == '#')
        {
            level++;
        }

        if (level is 0 or > 6 || level >= trimmed.Length || trimmed[level] != ' ')
        {
            return false;
        }

        text = trimmed[(level + 1)..].Trim().TrimEnd('#').Trim();
        return true;
    }

    private static bool TryFence(string line, out string fence, out string? language)
    {
        fence = "";
        language = null;
        var trimmed = line.TrimStart();
        var marker = trimmed.StartsWith("```", StringComparison.Ordinal) ? "```"
            : trimmed.StartsWith("~~~", StringComparison.Ordinal) ? "~~~"
            : null;
        if (marker is null)
        {
            return false;
        }

        fence = marker;
        var info = trimmed[marker.Length..].Trim();
        language = info.Length == 0 ? null : info.Split(' ')[0];
        return true;
    }

    private static string? RejectedBlockPrefix(string line)
    {
        var trimmed = line.TrimStart();
        return trimmed.StartsWith('>') ? "Blockquotes are not supported." : null;
    }

    private static bool IsListItem(string line, out bool ordered)
    {
        ordered = false;
        var trimmed = line.TrimStart();
        if (trimmed.Length >= 2 && trimmed[0] is '-' or '*' or '+' && trimmed[1] == ' ')
        {
            return !IsThematicBreak(line);
        }

        var digits = 0;
        while (digits < trimmed.Length && char.IsAsciiDigit(trimmed[digits]))
        {
            digits++;
        }

        if (digits > 0 && digits + 1 < trimmed.Length && trimmed[digits] is '.' or ')' && trimmed[digits + 1] == ' ')
        {
            ordered = true;
            return true;
        }

        return false;
    }

    private static string ItemText(string line)
    {
        var trimmed = line.TrimStart();
        var space = trimmed.IndexOf(' ', StringComparison.Ordinal);
        return space < 0 ? "" : trimmed[(space + 1)..].Trim();
    }

    private const string WidgetOpen = "::: widget";
    private const string WidgetClose = ":::";

    private static bool IsWidgetDirective(string line)
    {
        var trimmed = line.Trim();
        return trimmed.StartsWith(WidgetOpen, StringComparison.Ordinal) &&
            trimmed.EndsWith(WidgetClose, StringComparison.Ordinal) &&
            trimmed.Length >= WidgetOpen.Length + WidgetClose.Length;
    }

    private static bool IsThematicBreak(string line)
    {
        var compact = line.Trim().Replace(" ", "", StringComparison.Ordinal);
        return compact.Length >= 3 &&
            (compact.All(c => c == '-') || compact.All(c => c == '*') || compact.All(c => c == '_'));
    }

    private static bool IsSetextUnderline(string line)
    {
        var trimmed = line.Trim();
        return trimmed.Length >= 2 && (trimmed.All(c => c == '=') || trimmed.All(c => c == '-'));
    }

    private static bool HasHardBreak(string line) =>
        line.EndsWith("  ", StringComparison.Ordinal) || line.EndsWith('\\');

    private static int IndentOf(string line)
    {
        var n = 0;
        foreach (var c in line)
        {
            if (c == ' ') { n++; }
            else if (c == '\t') { n += 4; }
            else { break; }
        }

        return n;
    }

    private static int SkipWhile(string[] lines, int from, Func<string, bool> predicate)
    {
        var i = from;
        while (i < lines.Length && predicate(lines[i]))
        {
            i++;
        }

        return i;
    }

    // '|' is escapable so a table cell can hold one (\|); in a paragraph it means the same thing,
    // as in CommonMark, where every ASCII punctuation character is.
    private static bool IsEscapable(char c) => c is '\\' or '`' or '*' or '_' or '[' or ']' or '(' or ')' or '#' or '!' or '<' or '>' or '&' or '"' or '\'' or '|';

    private static void Append(StringBuilder html, char c)
    {
        switch (c)
        {
            case '&': html.Append("&amp;"); break;
            case '<': html.Append("&lt;"); break;
            case '>': html.Append("&gt;"); break;
            case '"': html.Append("&quot;"); break;
            case '\'': html.Append("&#39;"); break;
            default: html.Append(c); break;
        }
    }

    private static string EscapeAll(string text)
    {
        var html = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\\' && i + 1 < text.Length && IsEscapable(text[i + 1]))
            {
                Append(html, text[++i]);
                continue;
            }

            Append(html, text[i]);
        }

        return html.ToString();
    }

    /// <summary>Drops backslash escapes from text that lands on a node as PLAIN text (a heading, an
    /// alt) — those fields are not html, so they must not carry html escaping either.</summary>
    private static string Unescape(string text)
    {
        var output = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\\' && i + 1 < text.Length && IsEscapable(text[i + 1]))
            {
                output.Append(text[++i]);
                continue;
            }

            output.Append(text[i]);
        }

        return output.ToString();
    }
}
