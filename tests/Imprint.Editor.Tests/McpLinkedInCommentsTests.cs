using System.Net;
using System.Text.Json;
using Imprint.Authoring.Domain;
using Imprint.Authoring.Domain.LinkedIn.Events;
using Imprint.Authoring.Domain.Sites;
using Imprint.Authoring.Projections;
using Imprint.Editor.LinkedIn;
using Imprint.Editor.Mcp;
using Imprint.EventSourcing;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol;

namespace Imprint.Editor.Tests;

/// <summary>
/// The MCP tools for a page's comments: list_linkedin_comments reads the posts the site sent as the page beside the
/// page's own list and says whether the page has replied; reply_to_linkedin_comment answers as the page and reads back
/// the reply's URN. A sender that is not one of the site's pages, or a URN that is not a post's or a comment's, is
/// refused before LinkedIn is asked anything.
/// </summary>
public sealed class McpLinkedInCommentsTests : IDisposable
{
    private const string Post = "urn:li:share:7533809887307558915";
    private const string Question = "urn:li:comment:(urn:li:activity:7533809888821485570,7533900000000000000)";
    private const string Answer = "urn:li:comment:(urn:li:activity:7533809888821485570,7533900000000000001)";

    private static readonly EventMetadata Meta = new("alice", DateTimeOffset.UnixEpoch, Guid.Empty, Guid.Empty);
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 15, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset At = new(2026, 12, 2, 9, 30, 0, TimeSpan.FromHours(1));

    private readonly string _data = Path.Combine(Path.GetTempPath(), $"imprint-mcp-comments-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_data))
        {
            Directory.Delete(_data, recursive: true);
        }
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class FakeHandler : HttpMessageHandler
    {
        public List<(HttpMethod Method, string Url)> Seen { get; } = [];
        public Queue<Func<HttpResponseMessage>> Answers { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Seen.Add((request.Method, request.RequestUri!.OriginalString));
            return Task.FromResult(Answers.Dequeue()());
        }
    }

    // As the MCP server writes a tool's result (nulls left out).
    private static JsonElement Json(object result) => JsonSerializer.SerializeToElement(result, McpJsonUtilities.DefaultOptions);

    private (LinkedInPageComments Comments, FakeHandler Http) Comments()
    {
        var handler = new FakeHandler();
        var clock = new FixedClock(Now);
        var connection = McpTestPage.Connected(_data,
            new LinkedInTokens("page-access", Now.AddDays(30), "page-refresh", Now.AddDays(300), Now.AddDays(-5)), clock);
        return (new LinkedInPageComments(new HttpClient(handler), connection, NullLogger<LinkedInPageComments>.Instance, clock), handler);
    }

    private static Func<HttpResponseMessage> Ok(string json) => () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) };

    private static (SiteOverview Sites, SiteId Id) ASite()
    {
        var id = SiteId.New();
        var site = Site.Create(id, "Canine", new Locale("en"));
        site.SetLinkedInSenders([
            new LinkedInSender("jimmy", "Jimmy Borch", "urn:li:person:Ab3"),
            new LinkedInSender("canine", "Canine Development", "urn:li:organization:141183954"),
        ]);
        var overview = new SiteOverview();
        long position = 0, version = 0;
        foreach (var @event in site.UncommittedEvents)
        {
            overview.Apply(new StoredEvent(++position, site.StreamId, ++version, @event.GetType().Name, @event, Meta));
        }

        return (overview, id);
    }

    // One update the site sent as the page, posted.
    private static LinkedInUpdateList PostedAsThePage(SiteId site)
    {
        var id = LinkedInUpdateId.New();
        var list = new LinkedInUpdateList();
        long version = 0;
        object[] events =
        [
            new LinkedInUpdateScheduled(id, site, "canine", "Move your people, do not remove them.\nSecond line.", [], At, At, "The essay: https://resourcecenter.canine.dev/"),
            new LinkedInUpdateAttempting("sha", At),
            new LinkedInUpdatePosted(Post, At),
        ];
        foreach (var @event in events)
        {
            list.Apply(new StoredEvent(version + 1, id.Stream, ++version, @event.GetType().Name, @event, Meta));
        }

        return list;
    }

    [Fact]
    public async Task List_reads_the_posts_the_site_sent_as_the_page_and_says_whether_the_page_replied()
    {
        var (sites, site) = ASite();
        var (comments, http) = Comments();
        http.Answers.Enqueue(Ok("""{"elements":[]}"""));
        http.Answers.Enqueue(Ok($$$"""{"elements":[{"actor":"urn:li:person:Ab3","actor~":{"localizedFirstName":"Ada","localizedLastName":"Example","localizedHeadline":"Head of engineering"},"commentUrn":"{{{Question}}}","created":{"time":1796202720000},"message":{"text":"Who decides when it is done?"},"commentsSummary":{"aggregatedTotalComments":1}}]}"""));
        http.Answers.Enqueue(Ok($$$"""{"elements":[{"actor":"urn:li:organization:141183954","commentUrn":"{{{Answer}}}","parentComment":"{{{Question}}}","created":{"time":1796205660000},"message":{"text":"A person does."}}]}"""));

        var json = Json(await ImprintAuthoringMcpTools.ListLinkedInComments(site.Compact, "canine", sites, PostedAsThePage(site), comments));

        Assert.True(json.GetProperty("ok").GetBoolean());
        Assert.Equal(3, http.Seen.Count);
        Assert.StartsWith("https://api.linkedin.com/rest/posts?author=urn%3Ali%3Aorganization%3A141183954&q=author&count=10&", http.Seen[0].Url, StringComparison.Ordinal);
        var post = Assert.Single(json.GetProperty("posts").EnumerateArray());
        Assert.Equal((Post, "Move your people, do not remove them."), (post.GetProperty("urn").GetString(), post.GetProperty("firstLine").GetString()));
        var comment = Assert.Single(post.GetProperty("comments").EnumerateArray());
        Assert.Equal((Question, "Ada Example", "Head of engineering", false, true),
            (comment.GetProperty("urn").GetString(), comment.GetProperty("author").GetProperty("name").GetString(),
             comment.GetProperty("author").GetProperty("headline").GetString(), comment.GetProperty("byPage").GetBoolean(),
             comment.GetProperty("pageReplied").GetBoolean()));
        var reply = Assert.Single(comment.GetProperty("replies").EnumerateArray());
        Assert.Equal((Answer, true, "Canine Development", "A person does."),
            (reply.GetProperty("urn").GetString(), reply.GetProperty("byPage").GetBoolean(),
             reply.GetProperty("author").GetProperty("name").GetString(), reply.GetProperty("text").GetString()));
    }

    [Theory]
    [InlineData("jimmy")]
    [InlineData("nobody")]
    public async Task A_sender_that_is_not_one_of_the_sites_pages_is_refused_and_LinkedIn_is_not_asked(string sender)
    {
        var (sites, site) = ASite();
        var (comments, http) = Comments();

        var listed = Json(await ImprintAuthoringMcpTools.ListLinkedInComments(site.Compact, sender, sites, new LinkedInUpdateList(), comments));
        var replied = Json(await ImprintAuthoringMcpTools.ReplyToLinkedInComment(site.Compact, sender, Post, Question, "A person does.", sites, comments));

        Assert.False(listed.GetProperty("ok").GetBoolean());
        Assert.False(replied.GetProperty("ok").GetBoolean());
        Assert.Empty(http.Seen);
    }

    [Theory]
    [InlineData(Question, Question, "A person does.")]
    [InlineData(Post, Post, "A person does.")]
    [InlineData(Post, Question, " ")]
    public async Task A_reply_needs_a_posts_urn_a_comments_urn_and_some_text_before_LinkedIn_is_asked(string postUrn, string commentUrn, string text)
    {
        var (sites, site) = ASite();
        var (comments, http) = Comments();

        var replied = Json(await ImprintAuthoringMcpTools.ReplyToLinkedInComment(site.Compact, "canine", postUrn, commentUrn, text, sites, comments));

        Assert.False(replied.GetProperty("ok").GetBoolean());
        Assert.Empty(http.Seen);
    }

    [Fact]
    public async Task A_reply_as_the_page_reads_back_the_urn_LinkedIn_gives()
    {
        var (sites, site) = ASite();
        var (comments, http) = Comments();
        http.Answers.Enqueue(() => new HttpResponseMessage(HttpStatusCode.Created) { Content = new StringContent($$$"""{"commentUrn":"{{{Answer}}}"}""") });

        var replied = Json(await ImprintAuthoringMcpTools.ReplyToLinkedInComment(site.Compact, "canine", Post, Question, "A person does.", sites, comments));

        Assert.Equal((true, "Posted", Answer),
            (replied.GetProperty("ok").GetBoolean(), replied.GetProperty("state").GetString(), replied.GetProperty("replyUrn").GetString()));
        var (method, url) = Assert.Single(http.Seen);
        Assert.Equal((HttpMethod.Post, "https://api.linkedin.com/rest/socialActions/" + LinkedInPageComments.Escape(Question) + "/comments"), (method, url));
    }
}
