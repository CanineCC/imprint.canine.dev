using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Imprint.Authoring.Features.LinkedIn;

namespace Imprint.Editor.LinkedIn;

/// <summary>A post of the page's as far as it is known before its comments are read: its URN, when it went out and
/// its first line (null where nothing says).</summary>
public sealed record LinkedInKnownPost(string Urn, DateTimeOffset? At, string? FirstLine);

/// <summary>Who wrote a comment: their URN, and their name, headline and profile address where LinkedIn gives them.</summary>
public sealed record LinkedInCommentAuthor(string Urn, string? Name, string? Headline, string? Profile);

/// <summary>One comment under a page's post: who wrote it, whether it is the page's own, when, the text, and the
/// replies under it, oldest first. LinkedIn has one level of replies, so a reply has none of its own.</summary>
public sealed record LinkedInPageComment(
    string Urn, LinkedInCommentAuthor Author, bool ByPage, DateTimeOffset? CreatedAt, string Text,
    IReadOnlyList<LinkedInPageComment> Replies);

/// <summary>One of the page's posts and its comments, oldest first. <see cref="Problem"/> says what of them could
/// not be read.</summary>
public sealed record LinkedInPagePost(
    string Urn, DateTimeOffset? CreatedAt, string? FirstLine, IReadOnlyList<LinkedInPageComment> Comments, string? Problem);

/// <summary>A read of the page's comments: the posts, newest first, and notes on what LinkedIn would not give. Not
/// <see cref="Ok"/> when the comments could not be read at all; <see cref="Reason"/> then says why and what helps.</summary>
public sealed record LinkedInPageCommentsRead(
    bool Ok, string? Reason, IReadOnlyList<LinkedInPagePost> Posts, IReadOnlyList<string> Notes);

/// <summary>
/// The comments on a page's LinkedIn posts, read live through the page connection, and a reply to one as the page.
/// The Posts API finds the page's newest posts (the posts the site sent as the page are read as well, in case it
/// leaves one out); the Comments API gives each post's comments and the replies under them, with each writer's name
/// where LinkedIn adds it, else looked up. Nothing is stored: LinkedIn is asked each time. Reading needs the page
/// connection to carry LinkedIn's read permissions (<see cref="LinkedInOptions.Scope"/>), so a page connected before
/// they were asked for is refused until a page admin connects it again.
/// </summary>
public sealed partial class LinkedInPageComments(
    HttpClient http, LinkedInPageConnection page, ILogger<LinkedInPageComments> logger, TimeProvider? clock = null)
{
    /// <summary>The longest reply, as for a first comment.</summary>
    public const int MaxReplyLength = 1250;

    private const string PersonPrefix = "urn:li:person:";
    private const string OrganizationPrefix = "urn:li:organization:";

    // Comments are asked for 50 at a time, at most 250 under one post or one comment.
    private const int Batch = 50;
    private const int MostBatches = 5;

    // Each comment's writer, added by LinkedIn where it allows: a member's name, headline and public address, or a
    // page's name and address.
    private const string Writers = "(elements*(*,actor~(localizedFirstName,localizedLastName,localizedHeadline,vanityName,localizedName)))";

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    /// <summary>The comments on the page's <paramref name="newest"/> newest posts and on the posts the site sent as
    /// it (<paramref name="sent"/>); the page's own comments are named <paramref name="pageName"/>.</summary>
    public async Task<LinkedInPageCommentsRead> ReadAsync(
        string organizationUrn, string pageName, IReadOnlyList<LinkedInKnownPost> sent, int newest, CancellationToken ct)
    {
        if (await CallerAsync(ct) is not { } caller)
        {
            return new LinkedInPageCommentsRead(false, LinkedInUpdateClient.NotConnected(organizationUrn).Reason, [], []);
        }

        var reading = new Reading(http, caller, organizationUrn, pageName);
        var listed = await reading.PagePostsAsync(newest, ct);
        // LinkedIn's date and first line win where it gives them; a sent post it did not list is read all the same.
        var posts = listed.Concat(sent.Where(s => listed.All(l => l.Urn != s.Urn))).ToList();
        var read = new List<LinkedInPagePost>();
        foreach (var post in posts)
        {
            if (reading.Refusal is not null || reading.Halted)
            {
                break;
            }

            var (comments, problem) = await reading.CommentsAsync(post.Urn, ct);
            read.Add(new LinkedInPagePost(post.Urn, post.At, post.FirstLine, comments, problem));
        }

        if (reading.Refusal is { } refusal)
        {
            return new LinkedInPageCommentsRead(false, refusal, [], reading.Notes);
        }

        return new LinkedInPageCommentsRead(
            true, null, [.. read.OrderByDescending(p => p.CreatedAt.HasValue).ThenByDescending(p => p.CreatedAt)], reading.Notes);
    }

    /// <summary>A reply to a top-level comment, as the page, sent at once (<c>POST
    /// /rest/socialActions/{comment}/comments</c> with the comment as its parent). Plain text, as a first comment.</summary>
    public async Task<LinkedInSendResult> ReplyAsync(
        string organizationUrn, string postUrn, string commentUrn, string text, CancellationToken ct)
    {
        var reply = text.Trim();
        if (reply.Length is 0 or > MaxReplyLength)
        {
            return new LinkedInSendResult(LinkedInSendStatus.Refused,
                Reason: $"A reply is 1 to {MaxReplyLength} characters; this one has {reply.Length}. Nothing was sent.");
        }

        if (await CallerAsync(ct) is not { } caller)
        {
            return LinkedInUpdateClient.NotConnected(organizationUrn);
        }

        var body = new JsonObject
        {
            ["actor"] = organizationUrn,
            ["object"] = postUrn,
            ["parentComment"] = commentUrn,
            ["message"] = new JsonObject { ["text"] = reply },
        };
        using var response = await caller.Send(http, token => LinkedInUpdateClient.Json(
            HttpMethod.Post, $"{caller.App.ApiBase.TrimEnd('/')}/rest/socialActions/{Escape(commentUrn)}/comments",
            body, token, caller.App), ct);
        var result = response.StatusCode == HttpStatusCode.Unauthorized
            ? LinkedInUpdateClient.NotRenewed()
            : response.IsSuccessStatusCode
                ? await LinkedInUpdateClient.CommentCreated(response, ct)
                : await LinkedInAnswers.Interpret(response, _clock.GetUtcNow(), ct);
        logger.LogInformation("LinkedIn reply as {Page} to {Comment}: {Status} {Urn}", organizationUrn, commentUrn, result.Status, result.Urn);
        return result;
    }

    /// <summary>A post's first line, from LinkedIn's little text format back to plain text: a hashtag as #word, a
    /// mention as the name, every escaped character as itself.</summary>
    internal static string? FirstLine(string? commentary)
    {
        if (commentary is null)
        {
            return null;
        }

        var line = commentary.Split('\n')[0];
        line = LittleHashtag().Replace(line, "#$1");
        line = LittleMention().Replace(line, "$1");
        line = LittleEscape().Replace(line, "$1");
        return line.Length > 200 ? line[..200] : line;
    }

    /// <summary>A URN in a path or a query, escaped whole. Rest.li reads a bare parenthesis or comma as its own syntax,
    /// so a comment's URN (<c>urn:li:comment:(…,…)</c>) has them escaped on every runtime.</summary>
    internal static string Escape(string urn) =>
        Uri.EscapeDataString(urn).Replace("(", "%28", StringComparison.Ordinal).Replace(")", "%29", StringComparison.Ordinal);

    private async Task<LinkedInCaller?> CallerAsync(CancellationToken ct) =>
        page.IsUsable && await page.AccessToken(rejected: null, ct) is { } token ? new LinkedInCaller(page.App, token, page) : null;

    private static JsonNode? Field(JsonNode? node, string name) => node is JsonObject json ? json[name] : null;

    private static string? Text(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<string>(out var text) && text.Length > 0 ? text : null;

    private static long? Number(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<long>(out var number) ? number : null;

    private static DateTimeOffset? Time(JsonNode? node) =>
        Number(node) is { } milliseconds ? DateTimeOffset.FromUnixTimeMilliseconds(milliseconds) : null;

    private static List<JsonObject> Elements(JsonNode? body) =>
        Field(body, "elements") is JsonArray elements ? [.. elements.OfType<JsonObject>()] : [];

    private static async Task<JsonNode?> Body(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            return JsonNode.Parse(await response.Content.ReadAsStringAsync(ct));
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // A comment's URN as LinkedIn names it; else built from the activity it is on and its id.
    private static string? CommentUrn(JsonObject element) =>
        Text(element["commentUrn"])
        ?? (Text(element["object"]) is { } on && Text(element["id"]) is { } id ? $"urn:li:comment:({on},{id})" : null);

    // Whether to ask for the replies under a comment: when LinkedIn's count says there are some, or it gives no count.
    private static bool MayHaveReplies(JsonObject element)
    {
        if (element["commentsSummary"] is not JsonObject summary)
        {
            return true;
        }

        long?[] counts = [Number(summary["aggregatedTotalComments"]), Number(summary["totalFirstLevelComments"])];
        return counts.All(c => c is null) || counts.Any(c => c > 0);
    }

    // A writer from what LinkedIn gives about them: a member's first and last name, headline and public address, or a
    // page's name and address.
    private static LinkedInCommentAuthor Writer(string urn, JsonNode? profile)
    {
        var person = string.Join(' ', new[] { Text(Field(profile, "localizedFirstName")), Text(Field(profile, "localizedLastName")) }
            .OfType<string>());
        var name = person.Length > 0 ? person : Text(Field(profile, "localizedName"));
        var address = Text(Field(profile, "vanityName")) is not { } vanity ? null
            : urn.StartsWith(PersonPrefix, StringComparison.Ordinal)
                ? $"https://www.linkedin.com/in/{Uri.EscapeDataString(vanity)}/"
                : $"https://www.linkedin.com/company/{Uri.EscapeDataString(vanity)}/";
        return new LinkedInCommentAuthor(urn, name, Text(Field(profile, "localizedHeadline")), address);
    }

    [GeneratedRegex(@"\{hashtag\|\\#\|([^}]*)\}")]
    private static partial Regex LittleHashtag();

    [GeneratedRegex(@"@\[([^\]]*)\]\(urn:li:[^)]*\)")]
    private static partial Regex LittleMention();

    [GeneratedRegex(@"\\([\\|{}@\[\]()<>#*_~])")]
    private static partial Regex LittleEscape();

    /// <summary>One read: the caller, what LinkedIn has refused so far, and the writers already named, so each is
    /// looked up once and a kind of lookup LinkedIn refuses is not tried again.</summary>
    private sealed class Reading(HttpClient http, LinkedInCaller caller, string organizationUrn, string pageName)
    {
        private readonly Dictionary<string, LinkedInCommentAuthor> _writers = [];
        private bool _withWriters = true;
        private bool _lookUpMembers = true;
        private bool _lookUpPages = true;

        public List<string> Notes { get; } = [];

        /// <summary>Why nothing can be read (the page's authorization, or no permission to read comments); null while
        /// reading goes on.</summary>
        public string? Refusal { get; private set; }

        /// <summary>LinkedIn asked to slow down: what was read is shown, and nothing more is asked.</summary>
        public bool Halted { get; private set; }

        private string Api => caller.App.ApiBase.TrimEnd('/');

        /// <summary>The page's newest posts (Posts API, by author), newest first; none when LinkedIn will not list them.</summary>
        public async Task<List<LinkedInKnownPost>> PagePostsAsync(int newest, CancellationToken ct)
        {
            var url = $"{Api}/rest/posts?author={Escape(organizationUrn)}&q=author&count={newest}&sortBy=CREATED";
            using var response = await caller.Send(http, token => Get(url, token, finder: true), ct);
            if (!response.IsSuccessStatusCode)
            {
                var why = await RefusedAsync(response, ct);
                Notes.Add($"LinkedIn did not list the page's posts ({why}), so only the posts this site sent as the page were read.");
                return [];
            }

            return [.. Elements(await Body(response, ct))
                .Where(e => Text(e["lifecycleState"]) is null or "PUBLISHED")
                .Select(e => new LinkedInKnownPost(Text(e["id"]) ?? "", Time(e["publishedAt"]) ?? Time(e["createdAt"]), FirstLine(Text(e["commentary"]))))
                .Where(p => p.Urn.Length > 0)];
        }

        /// <summary>A post's comments, oldest first, each with the replies under it; and what could not be read.</summary>
        public async Task<(IReadOnlyList<LinkedInPageComment> Comments, string? Problem)> CommentsAsync(string postUrn, CancellationToken ct)
        {
            var (elements, status, why) = await ListAsync(postUrn, ct);
            if (status is not null)
            {
                if (status == 403)
                {
                    Refusal ??= $"LinkedIn refused to show the comments on the page's posts ({why}). The page connection may not "
                        + "have the permission to read them: a page admin connects the page again in the editor (site settings, "
                        + "LinkedIn), and LinkedIn then asks for it.";
                }

                return ([], $"The comments could not be read ({why}).");
            }

            // A reply LinkedIn lists beside the top-level comments goes under its comment.
            var replies = elements.Where(e => Text(e["parentComment"]) is not null).ToLookup(e => Text(e["parentComment"])!);
            var problems = new List<string>();
            var comments = new List<LinkedInPageComment>();
            foreach (var element in elements.Where(e => Text(e["parentComment"]) is null).OrderBy(Created))
            {
                if (CommentUrn(element) is not { } urn)
                {
                    continue;
                }

                var under = replies[urn].ToList();
                if (MayHaveReplies(element) && Refusal is null && !Halted)
                {
                    var (more, replyStatus, replyWhy) = await ListAsync(urn, ct);
                    if (replyStatus is not null)
                    {
                        problems.Add($"The replies under a comment could not be read ({replyWhy}).");
                    }

                    under.AddRange(more.Where(m => CommentUrn(m) is { } u && under.All(known => CommentUrn(known) != u)));
                }

                var answers = new List<LinkedInPageComment>();
                foreach (var reply in under.OrderBy(Created))
                {
                    if (CommentUrn(reply) is { } replyUrn)
                    {
                        answers.Add(await CommentAsync(reply, replyUrn, [], ct));
                    }
                }

                comments.Add(await CommentAsync(element, urn, answers, ct));
            }

            return (comments, problems.Count == 0 ? null : string.Join(" ", problems.Distinct()));
        }

        private static DateTimeOffset Created(JsonObject element) => Time(Field(element["created"], "time")) ?? DateTimeOffset.MaxValue;

        private async Task<LinkedInPageComment> CommentAsync(
            JsonObject element, string urn, IReadOnlyList<LinkedInPageComment> replies, CancellationToken ct)
        {
            var actor = Text(element["actor"]) ?? Text(Field(element["created"], "actor")) ?? "";
            return new LinkedInPageComment(
                urn, await WriterAsync(actor, element["actor~"], ct), actor == organizationUrn,
                Time(Field(element["created"], "time")), Text(Field(element["message"], "text")) ?? "", replies);
        }

        // The comments on a post, or the replies under a comment, in batches. When LinkedIn will not add the writers
        // (400 or 403 on the named request) they are asked for once more without them, and looked up one by one.
        private async Task<(List<JsonObject> Elements, int? Status, string? Why)> ListAsync(string target, CancellationToken ct)
        {
            var all = new List<JsonObject>();
            for (var batch = 0; batch < MostBatches; batch++)
            {
                var named = _withWriters;
                var url = $"{Api}/rest/socialActions/{Escape(target)}/comments?start={batch * Batch}&count={Batch}"
                    + (named ? $"&projection={Writers}" : "");
                using var response = await caller.Send(http, token => Get(url, token), ct);
                if (!response.IsSuccessStatusCode)
                {
                    var status = (int)response.StatusCode;
                    if (named && status is 400 or 403)
                    {
                        _withWriters = false;
                        Notes.Add($"LinkedIn would not add the writers to the comments ({status}: {await LinkedInAnswers.Detail(response, ct)}), "
                            + "so each writer was looked up on their own.");
                        batch--;
                        continue;
                    }

                    return (all, status, await RefusedAsync(response, ct));
                }

                var elements = Elements(await Body(response, ct));
                all.AddRange(elements);
                if (elements.Count < Batch)
                {
                    break;
                }
            }

            return (all, null, null);
        }

        // Who wrote a comment: the page itself by its sender name; else what LinkedIn added to the comment; else a
        // lookup, once per writer.
        private async Task<LinkedInCommentAuthor> WriterAsync(string actor, JsonNode? added, CancellationToken ct)
        {
            if (actor == organizationUrn)
            {
                return new LinkedInCommentAuthor(actor, pageName, null, null);
            }

            if (added is JsonObject && Writer(actor, added) is { Name: not null } named)
            {
                return _writers[actor] = named;
            }

            if (_writers.TryGetValue(actor, out var known))
            {
                return known;
            }

            return _writers[actor] = await LookUpAsync(actor, ct);
        }

        // A member through the People API, a page through the Organizations API. The first refusal of a kind ends
        // lookups of that kind for this read, so a refused lookup is not paid for again under every comment.
        private async Task<LinkedInCommentAuthor> LookUpAsync(string urn, CancellationToken ct)
        {
            var nameless = new LinkedInCommentAuthor(urn, null, null, null);
            var member = urn.StartsWith(PersonPrefix, StringComparison.Ordinal);
            var url = member && _lookUpMembers ? $"{Api}/rest/people/(id:{Uri.EscapeDataString(urn[PersonPrefix.Length..])})"
                : urn.StartsWith(OrganizationPrefix, StringComparison.Ordinal) && _lookUpPages
                    ? $"{Api}/rest/organizations/{Uri.EscapeDataString(urn[OrganizationPrefix.Length..])}"
                    : null;
            if (url is null || Refusal is not null || Halted)
            {
                return nameless;
            }

            using var response = await caller.Send(http, token => Get(url, token), ct);
            if (response.IsSuccessStatusCode)
            {
                return Writer(urn, await Body(response, ct));
            }

            var why = await RefusedAsync(response, ct);
            if (member)
            {
                _lookUpMembers = false;
                Notes.Add($"LinkedIn gave no names for members ({why}): they are shown by their URN.");
            }
            else
            {
                _lookUpPages = false;
                Notes.Add($"LinkedIn gave no names for other pages ({why}): they are shown by their URN.");
            }

            return nameless;
        }

        // What a refused answer means for the rest of the read: a 401 (after the one renewal) ends it, since nothing
        // passes until the page is connected again; a 429 halts it, so LinkedIn is not asked more than it allows.
        private async Task<string> RefusedAsync(HttpResponseMessage response, CancellationToken ct)
        {
            var status = (int)response.StatusCode;
            var why = $"{status}: {await LinkedInAnswers.Detail(response, ct)}";
            if (status == 401)
            {
                Refusal ??= LinkedInUpdateClient.NotRenewed().Reason;
            }
            else if (status == 429 && !Halted)
            {
                Halted = true;
                Notes.Add($"LinkedIn asked to slow down ({why}): what was read so far is shown; ask again later for the rest.");
            }

            return why;
        }

        private HttpRequestMessage Get(string url, string token, bool finder = false)
        {
            var message = new HttpRequestMessage(HttpMethod.Get, url);
            LinkedInUpdateClient.Headers(message, token, caller.App);
            if (finder)
            {
                message.Headers.Add("X-RestLi-Method", "FINDER");
            }

            return message;
        }
    }
}
