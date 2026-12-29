using Imprint.Authoring.Domain;
using Imprint.Authoring.Domain.LinkedIn;
using Imprint.Authoring.Domain.LinkedIn.Events;
using Imprint.Authoring.Domain.Sites;
using Imprint.Authoring.Features.Assets;
using Imprint.Authoring.Features.Assets.UploadAsset;
using Imprint.Authoring.Features.LinkedIn;
using Imprint.Authoring.Features.LinkedInUpdates;
using Imprint.Authoring.Features.Pages;
using Imprint.Authoring.Features.Sites.SetSiteLinkedInSenders;
using Imprint.Authoring.Projections;
using Imprint.Authoring.Tests.Features.Pages;
using Imprint.EventSourcing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Imprint.Authoring.Tests.Features.LinkedInUpdates;

/// <summary>
/// A scheduled LinkedIn update goes out once, at its time, as its sender, with its images; one that is late by more
/// than two hours is held back as missed; an unknown result is never sent again on its own. LinkedIn is the fake.
/// </summary>
public sealed class LinkedInUpdateSchedulingTests
{
    private const string Person = "urn:li:person:Ab3";

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now.ToUniversalTime();
    }

    private sealed class FakeLinkedIn : ILinkedInUpdatePoster
    {
        public List<LinkedInUpdateRequest> Sent { get; } = [];
        public Queue<LinkedInSendResult> Answers { get; } = [];
        public List<LinkedInCommentRequest> Comments { get; } = [];
        public Queue<LinkedInSendResult> CommentAnswers { get; } = [];
        public HashSet<string> Connected { get; } = [Person];

        public bool IsConfiguredFor(string authorUrn) => Connected.Contains(authorUrn);

        public byte[]? Film { get; private set; }

        public Task<LinkedInSendResult> PostUpdateAsync(LinkedInUpdateRequest request, CancellationToken ct)
        {
            Sent.Add(request);
            if (request.Video is { } video)
            {
                // Read here: the poster owns the stream, and closes it once the update is sent.
                Film = new byte[video.Content.Length];
                video.Content.ReadExactly(Film);
            }

            return Task.FromResult(Answers.Count > 0
                ? Answers.Dequeue()
                : new LinkedInSendResult(LinkedInSendStatus.Posted, Urn: $"urn:li:share:{Sent.Count}"));
        }

        public Task<LinkedInSendResult> CommentAsync(LinkedInCommentRequest request, CancellationToken ct)
        {
            Comments.Add(request);
            return Task.FromResult(CommentAnswers.Count > 0
                ? CommentAnswers.Dequeue()
                : new LinkedInSendResult(LinkedInSendStatus.Posted, Urn: $"urn:li:comment:(urn:li:activity:1,{Comments.Count})"));
        }
    }

    private static AuthoringTestHost NewHost() =>
        new(services =>
        {
            services.AddSingleton<IWidgetCatalog>(new FakeWidgetCatalog());
            services.AddImprintAssetProcessing();
        });

    private static DueLinkedInUpdatePoster Poster(AuthoringTestHost host, FakeLinkedIn linkedIn, FixedClock clock) =>
        new(host.Dispatcher, host.Get<ProjectionEngine>(), host.Get<LinkedInUpdateList>(), host.Get<SiteOverview>(),
            host.Get<AssetLibrary>(), host.Get<IMediaStore>(), linkedIn,
            new LinkedInUpdateOptions(), NullLogger<DueLinkedInUpdatePoster>.Instance, clock);

    private static async Task<SiteId> ASite(AuthoringTestHost host)
    {
        var site = SiteId.New();
        await host.Ok(new Imprint.Authoring.Features.Sites.CreateBlog.CreateBlog(site, "Canine", "en"));
        await host.Ok(new SetSiteLinkedInSenders(site, [new LinkedInSender("jimmy", "Jimmy Borch", Person)]));
        return site;
    }

    private static async Task<AssetId> AnImage(AuthoringTestHost host)
    {
        var id = AssetId.New();
        await host.Ok(new UploadAsset(id, "p1.png", "image/png", 4, new MemoryStream([1, 2, 3, 4])));
        return id;
    }

    private static async Task<LinkedInUpdateId> AnUpdate(
        AuthoringTestHost host, SiteId site, DateTimeOffset publishAt, IReadOnlyList<LinkedInUpdateImage>? images = null)
    {
        var id = LinkedInUpdateId.New();
        await host.Ok(new ScheduleLinkedInUpdate(id, site, "jimmy", "Review cannot keep up.", images ?? [], publishAt));
        await host.CatchUp();
        return id;
    }

    [Fact]
    public async Task A_due_update_is_posted_once_as_its_sender_with_its_images()
    {
        await using var host = NewHost();
        var site = await ASite(host);
        var image = await AnImage(host);
        var at = DateTimeOffset.UtcNow.AddMinutes(5);
        var id = await AnUpdate(host, site, at, [new LinkedInUpdateImage(image, "A chart")]);
        var linkedIn = new FakeLinkedIn();
        var clock = new FixedClock(at.AddMinutes(1));

        await Poster(host, linkedIn, clock).PostDueAsync(CancellationToken.None);
        await Poster(host, linkedIn, clock).PostDueAsync(CancellationToken.None);

        var sent = Assert.Single(linkedIn.Sent);
        Assert.Equal((Person, "Review cannot keep up."), (sent.AuthorUrn, sent.Commentary));
        var picture = Assert.Single(sent.Images);
        Assert.Equal(("image/png", "A chart"), (picture.ContentType, picture.Alt));
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, picture.Content);
        await host.CatchUp();
        var row = host.Get<LinkedInUpdateList>().Get(id)!;
        Assert.Equal((LinkedInUpdateState.Posted, "urn:li:share:1"), (row.State, row.Urn));
    }

    [Fact]
    public async Task An_update_before_its_time_is_left_alone()
    {
        await using var host = NewHost();
        var site = await ASite(host);
        var at = DateTimeOffset.UtcNow.AddHours(1);
        await AnUpdate(host, site, at);
        var linkedIn = new FakeLinkedIn();

        await Poster(host, linkedIn, new FixedClock(at.AddMinutes(-1))).PostDueAsync(CancellationToken.None);

        Assert.Empty(linkedIn.Sent);
    }

    [Fact]
    public async Task An_update_more_than_two_hours_late_is_missed_not_sent()
    {
        await using var host = NewHost();
        var site = await ASite(host);
        var at = DateTimeOffset.UtcNow.AddMinutes(5);
        var id = await AnUpdate(host, site, at);
        var linkedIn = new FakeLinkedIn();

        await Poster(host, linkedIn, new FixedClock(at.AddHours(2).AddMinutes(1))).PostDueAsync(CancellationToken.None);

        Assert.Empty(linkedIn.Sent);
        await host.CatchUp();
        Assert.Equal(LinkedInUpdateState.Missed, host.Get<LinkedInUpdateList>().Get(id)!.State);
    }

    [Fact]
    public async Task An_unknown_result_is_never_sent_again_on_its_own()
    {
        await using var host = NewHost();
        var site = await ASite(host);
        var at = DateTimeOffset.UtcNow.AddMinutes(5);
        var id = await AnUpdate(host, site, at);
        var linkedIn = new FakeLinkedIn();
        linkedIn.Answers.Enqueue(new LinkedInSendResult(LinkedInSendStatus.Unknown, Reason: "timed out"));
        var clock = new FixedClock(at.AddMinutes(1));

        await Poster(host, linkedIn, clock).PostDueAsync(CancellationToken.None);
        clock.Now = at.AddMinutes(30);
        await Poster(host, linkedIn, clock).PostDueAsync(CancellationToken.None);

        Assert.Single(linkedIn.Sent);
        await host.CatchUp();
        Assert.Equal(LinkedInUpdateState.Unknown, host.Get<LinkedInUpdateList>().Get(id)!.State);
    }

    [Fact]
    public async Task A_sender_who_is_not_connected_gets_nothing_sent_and_the_update_is_missed_with_that_reason()
    {
        await using var host = NewHost();
        var site = await ASite(host);
        var at = DateTimeOffset.UtcNow.AddMinutes(5);
        var id = await AnUpdate(host, site, at);
        var linkedIn = new FakeLinkedIn();
        linkedIn.Connected.Clear();

        await Poster(host, linkedIn, new FixedClock(at.AddMinutes(1))).PostDueAsync(CancellationToken.None);
        Assert.Empty(linkedIn.Sent);
        await Poster(host, linkedIn, new FixedClock(at.AddHours(3))).PostDueAsync(CancellationToken.None);

        await host.CatchUp();
        var row = host.Get<LinkedInUpdateList>().Get(id)!;
        Assert.Equal(LinkedInUpdateState.Missed, row.State);
        Assert.Contains("not connected", row.Reason);
    }

    [Fact]
    public async Task A_cancelled_update_is_never_sent()
    {
        await using var host = NewHost();
        var site = await ASite(host);
        var at = DateTimeOffset.UtcNow.AddMinutes(5);
        var id = await AnUpdate(host, site, at);
        await host.Ok(new CancelLinkedInUpdate(id));
        await host.CatchUp();
        var linkedIn = new FakeLinkedIn();

        await Poster(host, linkedIn, new FixedClock(at.AddMinutes(1))).PostDueAsync(CancellationToken.None);

        Assert.Empty(linkedIn.Sent);
    }

    [Fact]
    public async Task Scheduling_as_a_sender_the_site_does_not_have_is_refused()
    {
        await using var host = NewHost();
        var site = await ASite(host);

        var error = await host.Fails(new ScheduleLinkedInUpdate(
            LinkedInUpdateId.New(), site, "someone", "Hi", [], DateTimeOffset.UtcNow.AddHours(1)));

        Assert.Contains("jimmy", error);
    }

    [Fact]
    public async Task Scheduling_an_image_that_is_not_in_the_library_is_refused()
    {
        await using var host = NewHost();
        var site = await ASite(host);

        var error = await host.Fails(new ScheduleLinkedInUpdate(
            LinkedInUpdateId.New(), site, "jimmy", "Hi", [new LinkedInUpdateImage(AssetId.New(), "x")], DateTimeOffset.UtcNow.AddHours(1)));

        Assert.Contains("not in the media library", error);
    }

    [Fact]
    public async Task An_edit_moves_the_time_and_a_person_can_resolve_an_unknown_result()
    {
        await using var host = NewHost();
        var site = await ASite(host);
        var at = DateTimeOffset.UtcNow.AddMinutes(5);
        var id = await AnUpdate(host, site, at);
        await host.Ok(new EditLinkedInUpdate(id, "jimmy", "Changed.", [], at.AddDays(1)));
        await host.CatchUp();
        Assert.Equal(("Changed.", at.AddDays(1)), (host.Get<LinkedInUpdateList>().Get(id)!.Text, host.Get<LinkedInUpdateList>().Get(id)!.PublishAt));

        var linkedIn = new FakeLinkedIn();
        linkedIn.Answers.Enqueue(new LinkedInSendResult(LinkedInSendStatus.Unknown, Reason: "timed out"));
        await Poster(host, linkedIn, new FixedClock(at.AddDays(1).AddMinutes(1))).PostDueAsync(CancellationToken.None);
        await host.Ok(new ResolveLinkedInUpdate(id, "urn:li:share:9"));
        await host.CatchUp();

        Assert.Equal((LinkedInUpdateState.Posted, "urn:li:share:9"),
            (host.Get<LinkedInUpdateList>().Get(id)!.State, host.Get<LinkedInUpdateList>().Get(id)!.Urn));
    }

    // ---- Page senders and first comments ------------------------------------------------------------------------

    private const string Page = "urn:li:organization:141183954";
    private const string Link = "Read it: https://canine.dev/assure/";

    private static async Task<SiteId> ASiteWithAPage(AuthoringTestHost host)
    {
        var site = SiteId.New();
        await host.Ok(new Imprint.Authoring.Features.Sites.CreateBlog.CreateBlog(site, "Canine", "en"));
        await host.Ok(new SetSiteLinkedInSenders(site,
            [new LinkedInSender("jimmy", "Jimmy Borch", Person), new LinkedInSender("canine", "Canine Development", Page)]));
        return site;
    }

    private static async Task<LinkedInUpdateId> AnUpdateAs(
        AuthoringTestHost host, SiteId site, string sender, DateTimeOffset publishAt, string? comment, IReadOnlyList<LinkedInUpdateImage>? images = null)
    {
        var id = LinkedInUpdateId.New();
        await host.Ok(new ScheduleLinkedInUpdate(id, site, sender, "Your AI says it's fixed.", images ?? [], publishAt, comment));
        await host.CatchUp();
        return id;
    }

    private static FakeLinkedIn WithPage()
    {
        var linkedIn = new FakeLinkedIn();
        linkedIn.Connected.Add(Page);
        return linkedIn;
    }

    [Fact]
    public async Task A_page_senders_update_goes_out_as_the_page_with_its_images()
    {
        await using var host = NewHost();
        var site = await ASiteWithAPage(host);
        var image = await AnImage(host);
        var at = DateTimeOffset.UtcNow.AddMinutes(5);
        var id = await AnUpdateAs(host, site, "canine", at, comment: null, [new LinkedInUpdateImage(image, "The Assure board")]);
        var linkedIn = WithPage();

        await Poster(host, linkedIn, new FixedClock(at.AddMinutes(1))).PostDueAsync(CancellationToken.None);

        var sent = Assert.Single(linkedIn.Sent);
        Assert.Equal((Page, "Your AI says it's fixed.", "The Assure board"), (sent.AuthorUrn, sent.Commentary, Assert.Single(sent.Images).Alt));
        Assert.Empty(linkedIn.Comments);
        await host.CatchUp();
        Assert.Equal(LinkedInUpdateState.Posted, host.Get<LinkedInUpdateList>().Get(id)!.State);
    }

    [Fact]
    public async Task The_first_comment_goes_out_right_after_its_post_as_the_same_sender_on_that_post()
    {
        await using var host = NewHost();
        var site = await ASiteWithAPage(host);
        var at = DateTimeOffset.UtcNow.AddMinutes(5);
        var id = await AnUpdateAs(host, site, "canine", at, Link);
        var linkedIn = WithPage();
        var clock = new FixedClock(at.AddMinutes(1));

        await Poster(host, linkedIn, clock).PostDueAsync(CancellationToken.None);
        await Poster(host, linkedIn, clock).PostDueAsync(CancellationToken.None);

        Assert.Single(linkedIn.Sent);
        var comment = Assert.Single(linkedIn.Comments);
        Assert.Equal((Page, "urn:li:share:1", Link), (comment.AuthorUrn, comment.PostUrn, comment.Text));
        await host.CatchUp();
        var row = host.Get<LinkedInUpdateList>().Get(id)!;
        Assert.Equal((LinkedInUpdateState.Posted, LinkedInUpdateCommentState.Posted, "urn:li:comment:(urn:li:activity:1,1)"),
            (row.State, row.CommentState!.Value, row.CommentUrn));
    }

    [Fact]
    public async Task A_refused_comment_leaves_the_post_posted_and_the_post_is_never_sent_again()
    {
        await using var host = NewHost();
        var site = await ASiteWithAPage(host);
        var at = DateTimeOffset.UtcNow.AddMinutes(5);
        var id = await AnUpdateAs(host, site, "canine", at, Link);
        var linkedIn = WithPage();
        linkedIn.CommentAnswers.Enqueue(new LinkedInSendResult(LinkedInSendStatus.Refused, Reason: "403: not enough permissions"));
        var clock = new FixedClock(at.AddMinutes(1));

        await Poster(host, linkedIn, clock).PostDueAsync(CancellationToken.None);
        clock.Now = at.AddMinutes(30);
        await Poster(host, linkedIn, clock).PostDueAsync(CancellationToken.None);

        Assert.Single(linkedIn.Sent);
        Assert.Single(linkedIn.Comments);
        await host.CatchUp();
        var row = host.Get<LinkedInUpdateList>().Get(id)!;
        Assert.Equal((LinkedInUpdateState.Posted, "urn:li:share:1", LinkedInUpdateCommentState.Failed), (row.State, row.Urn, row.CommentState!.Value));
        Assert.Contains("permissions", row.CommentReason);
        Assert.Null(row.Reason);
    }

    [Fact]
    public async Task A_comment_whose_result_is_unknown_is_never_sent_again_and_the_post_stays_posted()
    {
        await using var host = NewHost();
        var site = await ASiteWithAPage(host);
        var at = DateTimeOffset.UtcNow.AddMinutes(5);
        var id = await AnUpdateAs(host, site, "canine", at, Link);
        var linkedIn = WithPage();
        linkedIn.CommentAnswers.Enqueue(new LinkedInSendResult(LinkedInSendStatus.Unknown, Reason: "500: server error"));
        var clock = new FixedClock(at.AddMinutes(1));

        await Poster(host, linkedIn, clock).PostDueAsync(CancellationToken.None);
        clock.Now = at.AddMinutes(10);
        await Poster(host, linkedIn, clock).PostDueAsync(CancellationToken.None);

        Assert.Single(linkedIn.Sent);
        Assert.Single(linkedIn.Comments);
        await host.CatchUp();
        var row = host.Get<LinkedInUpdateList>().Get(id)!;
        Assert.Equal((LinkedInUpdateState.Posted, LinkedInUpdateCommentState.Unknown), (row.State, row.CommentState!.Value));
    }

    [Fact]
    public async Task A_comment_LinkedIn_asked_to_wait_is_sent_again_after_the_wait_and_the_post_is_not()
    {
        await using var host = NewHost();
        var site = await ASiteWithAPage(host);
        var at = DateTimeOffset.UtcNow.AddMinutes(5);
        var id = await AnUpdateAs(host, site, "canine", at, Link);
        var linkedIn = WithPage();
        linkedIn.CommentAnswers.Enqueue(new LinkedInSendResult(LinkedInSendStatus.Refused, Reason: "429: throttled", Retryable: true, RetryAfter: TimeSpan.FromMinutes(1)));
        var clock = new FixedClock(at.AddMinutes(1));

        await Poster(host, linkedIn, clock).PostDueAsync(CancellationToken.None);
        clock.Now = at.AddMinutes(1).AddSeconds(30);
        await Poster(host, linkedIn, clock).PostDueAsync(CancellationToken.None);
        Assert.Single(linkedIn.Comments);
        clock.Now = at.AddMinutes(3);
        await Poster(host, linkedIn, clock).PostDueAsync(CancellationToken.None);

        Assert.Single(linkedIn.Sent);
        Assert.Equal(2, linkedIn.Comments.Count);
        await host.CatchUp();
        Assert.Equal(LinkedInUpdateCommentState.Posted, host.Get<LinkedInUpdateList>().Get(id)!.CommentState);
    }

    // The post went out and was recorded, and the server stopped before its comment was tried.
    private static async Task PostedWithoutItsComment(AuthoringTestHost host, LinkedInUpdateId id, DateTimeOffset at)
    {
        await host.Ok(new StartLinkedInUpdate(id, "sha", at));
        await host.Ok(new RecordLinkedInUpdateOutcome(id, new LinkedInSendResult(LinkedInSendStatus.Posted, Urn: "urn:li:share:5"), at));
        await host.CatchUp();
    }

    [Fact]
    public async Task A_comment_left_waiting_by_a_restart_goes_out_while_its_post_is_recent()
    {
        await using var host = NewHost();
        var site = await ASiteWithAPage(host);
        var at = DateTimeOffset.UtcNow.AddMinutes(5);
        var id = await AnUpdateAs(host, site, "canine", at, Link);
        await PostedWithoutItsComment(host, id, at);
        var linkedIn = WithPage();

        await Poster(host, linkedIn, new FixedClock(at.AddMinutes(10))).PostDueAsync(CancellationToken.None);

        Assert.Empty(linkedIn.Sent);
        Assert.Equal("urn:li:share:5", Assert.Single(linkedIn.Comments).PostUrn);
    }

    [Fact]
    public async Task A_comment_still_waiting_two_hours_after_its_post_is_missed_not_sent()
    {
        await using var host = NewHost();
        var site = await ASiteWithAPage(host);
        var at = DateTimeOffset.UtcNow.AddMinutes(5);
        var id = await AnUpdateAs(host, site, "canine", at, Link);
        await PostedWithoutItsComment(host, id, at);
        var linkedIn = WithPage();

        await Poster(host, linkedIn, new FixedClock(at.AddHours(2).AddMinutes(1))).PostDueAsync(CancellationToken.None);

        Assert.Empty(linkedIn.Sent);
        Assert.Empty(linkedIn.Comments);
        await host.CatchUp();
        var row = host.Get<LinkedInUpdateList>().Get(id)!;
        Assert.Equal((LinkedInUpdateState.Posted, LinkedInUpdateCommentState.Missed), (row.State, row.CommentState!.Value));
        Assert.Contains("by hand", row.CommentReason);
    }

    [Fact]
    public async Task A_comment_whose_sender_lost_its_connection_waits_and_is_then_missed()
    {
        await using var host = NewHost();
        var site = await ASiteWithAPage(host);
        var at = DateTimeOffset.UtcNow.AddMinutes(5);
        var id = await AnUpdateAs(host, site, "canine", at, Link);
        await PostedWithoutItsComment(host, id, at);
        var offline = new FakeLinkedIn();

        await Poster(host, offline, new FixedClock(at.AddMinutes(10))).PostDueAsync(CancellationToken.None);
        await host.CatchUp();
        Assert.Equal(LinkedInUpdateCommentState.Waiting, host.Get<LinkedInUpdateList>().Get(id)!.CommentState);
        await Poster(host, offline, new FixedClock(at.AddHours(3))).PostDueAsync(CancellationToken.None);

        Assert.Empty(offline.Comments);
        await host.CatchUp();
        var row = host.Get<LinkedInUpdateList>().Get(id)!;
        Assert.Equal((LinkedInUpdateState.Posted, LinkedInUpdateCommentState.Missed), (row.State, row.CommentState!.Value));
        Assert.Contains("not connected", row.CommentReason);
    }

    [Fact]
    public async Task A_members_update_without_a_comment_is_one_post_and_no_comment_call()
    {
        await using var host = NewHost();
        var site = await ASiteWithAPage(host);
        var at = DateTimeOffset.UtcNow.AddMinutes(5);
        var id = await AnUpdateAs(host, site, "jimmy", at, comment: null);
        var linkedIn = WithPage();
        var clock = new FixedClock(at.AddMinutes(1));

        await Poster(host, linkedIn, clock).PostDueAsync(CancellationToken.None);
        clock.Now = at.AddMinutes(30);
        await Poster(host, linkedIn, clock).PostDueAsync(CancellationToken.None);

        var sent = Assert.Single(linkedIn.Sent);
        Assert.Equal(Person, sent.AuthorUrn);
        Assert.Empty(linkedIn.Comments);
        await host.CatchUp();
        var row = host.Get<LinkedInUpdateList>().Get(id)!;
        Assert.Equal((LinkedInUpdateState.Posted, (LinkedInUpdateCommentState?)null), (row.State, row.CommentState));
    }

    [Fact]
    public async Task After_a_person_resolves_an_unclear_post_as_posted_its_comment_goes_out()
    {
        await using var host = NewHost();
        var site = await ASiteWithAPage(host);
        var at = DateTimeOffset.UtcNow.AddMinutes(5);
        var id = await AnUpdateAs(host, site, "canine", at, Link);
        var linkedIn = WithPage();
        linkedIn.Answers.Enqueue(new LinkedInSendResult(LinkedInSendStatus.Unknown, Reason: "timed out"));
        var clock = new FixedClock(at.AddMinutes(1));

        await Poster(host, linkedIn, clock).PostDueAsync(CancellationToken.None);
        Assert.Empty(linkedIn.Comments);
        await host.Ok(new ResolveLinkedInUpdate(id, "urn:li:share:42"));
        await host.CatchUp();
        clock.Now = DateTimeOffset.UtcNow.AddMinutes(1);
        await Poster(host, linkedIn, clock).PostDueAsync(CancellationToken.None);

        Assert.Single(linkedIn.Sent);
        Assert.Equal("urn:li:share:42", Assert.Single(linkedIn.Comments).PostUrn);
    }

    private static async Task<AssetId> AFile(AuthoringTestHost host, string name, string contentType, int size)
    {
        var id = AssetId.New();
        var bytes = new byte[size];
        bytes[^1] = 7;
        await host.Ok(new UploadAsset(id, name, contentType, size, new MemoryStream(bytes)));
        return id;
    }

    private static Task<Result> ScheduleFilm(AuthoringTestHost host, LinkedInUpdateId id, SiteId site, AssetId film, DateTimeOffset at) =>
        host.Dispatcher.Dispatch(new ScheduleLinkedInUpdate(id, site, "jimmy", "Zero.", [], at, Video: new LinkedInUpdateVideo(film, "The film")));

    [Fact]
    public async Task A_due_update_with_a_video_hands_over_the_uploaded_file_and_its_title()
    {
        await using var host = NewHost();
        var site = await ASite(host);
        var film = await AFile(host, "film.mp4", "video/mp4", 80_000);
        var at = DateTimeOffset.UtcNow.AddMinutes(5);
        var id = LinkedInUpdateId.New();
        Assert.True((await ScheduleFilm(host, id, site, film, at)).Succeeded);
        var linkedIn = new FakeLinkedIn();

        await Poster(host, linkedIn, new FixedClock(at)).PostDueAsync(CancellationToken.None);

        var sent = Assert.Single(linkedIn.Sent);
        Assert.Equal(("The film", 0), (sent.Video!.Title, sent.Images.Count));
        Assert.Equal((80_000, 7), (linkedIn.Film!.Length, linkedIn.Film[^1]));
        await host.CatchUp();
        Assert.Equal(LinkedInUpdateState.Posted, host.Get<LinkedInUpdateList>().Get(id)!.State);
    }

    [Fact]
    public async Task What_was_sent_is_recorded_with_its_video_so_two_films_under_the_same_text_are_told_apart()
    {
        await using var host = NewHost();
        var site = await ASite(host);
        var at = DateTimeOffset.UtcNow.AddMinutes(5);
        var sent = new List<string>();
        foreach (var name in new[] { "one.mp4", "two.mp4" })
        {
            var id = LinkedInUpdateId.New();
            Assert.True((await ScheduleFilm(host, id, site, await AFile(host, name, "video/mp4", 80_000), at)).Succeeded);
            await Poster(host, new FakeLinkedIn(), new FixedClock(at)).PostDueAsync(CancellationToken.None);
            sent.Add(Assert.Single((await host.Store.ReadStream(id.Stream)).Select(e => e.Event).OfType<LinkedInUpdateAttempting>()).TextSha256);
        }

        Assert.NotEqual(sent[0], sent[1]);
    }

    [Theory]
    [InlineData("film.webm", "video/webm", 80_000, "MP4")]
    [InlineData("chart.png", "image/png", 80_000, "MP4")]
    [InlineData("blip.mp4", "video/mp4", 74_999, "75 KB")]
    public async Task A_file_linkedin_would_not_take_as_a_video_is_refused_when_it_is_planned(string name, string type, int size, string says)
    {
        await using var host = NewHost();
        var site = await ASite(host);
        var file = await AFile(host, name, type, size);

        var planned = await ScheduleFilm(host, LinkedInUpdateId.New(), site, file, DateTimeOffset.UtcNow.AddDays(1));

        Assert.False(planned.Succeeded);
        Assert.Contains(says, string.Join(" ", planned.Errors));
    }

    [Fact]
    public async Task A_video_that_is_not_in_the_library_is_refused_when_it_is_planned_and_when_it_is_edited()
    {
        await using var host = NewHost();
        var site = await ASite(host);
        var at = DateTimeOffset.UtcNow.AddDays(1);
        var gone = AssetId.New();

        Assert.Contains("not in the media library", string.Join(" ", (await ScheduleFilm(host, LinkedInUpdateId.New(), site, gone, at)).Errors));

        var id = await AnUpdate(host, site, at);
        var edited = await host.Dispatcher.Dispatch(new EditLinkedInUpdate(id, "jimmy", "Zero.", [], at, Video: new LinkedInUpdateVideo(gone, "The film")));
        Assert.Contains("not in the media library", string.Join(" ", edited.Errors));
    }

    [Fact]
    public async Task An_edit_puts_a_video_on_an_update_that_had_none()
    {
        await using var host = NewHost();
        var site = await ASite(host);
        var at = DateTimeOffset.UtcNow.AddDays(1);
        var film = await AFile(host, "film.mp4", "video/mp4", 80_000);
        var id = await AnUpdate(host, site, at);

        await host.Ok(new EditLinkedInUpdate(id, "jimmy", "Zero.", [], at, Video: new LinkedInUpdateVideo(film, "The film")));

        await host.CatchUp();
        Assert.Equal(new LinkedInUpdateVideo(film, "The film"), host.Get<LinkedInUpdateList>().Get(id)!.Video);
    }

    [Fact]
    public async Task A_video_deleted_after_the_plan_was_made_is_missed_and_nothing_is_sent()
    {
        await using var host = NewHost();
        var site = await ASite(host);
        var film = await AFile(host, "film.mp4", "video/mp4", 80_000);
        var at = DateTimeOffset.UtcNow.AddMinutes(5);
        var id = LinkedInUpdateId.New();
        Assert.True((await ScheduleFilm(host, id, site, film, at)).Succeeded);
        await host.Ok(new Imprint.Authoring.Features.Assets.DeleteAsset.DeleteAsset(film));
        var linkedIn = new FakeLinkedIn();

        await Poster(host, linkedIn, new FixedClock(at)).PostDueAsync(CancellationToken.None);

        Assert.Empty(linkedIn.Sent);
        await host.CatchUp();
        var row = host.Get<LinkedInUpdateList>().Get(id)!;
        Assert.Equal(LinkedInUpdateState.Missed, row.State);
        Assert.Contains("video", row.Reason);
    }

    // ---- Reposts ------------------------------------------------------------------------------------------------

    private static Task<Result> ScheduleRepost(
        AuthoringTestHost host, LinkedInUpdateId id, SiteId site, LinkedInUpdateId original, DateTimeOffset at) =>
        host.Dispatcher.Dispatch(new ScheduleLinkedInUpdate(id, site, "jimmy", "Our AI asks first.", [], at, RepostOf: original));

    private static async Task<(LinkedInUpdateId Original, LinkedInUpdateId Repost)> APagePostAndItsRepost(AuthoringTestHost host, DateTimeOffset at)
    {
        // The page and the person are senders of two sites, as they are in production.
        var original = await AnUpdateAs(host, await ASiteWithAPage(host), "canine", at, comment: null);
        var repost = LinkedInUpdateId.New();
        Assert.True((await ScheduleRepost(host, repost, await ASite(host), original, at.AddMinutes(15))).Succeeded);
        await host.CatchUp();
        return (original, repost);
    }

    [Fact]
    public async Task A_due_repost_goes_out_as_its_sender_on_the_post_the_original_became()
    {
        await using var host = NewHost();
        var at = DateTimeOffset.UtcNow.AddMinutes(5);
        var (_, repost) = await APagePostAndItsRepost(host, at);
        var linkedIn = WithPage();

        await Poster(host, linkedIn, new FixedClock(at.AddMinutes(1))).PostDueAsync(CancellationToken.None);
        await Poster(host, linkedIn, new FixedClock(at.AddMinutes(16))).PostDueAsync(CancellationToken.None);
        await Poster(host, linkedIn, new FixedClock(at.AddMinutes(17))).PostDueAsync(CancellationToken.None);

        Assert.Equal(
            [(Page, "Your AI says it's fixed.", null), (Person, "Our AI asks first.", "urn:li:share:1")],
            linkedIn.Sent.Select(s => (s.AuthorUrn, s.Commentary, s.RepostOf)));
        await host.CatchUp();
        Assert.Equal((LinkedInUpdateState.Posted, "urn:li:share:2"),
            (host.Get<LinkedInUpdateList>().Get(repost)!.State, host.Get<LinkedInUpdateList>().Get(repost)!.Urn));
    }

    [Fact]
    public async Task A_repost_waits_for_its_original_and_is_never_sent_as_a_post_without_it()
    {
        await using var host = NewHost();
        var at = DateTimeOffset.UtcNow.AddMinutes(5);
        var (original, repost) = await APagePostAndItsRepost(host, at);
        var linkedIn = WithPage();
        linkedIn.Answers.Enqueue(new LinkedInSendResult(LinkedInSendStatus.Unknown, Reason: "timeout"));

        await Poster(host, linkedIn, new FixedClock(at.AddMinutes(16))).PostDueAsync(CancellationToken.None);
        await host.CatchUp();
        Assert.Single(linkedIn.Sent);
        Assert.Equal(LinkedInUpdateState.Scheduled, host.Get<LinkedInUpdateList>().Get(repost)!.State);

        // A person finds the page's post on LinkedIn: the repost then goes out on it.
        await host.Ok(new ResolveLinkedInUpdate(original, "urn:li:share:77"));
        await host.CatchUp();
        await Poster(host, linkedIn, new FixedClock(at.AddMinutes(30))).PostDueAsync(CancellationToken.None);

        Assert.Equal("urn:li:share:77", linkedIn.Sent[1].RepostOf);
    }

    [Fact]
    public async Task A_repost_whose_original_never_went_out_is_missed_and_says_why()
    {
        await using var host = NewHost();
        var at = DateTimeOffset.UtcNow.AddMinutes(5);
        var (original, repost) = await APagePostAndItsRepost(host, at);
        await host.Ok(new CancelLinkedInUpdate(original));
        await host.CatchUp();
        var linkedIn = WithPage();

        await Poster(host, linkedIn, new FixedClock(at.AddMinutes(16))).PostDueAsync(CancellationToken.None);
        await Poster(host, linkedIn, new FixedClock(at.AddHours(3))).PostDueAsync(CancellationToken.None);

        Assert.Empty(linkedIn.Sent);
        await host.CatchUp();
        var row = host.Get<LinkedInUpdateList>().Get(repost)!;
        Assert.Equal(LinkedInUpdateState.Missed, row.State);
        Assert.Contains("reposts is cancelled", row.Reason);
    }

    [Fact]
    public async Task A_repost_that_could_not_work_is_refused_when_it_is_planned()
    {
        await using var host = NewHost();
        var at = DateTimeOffset.UtcNow.AddMinutes(30);
        var site = await ASiteWithAPage(host);
        var original = await AnUpdateAs(host, site, "canine", at, comment: null);

        var unknown = await ScheduleRepost(host, LinkedInUpdateId.New(), site, LinkedInUpdateId.New(), at.AddMinutes(15));
        var before = await ScheduleRepost(host, LinkedInUpdateId.New(), site, original, at.AddMinutes(-15));
        await host.Ok(new CancelLinkedInUpdate(original));
        await host.CatchUp();
        var cancelled = await ScheduleRepost(host, LinkedInUpdateId.New(), site, original, at.AddMinutes(15));

        Assert.Contains("no such update", Assert.Single(unknown.Errors));
        Assert.Contains("before the post it reposts", Assert.Single(before.Errors));
        Assert.Contains("cancelled", Assert.Single(cancelled.Errors));
    }

    [Fact]
    public async Task An_edit_can_make_an_update_a_repost()
    {
        await using var host = NewHost();
        var at = DateTimeOffset.UtcNow.AddMinutes(30);
        var original = await AnUpdateAs(host, await ASiteWithAPage(host), "canine", at, comment: null);
        var id = await AnUpdate(host, await ASite(host), at.AddMinutes(15));

        await host.Ok(new EditLinkedInUpdate(id, "jimmy", "Our AI asks first.", [], at.AddMinutes(15), RepostOf: original));
        await host.CatchUp();

        Assert.Equal(original, host.Get<LinkedInUpdateList>().Get(id)!.RepostOf);
    }
}
