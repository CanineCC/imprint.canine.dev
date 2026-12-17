using Imprint.Authoring.Domain;
using Imprint.Authoring.Domain.Posts;
using Imprint.Authoring.Features.Pages;
using Imprint.Authoring.Features.Posts.ApprovePostReview;
using Imprint.Authoring.Features.Posts.ChangePostBody;
using Imprint.Authoring.Features.Posts.ChangePostTitle;
using Imprint.Authoring.Features.Posts.CreatePost;
using Imprint.Authoring.Features.Posts.HoldPost;
using Imprint.Authoring.Features.Posts.PublishPost;
using Imprint.Authoring.Features.Posts.RequestPostChanges;
using Imprint.Authoring.Features.Posts.SchedulePost;
using Imprint.Authoring.Features.Posts.SubmitPostForReview;
using Imprint.Authoring.Features.Sites.SetSiteReviewer;
using Imprint.Authoring.Projections;
using Imprint.Authoring.Tests.Features.Pages;
using Imprint.EventSourcing;
using Microsoft.Extensions.DependencyInjection;

namespace Imprint.Authoring.Tests.Features.Posts;

/// <summary>
/// The half of the review workflow that is a SITE policy rather than a post's own state: a site
/// with a named reviewer publishes only what that reviewer cleared, and a site with nobody named
/// publishes exactly as it always did. That second sentence is the one that matters most — this
/// change must be invisible to every site that does not opt into it.
/// </summary>
public sealed class PostReviewSliceTests
{
    private const string En = "en";
    private const string Body = "# Hello\n\nProse worth clearing.\n";
    private static readonly DateTimeOffset September = new(2026, 9, 1, 7, 0, 0, TimeSpan.FromHours(2));

    [Fact]
    public async Task A_site_with_no_reviewer_publishes_directly_exactly_as_before()
    {
        await using var host = NewHost();
        var (site, id) = await NewPost(host);

        await host.Ok(new PublishPost(id, En));
        await host.CatchUp();

        Assert.Equal(PostStatus.Published, host.Get<PostList>().Get(id)!.Status);
    }

    [Fact]
    public async Task A_reviewed_site_refuses_a_direct_publish_and_names_the_reviewer()
    {
        await using var host = NewHost();
        var (site, id) = await NewPost(host);
        await host.Ok(new SetSiteReviewer(site, "Lasse", "lasse@example.com"));
        await host.CatchUp();

        var error = await host.Fails(new PublishPost(id, En));

        Assert.Contains("Lasse", error, StringComparison.Ordinal);
        Assert.Equal(PostStatus.Draft, host.Get<PostList>().Get(id)!.Status);
    }

    [Fact]
    public async Task Submit_then_approve_lets_it_publish()
    {
        await using var host = NewHost();
        var (site, id) = await NewPost(host);
        await host.Ok(new SetSiteReviewer(site, "Lasse", "lasse@example.com"));

        await host.Ok(new SubmitPostForReview(id, En, September, "Cleared with legal."));
        await host.CatchUp();
        Assert.Equal(PostStatus.InReview, host.Get<PostList>().Get(id)!.Status);

        // The reviewer moves the date, which is the point of them holding it.
        await host.Ok(new ApprovePostReview(id, September.AddDays(1)));
        await host.CatchUp();
        var approved = host.Get<PostList>().Get(id)!;
        Assert.Equal(September.AddDays(1), approved.PublishAt);

        await host.Ok(new PublishPost(id, En));
        await host.CatchUp();
        Assert.Equal(PostStatus.Published, host.Get<PostList>().Get(id)!.Status);
    }

    // Approval is a person's signature: the event's actor is the login that cleared the words.
    // Anything holding a service identity (the authoring API key, the MCP server, an agent) can
    // prepare and submit a post, but cannot approve it, or the signature would document nothing.
    [Theory]
    [InlineData("service:authoring-api")]
    [InlineData("service:authoring-mcp")]
    public async Task A_service_identity_cannot_approve(string service)
    {
        await using var host = NewHost();
        var (site, id) = await NewPost(host);
        await host.Ok(new SetSiteReviewer(site, "Lasse", "lasse@example.com"));
        await host.Ok(new SubmitPostForReview(id, En, September, null));

        var metadata = host.Get<EventMetadataProvider>();
        var person = metadata.ActorSource;
        metadata.ActorSource = () => service;
        string error;
        try
        {
            error = await host.Fails(new ApprovePostReview(id, September));
        }
        finally
        {
            metadata.ActorSource = person;
        }

        await host.CatchUp();
        Assert.Contains("signed in", error, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(PostStatus.InReview, host.Get<PostList>().Get(id)!.Status);
    }

    // The signature is the point of approving: the login that approved, and a revision and hash
    // anyone can recompute from the log. An edit withdraws it with the approval.
    [Fact]
    public async Task Approving_signs_the_post_with_the_person_and_the_hash_of_its_words()
    {
        await using var host = NewHost();
        var (site, id) = await NewPost(host);
        await host.Ok(new SetSiteReviewer(site, "Lasse", "lasse@example.com"));
        await host.Ok(new SubmitPostForReview(id, En, September, null));

        var metadata = host.Get<EventMetadataProvider>();
        var person = metadata.ActorSource;
        metadata.ActorSource = () => "lasse@example.com";
        try
        {
            await host.Ok(new ApprovePostReview(id, September));
        }
        finally
        {
            metadata.ActorSource = person;
        }

        await host.CatchUp();
        var signed = host.Get<PostList>().Get(id)!.Signature!;
        Assert.Equal("lasse@example.com", signed.SignedBy);
        Assert.Equal(1, signed.Revision);
        Assert.Equal(Post.BodySha256(Imprint.Authoring.Domain.LocalizedText.Of(new Locale(En), Body)), signed.Sha256);

        await host.Ok(new ChangePostBody(id, En, "# Hello\n\nWords nobody signed.\n"));
        await host.CatchUp();
        Assert.Null(host.Get<PostList>().Get(id)!.Signature);
    }

    // The scheduler must not even try a held post: a due date passing while it is held is not a
    // failed publish to retry and log every tick, it is a decision to wait.
    [Fact]
    public async Task A_held_post_is_never_due_and_is_due_again_once_lifted()
    {
        await using var host = NewHost();
        var (_, id) = await NewPost(host);
        await host.Ok(new SchedulePost(id, September));
        await host.Ok(new HoldPost(id, "Figures wait for WP-40."));
        await host.CatchUp();

        var held = host.Get<PostList>().Get(id)!;
        Assert.Equal("Figures wait for WP-40.", held.Hold);
        Assert.False(held.IsDueAt(September.AddDays(1), siteRequiresReview: false));
        Assert.Contains("Figures wait for WP-40.", await host.Fails(new PublishPost(id, En)), StringComparison.Ordinal);

        await host.Ok(new HoldPost(id, null));
        await host.CatchUp();
        Assert.True(host.Get<PostList>().Get(id)!.IsDueAt(September.AddDays(1), siteRequiresReview: false));
    }

    [Fact]
    public async Task Submitting_where_nobody_is_named_is_refused_with_a_way_out()
    {
        await using var host = NewHost();
        var (_, id) = await NewPost(host);

        var error = await host.Fails(new SubmitPostForReview(id, En, September, null));

        Assert.Contains("no reviewer configured", error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Sent_back_the_post_returns_to_the_author_with_the_reason()
    {
        await using var host = NewHost();
        var (site, id) = await NewPost(host);
        await host.Ok(new SetSiteReviewer(site, "Lasse", "lasse@example.com"));
        await host.Ok(new SubmitPostForReview(id, En, September, null));

        await host.Ok(new RequestPostChanges(id, "Names a customer we cannot name."));
        await host.CatchUp();

        var post = host.Get<PostList>().Get(id)!;
        Assert.Equal(PostStatus.ChangesRequested, post.Status);
        Assert.Equal("Names a customer we cannot name.", post.ReviewNote);

        // …and it still cannot go out on its own.
        Assert.Contains("Lasse", await host.Fails(new PublishPost(id, En)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_edit_after_approval_sends_it_back_to_the_reviewer()
    {
        await using var host = NewHost();
        var (site, id) = await NewPost(host);
        await host.Ok(new SetSiteReviewer(site, "Lasse", "lasse@example.com"));
        await host.Ok(new SubmitPostForReview(id, En, September, null));
        await host.Ok(new ApprovePostReview(id, September));

        await host.Ok(new ChangePostBody(id, En, "# Hello\n\nSomething the reviewer never saw.\n"));
        await host.CatchUp();

        Assert.Equal(PostReview.None, host.Get<PostList>().Get(id)!.Review);
        Assert.Contains("Lasse", await host.Fails(new PublishPost(id, En)), StringComparison.Ordinal);
    }

    // --------------------------------------------------------------- scheduling

    [Fact]
    public async Task A_future_date_makes_a_post_scheduled_and_a_past_one_due()
    {
        await using var host = NewHost();
        var (_, id) = await NewPost(host);

        await host.Ok(new SchedulePost(id, September));
        await host.CatchUp();

        var post = host.Get<PostList>().Get(id)!;
        Assert.Equal(PostStatus.Scheduled, post.StatusAt(September.AddDays(-1)));
        Assert.False(post.IsDueAt(September.AddDays(-1), siteRequiresReview: false));
        Assert.True(post.IsDueAt(September.AddMinutes(1), siteRequiresReview: false));
    }

    [Fact]
    public async Task A_scheduled_post_on_a_reviewed_site_is_not_due_until_it_is_approved()
    {
        // The clock does not overrule the reviewer: this is the rule that stops "schedule it and
        // it goes out anyway" from being a way around the gate.
        await using var host = NewHost();
        var (site, id) = await NewPost(host);
        await host.Ok(new SetSiteReviewer(site, "Lasse", "lasse@example.com"));
        await host.Ok(new SchedulePost(id, September));
        await host.CatchUp();

        Assert.False(host.Get<PostList>().Get(id)!.IsDueAt(September.AddMinutes(1), siteRequiresReview: true));

        await host.Ok(new SubmitPostForReview(id, En, September, null));
        await host.Ok(new ApprovePostReview(id, September));
        await host.CatchUp();

        Assert.True(host.Get<PostList>().Get(id)!.IsDueAt(September.AddMinutes(1), siteRequiresReview: true));
    }

    [Fact]
    public async Task Clearing_the_date_leaves_an_approved_post_waiting_rather_than_publishing_it()
    {
        await using var host = NewHost();
        var (site, id) = await NewPost(host);
        await host.Ok(new SetSiteReviewer(site, "Lasse", "lasse@example.com"));
        await host.Ok(new SubmitPostForReview(id, En, September, null));

        // "Approved, timing to be decided" — a real answer, and nothing must act on it.
        await host.Ok(new ApprovePostReview(id, null));
        await host.CatchUp();

        var post = host.Get<PostList>().Get(id)!;
        Assert.Equal(PostStatus.Approved, post.Status);
        Assert.False(post.IsDueAt(September.AddYears(1), siteRequiresReview: true));
    }

    [Fact]
    public async Task A_post_approved_with_a_later_go_live_time_is_never_published_before_it()
    {
        // Incident 2026-12-17: two posts approved to go live "tomorrow" were live within a minute. Whatever
        // the editor's date box did, the store must not let an approved post out before its approved time:
        // not by the Publish command, and not by the scheduler.
        await using var host = NewHost();
        var (site, id) = await NewPost(host);
        await host.Ok(new SetSiteReviewer(site, "Lasse", "lasse@example.com"));
        var tomorrow = DateTimeOffset.UtcNow.AddDays(1);

        await host.Ok(new SubmitPostForReview(id, En, null, null));
        await host.Ok(new ApprovePostReview(id, tomorrow));
        await host.CatchUp();

        var error = await host.Fails(new PublishPost(id, En));
        await host.CatchUp();

        Assert.Contains("approved to go live", error, StringComparison.Ordinal);
        var post = host.Get<PostList>().Get(id)!;
        Assert.Null(post.PublishedAt);
        Assert.Equal(tomorrow, post.PublishAt);
        Assert.Equal(PostStatus.Scheduled, post.StatusAt(DateTimeOffset.UtcNow, siteRequiresReview: true));
        Assert.False(post.IsDueAt(DateTimeOffset.UtcNow, siteRequiresReview: true));
        Assert.True(post.IsDueAt(tomorrow.AddSeconds(1), siteRequiresReview: true));

        // Moving the time is the way to publish sooner: a recorded decision, after which it may go.
        await host.Ok(new SchedulePost(id, DateTimeOffset.UtcNow.AddMinutes(-1)));
        await host.Ok(new PublishPost(id, En));
        await host.CatchUp();
        Assert.NotNull(host.Get<PostList>().Get(id)!.PublishedAt);
    }

    // ------------------------------------------------------- live posts, edited

    // Owner, 2026-12-17: a live post whose words were edited showed "Send for review", which then failed
    // ("already live"), while Publish let the edited words out with no review at all. Sign-off is on words:
    // the changes go through the reviewer and the live version stays as it is until they are published.
    [Fact]
    public async Task Changed_words_on_a_live_post_go_through_review_while_the_live_version_stays()
    {
        await using var host = NewHost();
        var (site, id) = await NewPost(host);
        await host.Ok(new PublishPost(id, En));
        await host.Ok(new SetSiteReviewer(site, "Lasse", "lasse@example.com"));
        await host.CatchUp();
        var firstLive = host.Get<PublishedPosts>().Get(id)!;

        await host.Ok(new ChangePostBody(id, En, Edited));
        await host.Ok(new SubmitPostForReview(id, En, null, null));
        await host.CatchUp();

        // The live version is untouched while the reviewer has the changes.
        Assert.Same(firstLive, host.Get<PublishedPosts>().Get(id));
        Assert.Equal(PostReview.Pending, host.Get<PostList>().Get(id)!.Review);
        Assert.Contains("Lasse", await host.Fails(new PublishPost(id, En)), StringComparison.Ordinal);

        await host.Ok(new ApprovePostReview(id, null));
        await host.CatchUp();
        Assert.Same(firstLive, host.Get<PublishedPosts>().Get(id));

        await host.Ok(new PublishPost(id, En));
        await host.CatchUp();
        var republished = host.Get<PublishedPosts>().Get(id)!;
        Assert.Equal(Sha(Edited), republished.Sha256);
        Assert.Equal(2, republished.Version);
        Assert.Equal(firstLive.PublishedAt, republished.PublishedAt);
        Assert.Equal(PostStatus.Published, host.Get<PostList>().Get(id)!.StatusAt(DateTimeOffset.UtcNow, true));
    }

    [Fact]
    public async Task A_reviewed_site_refuses_to_republish_changed_words_nobody_approved()
    {
        await using var host = NewHost();
        var (site, id) = await NewPost(host);
        await host.Ok(new PublishPost(id, En));
        await host.Ok(new SetSiteReviewer(site, "Lasse", "lasse@example.com"));
        await host.Ok(new ChangePostBody(id, En, Edited));
        await host.CatchUp();

        var error = await host.Fails(new PublishPost(id, En));
        await host.CatchUp();

        Assert.Contains("Lasse", error, StringComparison.Ordinal);
        Assert.Equal(Sha(Body), host.Get<PublishedPosts>().Get(id)!.Sha256);
    }

    [Fact]
    public async Task Republishing_a_live_post_whose_words_did_not_change_needs_no_review()
    {
        await using var host = NewHost();
        var (site, id) = await NewPost(host);
        await host.Ok(new PublishPost(id, En));
        await host.Ok(new SetSiteReviewer(site, "Lasse", "lasse@example.com"));
        await host.Ok(new ChangePostTitle(id, En, "Hello again"));

        await host.Ok(new PublishPost(id, En));
    }

    [Fact]
    public async Task Words_edited_after_live_changes_were_approved_are_refused_until_approved_again()
    {
        await using var host = NewHost();
        var (site, id) = await NewPost(host);
        await host.Ok(new PublishPost(id, En));
        await host.Ok(new SetSiteReviewer(site, "Lasse", "lasse@example.com"));
        await host.Ok(new ChangePostBody(id, En, Edited));
        await host.Ok(new SubmitPostForReview(id, En, null, null));
        await host.Ok(new ApprovePostReview(id, null));

        await host.Ok(new ChangePostBody(id, En, "# Hello\n\nA sentence the reviewer never saw.\n"));
        await host.CatchUp();

        Assert.Contains("Lasse", await host.Fails(new PublishPost(id, En)), StringComparison.Ordinal);
        Assert.False(host.Get<PostList>().Get(id)!.IsDueAt(DateTimeOffset.UtcNow.AddDays(1), siteRequiresReview: true));
    }

    [Fact]
    public async Task Live_changes_approved_for_a_time_go_out_by_themselves_then_and_not_before()
    {
        await using var host = NewHost();
        var (site, id) = await NewPost(host);
        await host.Ok(new PublishPost(id, En));
        await host.Ok(new SetSiteReviewer(site, "Lasse", "lasse@example.com"));
        await host.Ok(new ChangePostBody(id, En, Edited));
        await host.Ok(new SubmitPostForReview(id, En, null, null));
        await host.CatchUp();
        Assert.False(host.Get<PostList>().Get(id)!.IsDueAt(DateTimeOffset.UtcNow.AddDays(2), siteRequiresReview: true));

        var tomorrow = DateTimeOffset.UtcNow.AddDays(1);
        await host.Ok(new ApprovePostReview(id, tomorrow));
        await host.CatchUp();

        Assert.Contains("approved to go live", await host.Fails(new PublishPost(id, En)), StringComparison.Ordinal);
        var post = host.Get<PostList>().Get(id)!;
        Assert.False(post.IsDueAt(DateTimeOffset.UtcNow, siteRequiresReview: true));
        Assert.True(post.IsDueAt(tomorrow.AddSeconds(1), siteRequiresReview: true));

        // Once published, the changes are live and nothing is due any more: the scheduler must not
        // republish a live post every pass.
        await host.Ok(new SchedulePost(id, DateTimeOffset.UtcNow.AddMinutes(-1)));
        await host.Ok(new PublishPost(id, En));
        await host.CatchUp();
        Assert.False(host.Get<PostList>().Get(id)!.IsDueAt(tomorrow.AddSeconds(1), siteRequiresReview: true));
        Assert.Equal(Sha(Edited), host.Get<PublishedPosts>().Get(id)!.Sha256);
    }

    private const string Edited = "# Hello\n\nProse worth clearing, edited after it went live.\n";

    private static string Sha(string markdown) =>
        Post.BodySha256(Imprint.Authoring.Domain.LocalizedText.Of(new Locale(En), markdown));

    private static AuthoringTestHost NewHost() =>
        new(services => services.AddSingleton<IWidgetCatalog>(new FakeWidgetCatalog()));

    private static async Task<(SiteId Site, PostId Id)> NewPost(AuthoringTestHost host)
    {
        var site = await host.CreateTestSite();
        var id = PostId.New();
        await host.Ok(new CreatePost(id, site, "Hello world", "hello-world", En));
        await host.Ok(new ChangePostBody(id, En, Body));
        await host.CatchUp();
        return (site, id);
    }
}
