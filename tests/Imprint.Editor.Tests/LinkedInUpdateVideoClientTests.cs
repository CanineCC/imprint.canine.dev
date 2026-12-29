using System.Net;
using System.Text.Json.Nodes;
using Imprint.Authoring.Features.LinkedIn;
using Imprint.Authoring.Features.LinkedInUpdates;
using Imprint.Editor.LinkedIn;
using Microsoft.Extensions.Logging.Abstractions;

namespace Imprint.Editor.Tests;

/// <summary>
/// An update with a video through LinkedIn's Videos API, against a fake HTTP handler: the file goes up in the parts
/// LinkedIn asks for, the parts are joined by the ids LinkedIn gave them, and the post is made once LinkedIn has the
/// video ready. Until the post is made nothing is on LinkedIn, so every failure before it is a refusal that says so.
/// </summary>
public sealed class LinkedInUpdateVideoClientTests : IDisposable
{
    private const string Person = "urn:li:person:Ab3";
    private const string Video = "urn:li:video:C5F10";
    private static readonly LinkedInOptions App = LinkedInOptions.ForMembers(new()
    {
        ClientId = "client", ClientSecret = "secret", Version = "202610", PublicOrigin = "https://imprint.example.com",
        ApiBase = "https://api.test", OAuthBase = "https://oauth.test",
    });

    private readonly string _data = Path.Combine(Path.GetTempPath(), $"imprint-linkedin-video-{Guid.NewGuid():N}");
    private readonly SkippingClock _clock = new();
    private readonly FakeHandler _http = new();

    public void Dispose()
    {
        if (Directory.Exists(_data))
        {
            Directory.Delete(_data, recursive: true);
        }
    }

    /// <summary>A wait is over at once, and the clock has moved by it.</summary>
    private sealed class SkippingClock : TimeProvider
    {
        private DateTimeOffset _now = Start;
        public static DateTimeOffset Start { get; } = new(2027, 2, 4, 6, 45, 0, TimeSpan.Zero);
        public TimeSpan Waited => _now - Start;
        public override DateTimeOffset GetUtcNow() => _now;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            _now += dueTime;
            ThreadPool.QueueUserWorkItem(_ => callback(state));
            return new Done();
        }

        private sealed class Done : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period) => true;
            public void Dispose() { }
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }

    private sealed class FakeHandler : HttpMessageHandler
    {
        public List<(string Method, string Url, string? Type, string? Version, byte[] Body)> Seen { get; } = [];
        public Queue<Func<HttpResponseMessage>> Answers { get; } = [];

        /// <summary>The answer once the queue is empty.</summary>
        public Func<HttpResponseMessage>? Then { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Seen.Add((request.Method.Method, request.RequestUri!.AbsoluteUri, request.Content?.Headers.ContentType?.MediaType,
                request.Headers.TryGetValues("Linkedin-Version", out var v) ? v.Single() : null,
                request.Content is null ? [] : await request.Content.ReadAsByteArrayAsync(ct)));
            return Answers.TryDequeue(out var answer) ? answer() : Then!();
        }
    }

    private async Task<LinkedInSendResult> Post(byte[] film, params Func<HttpResponseMessage>[] answers)
    {
        var store = new LinkedInMemberTokenStore(_data);
        store.Write(new LinkedInMember(Person, "Jimmy Borch",
            new LinkedInTokens("access", SkippingClock.Start.AddDays(30), null, null, SkippingClock.Start.AddDays(-1))));
        foreach (var answer in answers)
        {
            _http.Answers.Enqueue(answer);
        }

        var client = new LinkedInUpdateClient(new HttpClient(_http), App, store, NullLogger<LinkedInUpdateClient>.Instance, _clock);
        return await client.PostUpdateAsync(
            new LinkedInUpdateRequest(Person, "Zero. #AI", [], new LinkedInUpdateVideoFile(new MemoryStream(film), "The film")), CancellationToken.None);
    }

    private static Func<HttpResponseMessage> Answer(HttpStatusCode code, string body = "{}") =>
        () => new HttpResponseMessage(code) { Content = new StringContent(body) };

    /// <summary>Two parts, of four bytes and of the rest: LinkedIn decides how the file is cut.</summary>
    private static readonly Func<HttpResponseMessage> TwoParts = Answer(HttpStatusCode.OK,
        $$$"""{"value":{"video":"{{{Video}}}","uploadToken":"token-1","uploadInstructions":[{"uploadUrl":"https://upload.test/1","firstByte":0,"lastByte":3},{"uploadUrl":"https://upload.test/2","firstByte":4,"lastByte":6}]}}""");

    // LinkedIn's ETags are paths without the quotes the HTTP standard asks for; some are quoted. Both are taken as they are named.
    private static Func<HttpResponseMessage> Stored(string etag) => () =>
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("") };
        Assert.True(response.Headers.TryAddWithoutValidation("ETag", etag));
        return response;
    };

    private static Func<HttpResponseMessage> Status(string status, string more = "") =>
        Answer(HttpStatusCode.OK, $$"""{"id":"{{Video}}","status":"{{status}}"{{more}}}""");

    private static readonly Func<HttpResponseMessage> Created = () =>
    {
        var response = new HttpResponseMessage(HttpStatusCode.Created) { Content = new StringContent("") };
        response.Headers.Add("x-restli-id", "urn:li:ugcPost:77");
        return response;
    };

    private static readonly byte[] Film = [10, 11, 12, 13, 14, 15, 16];

    private JsonNode Body(int request) => JsonNode.Parse(_http.Seen[request].Body)!;

    private bool AnythingPosted => _http.Seen.Any(r => r.Url.EndsWith("/rest/posts", StringComparison.Ordinal));

    [Fact]
    public async Task The_film_goes_up_in_linkedins_parts_and_the_post_carries_it_with_its_title()
    {
        var result = await Post(Film, TwoParts, Stored("/ambry-video/signedId/AQ-1.bin"), Stored("\"e4383924\""),
            Answer(HttpStatusCode.OK), Status("AVAILABLE"), Created);

        Assert.Equal((LinkedInSendStatus.Posted, "urn:li:ugcPost:77"), (result.Status, result.Urn));
        Assert.Equal(
            [
                ("POST", "https://api.test/rest/videos?action=initializeUpload"), ("PUT", "https://upload.test/1"), ("PUT", "https://upload.test/2"),
                ("POST", "https://api.test/rest/videos?action=finalizeUpload"), ("GET", "https://api.test/rest/videos/urn%3Ali%3Avideo%3AC5F10"),
                ("POST", "https://api.test/rest/posts"),
            ],
            _http.Seen.Select(r => (r.Method, r.Url)));

        var asked = Body(0)["initializeUploadRequest"]!;
        Assert.Equal((Person, 7L), (asked["owner"]!.GetValue<string>(), asked["fileSizeBytes"]!.GetValue<long>()));
        Assert.Equal((false, false), (asked["uploadCaptions"]!.GetValue<bool>(), asked["uploadThumbnail"]!.GetValue<bool>()));
        Assert.Equal(new byte[] { 10, 11, 12, 13 }, _http.Seen[1].Body);
        Assert.Equal(new byte[] { 14, 15, 16 }, _http.Seen[2].Body);
        Assert.Equal("application/octet-stream", _http.Seen[1].Type);

        var joined = Body(3)["finalizeUploadRequest"]!;
        Assert.Equal((Video, "token-1"), (joined["video"]!.GetValue<string>(), joined["uploadToken"]!.GetValue<string>()));
        Assert.Equal(["/ambry-video/signedId/AQ-1.bin", "e4383924"], joined["uploadedPartIds"]!.AsArray().Select(p => p!.GetValue<string>()));
        Assert.Equal("202610", _http.Seen[4].Version);

        var media = Body(5)["content"]!["media"]!.AsObject();
        Assert.Equal((Video, "The film"), (media["id"]!.GetValue<string>(), media["title"]!.GetValue<string>()));
        Assert.Equal(["id", "title"], media.Select(p => p.Key));
        Assert.Equal(@"Zero. {hashtag|\#|AI}", Body(5)["commentary"]!.GetValue<string>());
    }

    [Fact]
    public async Task The_post_waits_while_linkedin_prepares_the_video()
    {
        var result = await Post(Film, TwoParts, Stored("a"), Stored("b"), Answer(HttpStatusCode.OK),
            Status("PROCESSING"), Answer(HttpStatusCode.ServiceUnavailable), Status("PROCESSING"), Status("AVAILABLE"), Created);

        Assert.Equal(LinkedInSendStatus.Posted, result.Status);
        Assert.InRange(_clock.Waited, TimeSpan.FromSeconds(3), TimeSpan.FromMinutes(1));
    }

    [Fact]
    public async Task A_video_linkedin_could_not_read_is_refused_for_good_with_linkedins_reason()
    {
        var result = await Post(Film, TwoParts, Stored("a"), Stored("b"), Answer(HttpStatusCode.OK),
            Status("PROCESSING_FAILED", ",\"processingFailureReason\":\"unsupported codec\""));

        Assert.Equal((LinkedInSendStatus.Refused, false), (result.Status, result.Retryable));
        Assert.Contains("unsupported codec", result.Reason);
        Assert.False(AnythingPosted);
    }

    [Fact]
    public async Task A_video_that_is_never_ready_is_given_up_after_a_while_and_tried_again_later()
    {
        _http.Then = Status("PROCESSING");

        var result = await Post(Film, TwoParts, Stored("a"), Stored("b"), Answer(HttpStatusCode.OK));

        Assert.Equal((LinkedInSendStatus.Refused, true), (result.Status, result.Retryable));
        Assert.True(result.RetryAfter > TimeSpan.Zero);
        Assert.InRange(_clock.Waited, TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(20));
        Assert.False(AnythingPosted);
    }

    [Fact]
    public async Task Where_linkedin_does_not_let_the_sender_ask_about_the_video_the_post_is_made_and_linkedin_shows_it_when_ready()
    {
        var result = await Post(Film, TwoParts, Stored("a"), Stored("b"), Answer(HttpStatusCode.OK), Answer(HttpStatusCode.Forbidden), Created);

        Assert.Equal(LinkedInSendStatus.Posted, result.Status);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, false)]
    [InlineData(HttpStatusCode.TooManyRequests, true)]
    [InlineData(HttpStatusCode.InternalServerError, true)]
    public async Task A_part_that_does_not_go_up_means_nothing_was_posted(HttpStatusCode code, bool again)
    {
        var result = await Post(Film, TwoParts, Stored("a"), Answer(code));

        Assert.Equal((LinkedInSendStatus.Refused, again), (result.Status, result.Retryable));
        Assert.Contains("nothing was posted", result.Reason);
        Assert.Equal(3, _http.Seen.Count);
    }

    [Fact]
    public async Task A_connection_lost_during_the_upload_is_tried_again_because_nothing_was_posted()
    {
        var result = await Post(Film, TwoParts, Stored("a"), () => throw new HttpRequestException("connection reset"));

        Assert.Equal((LinkedInSendStatus.Refused, true), (result.Status, result.Retryable));
        Assert.True(result.RetryAfter > TimeSpan.Zero);
    }

    [Fact]
    public async Task A_connection_lost_on_the_post_itself_is_left_unknown_as_for_any_update() =>
        await Assert.ThrowsAsync<HttpRequestException>(() => Post(Film, TwoParts, Stored("a"), Stored("b"), Answer(HttpStatusCode.OK),
            Status("AVAILABLE"), () => throw new HttpRequestException("connection reset")));

    [Fact]
    public async Task An_answer_that_does_not_cover_the_whole_file_is_refused_before_anything_is_joined()
    {
        var result = await Post([.. Film, 17], TwoParts);

        Assert.Equal(LinkedInSendStatus.Refused, result.Status);
        Assert.Single(_http.Seen);
    }
}
