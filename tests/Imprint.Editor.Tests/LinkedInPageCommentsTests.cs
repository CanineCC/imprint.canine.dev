using System.Net;
using Imprint.Authoring.Features.LinkedIn;
using Imprint.Editor.LinkedIn;
using Microsoft.Extensions.Logging.Abstractions;

namespace Imprint.Editor.Tests;

/// <summary>
/// The comments on a page's posts and a reply as the page, against a fake HTTP handler: nothing here reaches LinkedIn.
/// A read lists the page's posts, then each post's comments with their writers, then the replies under a comment
/// that has some; a reply goes under its comment as the page. What LinkedIn refuses is said, never guessed.
/// </summary>
public sealed class LinkedInPageCommentsTests : IDisposable
{
    private const string Page = "urn:li:organization:141183954";
    private const string Post = "urn:li:share:7533809887307558915";
    private const string FirstComment = "urn:li:comment:(urn:li:activity:7533809888821485570,7533809891375796224)";
    private const string Question = "urn:li:comment:(urn:li:activity:7533809888821485570,7533900000000000000)";
    private const string Answer = "urn:li:comment:(urn:li:activity:7533809888821485570,7533900000000000001)";
    private const string EncodedQuestion = "urn%3Ali%3Acomment%3A%28urn%3Ali%3Aactivity%3A7533809888821485570%2C7533900000000000000%29";
    private const string Writers = "&projection=(elements*(*,actor~(localizedFirstName,localizedLastName,localizedHeadline,vanityName,localizedName)))";

    // 2 Dec 2026: the post at 08:30 UTC, the first comment five seconds later, the question at 09:12, the answer at 10:01.
    private const long PostedAt = 1796200200000;
    private const long FirstCommentAt = 1796200205000;
    private const long QuestionAt = 1796202720000;
    private const long AnswerAt = 1796205660000;

    private static readonly DateTimeOffset Now = new(2026, 12, 2, 15, 0, 0, TimeSpan.Zero);

    private static readonly LinkedInOptions PageApp = new()
    {
        ClientId = "page-client", ClientSecret = "page-secret", Version = "202610", PublicOrigin = "https://imprint.example.com",
        ApiBase = "https://pages.test", OAuthBase = "https://page-oauth.test",
    };

    private static readonly LinkedInKnownPost Sent = new(Post, DateTimeOffset.FromUnixTimeMilliseconds(PostedAt), "Move your people, do not remove them.");

    private static readonly string ThePost =
        $$$"""{"id":"{{{Post}}}","publishedAt":{{{PostedAt}}},"lifecycleState":"PUBLISHED","commentary":"Move your people \\(not remove them\\) {hashtag|\\#|AI}\nSecond line."}""";

    private static readonly string PagesFirstComment =
        $$$"""{"actor":"{{{Page}}}","commentUrn":"{{{FirstComment}}}","created":{"time":{{{FirstCommentAt}}}},"message":{"text":"The essay: https://resourcecenter.canine.dev/"},"commentsSummary":{"aggregatedTotalComments":0,"totalFirstLevelComments":0}}""";

    private static readonly string PagesAnswer =
        $$$"""{"actor":"{{{Page}}}","commentUrn":"{{{Answer}}}","parentComment":"{{{Question}}}","created":{"time":{{{AnswerAt}}}},"message":{"text":"A person does."}}""";

    // What LinkedIn adds about a member who wrote a comment, when it adds it.
    private const string AdaAdded =
        """ "actor~":{"localizedFirstName":"Ada","localizedLastName":"Example","localizedHeadline":"Head of engineering","vanityName":"ada-example"},""";

    private readonly string _data = Path.Combine(Path.GetTempPath(), $"imprint-linkedin-comments-{Guid.NewGuid():N}");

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
        public List<(HttpMethod Method, string Url, string? Authorization, string? RestLiMethod, string Body)> Seen { get; } = [];
        public Queue<Func<HttpResponseMessage>> Answers { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Seen.Add((request.Method, request.RequestUri!.OriginalString, request.Headers.Authorization?.ToString(),
                request.Headers.TryGetValues("X-RestLi-Method", out var method) ? string.Join(",", method) : null,
                request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct)));
            return Answers.Dequeue()();
        }
    }

    private (LinkedInPageComments Comments, FakeHandler Http) Client(bool connected = true)
    {
        var handler = new FakeHandler();
        var http = new HttpClient(handler);
        var clock = new FixedClock(Now);
        var store = new LinkedInTokenStore(_data);
        if (connected)
        {
            store.Write(new LinkedInTokens("page-access", Now.AddDays(30), "page-refresh", Now.AddDays(300), Now.AddDays(-5)));
        }

        var connection = new LinkedInPageConnection(http, PageApp, store, NullLogger.Instance, clock);
        return (new LinkedInPageComments(http, connection, NullLogger<LinkedInPageComments>.Instance, clock), handler);
    }

    private static Func<HttpResponseMessage> Ok(string json) => () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) };

    private static Func<HttpResponseMessage> Status(HttpStatusCode code) => () =>
        new HttpResponseMessage(code) { Content = new StringContent("""{"message":"Not enough permissions to access this resource"}""") };

    private static string Elements(params string[] elements) => $$$"""{"elements":[{{{string.Join(",", elements)}}}]}""";

    private static string AQuestion(string added, int replies) =>
        $$$"""{"actor":"urn:li:person:Ab3",{{{added}}}"commentUrn":"{{{Question}}}","created":{"time":{{{QuestionAt}}}},"message":{"text":"Who decides when it is done?"},"commentsSummary":{"aggregatedTotalComments":{{{replies}}},"totalFirstLevelComments":{{{replies}}}}}""";

    [Fact]
    public async Task A_read_lists_the_pages_posts_then_each_comment_with_its_writer_and_the_replies_under_it()
    {
        var (comments, http) = Client();
        http.Answers.Enqueue(Ok(Elements(ThePost)));
        // A member's question (one reply) and the page's first comment (no replies, so none are asked for).
        http.Answers.Enqueue(Ok(Elements(AQuestion(AdaAdded, 1), PagesFirstComment)));
        http.Answers.Enqueue(Ok(Elements(PagesAnswer)));

        var read = await comments.ReadAsync(Page, "Canine Development", [Sent], 10, CancellationToken.None);

        Assert.True(read.Ok);
        Assert.Empty(read.Notes);
        Assert.Equal(3, http.Seen.Count);
        Assert.All(http.Seen, seen => Assert.Equal((HttpMethod.Get, "Bearer page-access"), (seen.Method, seen.Authorization)));
        Assert.Equal(("https://pages.test/rest/posts?author=urn%3Ali%3Aorganization%3A141183954&q=author&count=10&sortBy=CREATED", "FINDER"),
            (http.Seen[0].Url, http.Seen[0].RestLiMethod));
        Assert.Equal("https://pages.test/rest/socialActions/urn%3Ali%3Ashare%3A7533809887307558915/comments?start=0&count=50" + Writers, http.Seen[1].Url);
        Assert.Equal($"https://pages.test/rest/socialActions/{EncodedQuestion}/comments?start=0&count=50" + Writers, http.Seen[2].Url);

        var post = Assert.Single(read.Posts);
        Assert.Equal(Post, post.Urn);
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(PostedAt), post.CreatedAt);
        Assert.Equal("Move your people (not remove them) #AI", post.FirstLine);
        Assert.Null(post.Problem);
        Assert.Equal([FirstComment, Question], post.Comments.Select(c => c.Urn));

        var first = post.Comments[0];
        Assert.True(first.ByPage);
        Assert.Equal("Canine Development", first.Author.Name);
        Assert.Empty(first.Replies);

        var question = post.Comments[1];
        Assert.Equal(new LinkedInCommentAuthor("urn:li:person:Ab3", "Ada Example", "Head of engineering", "https://www.linkedin.com/in/ada-example/"),
            question.Author);
        Assert.False(question.ByPage);
        Assert.Equal("Who decides when it is done?", question.Text);
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(QuestionAt), question.CreatedAt);
        var answer = Assert.Single(question.Replies);
        Assert.Equal((Answer, true, "Canine Development", "A person does."), (answer.Urn, answer.ByPage, answer.Author.Name, answer.Text));
    }

    [Fact]
    public async Task When_LinkedIn_will_not_add_the_writers_the_comments_are_read_without_them_and_each_writer_is_looked_up()
    {
        var (comments, http) = Client();
        http.Answers.Enqueue(Ok(Elements()));
        http.Answers.Enqueue(Status(HttpStatusCode.BadRequest));
        http.Answers.Enqueue(Ok(Elements(AQuestion(string.Empty, 0))));
        http.Answers.Enqueue(Ok("""{"localizedFirstName":"Ada","localizedLastName":"Example","localizedHeadline":"Head of engineering","vanityName":"ada-example"}"""));

        var read = await comments.ReadAsync(Page, "Canine Development", [Sent], 10, CancellationToken.None);

        Assert.True(read.Ok);
        Assert.Equal(4, http.Seen.Count);
        Assert.EndsWith(Writers, http.Seen[1].Url, StringComparison.Ordinal);
        Assert.Equal("https://pages.test/rest/socialActions/urn%3Ali%3Ashare%3A7533809887307558915/comments?start=0&count=50", http.Seen[2].Url);
        Assert.Equal("https://pages.test/rest/people/(id:Ab3)", http.Seen[3].Url);
        Assert.Contains(read.Notes, note => note.Contains("looked up", StringComparison.Ordinal));

        // A post LinkedIn did not list is read from what the site sent.
        var post = Assert.Single(read.Posts);
        Assert.Equal((Post, "Move your people, do not remove them."), (post.Urn, post.FirstLine));
        var question = Assert.Single(post.Comments);
        Assert.Equal(("Ada Example", "Head of engineering"), (question.Author.Name, question.Author.Headline));
    }

    [Fact]
    public async Task A_page_whose_connection_may_not_read_comments_is_told_to_connect_the_page_again()
    {
        var (comments, http) = Client();
        http.Answers.Enqueue(Status(HttpStatusCode.Forbidden));
        http.Answers.Enqueue(Status(HttpStatusCode.Forbidden));
        http.Answers.Enqueue(Status(HttpStatusCode.Forbidden));

        var read = await comments.ReadAsync(Page, "Canine Development", [Sent], 10, CancellationToken.None);

        Assert.False(read.Ok);
        Assert.Contains("connects the page again", read.Reason, StringComparison.Ordinal);
        Assert.Contains("403", read.Reason, StringComparison.Ordinal);
        Assert.Empty(read.Posts);
        Assert.Equal(3, http.Seen.Count);
    }

    [Fact]
    public async Task A_page_that_is_not_connected_is_refused_and_nothing_is_asked()
    {
        var (comments, http) = Client(connected: false);

        var read = await comments.ReadAsync(Page, "Canine Development", [Sent], 10, CancellationToken.None);
        var reply = await comments.ReplyAsync(Page, Post, Question, "A person does.", CancellationToken.None);

        Assert.False(read.Ok);
        Assert.Contains("page is not connected", read.Reason, StringComparison.Ordinal);
        Assert.Equal(LinkedInSendStatus.Refused, reply.Status);
        Assert.Empty(http.Seen);
    }

    [Fact]
    public async Task A_reply_goes_under_its_comment_as_the_page_in_plain_text_and_reads_back_its_urn()
    {
        var (comments, http) = Client();
        http.Answers.Enqueue(() =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.Created) { Content = new StringContent($$$"""{"commentUrn":"{{{Answer}}}"}""") };
            response.Headers.Add("x-restli-id", "7533900000000000001");
            return response;
        });

        var result = await comments.ReplyAsync(Page, Post, Question, "  A person does (and signs).  ", CancellationToken.None);

        Assert.Equal((LinkedInSendStatus.Posted, Answer), (result.Status, result.Urn));
        var (method, url, authorization, _, body) = Assert.Single(http.Seen);
        Assert.Equal((HttpMethod.Post, $"https://pages.test/rest/socialActions/{EncodedQuestion}/comments", "Bearer page-access"),
            (method, url, authorization));
        Assert.Equal(
            $$$"""{"actor":"{{{Page}}}","object":"{{{Post}}}","parentComment":"{{{Question}}}","message":{"text":"A person does (and signs)."}}""",
            body);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task An_empty_or_too_long_reply_is_refused_before_anything_is_sent(string text)
    {
        var (comments, http) = Client();

        var empty = await comments.ReplyAsync(Page, Post, Question, text, CancellationToken.None);
        var tooLong = await comments.ReplyAsync(Page, Post, Question, new string('a', LinkedInPageComments.MaxReplyLength + 1), CancellationToken.None);

        Assert.Equal((LinkedInSendStatus.Refused, LinkedInSendStatus.Refused), (empty.Status, tooLong.Status));
        Assert.Empty(http.Seen);
    }

    [Fact]
    public void A_comments_urn_is_escaped_whole_so_its_parentheses_and_comma_are_not_read_as_syntax() =>
        Assert.Equal(EncodedQuestion, LinkedInPageComments.Escape(Question));
}
