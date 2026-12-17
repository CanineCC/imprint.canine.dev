using Imprint.Authoring.Domain;
using Imprint.Authoring.Domain.Pages;
using Imprint.Authoring.Domain.Posts;
using Imprint.Authoring.Domain.Posts.Events;
using Imprint.EventSourcing;

namespace Imprint.Authoring.Projections;

public enum PostStatus
{
    /// <summary>Never published, or withdrawn.</summary>
    Draft,

    /// <summary>With the reviewer, waiting for an answer.</summary>
    InReview,

    /// <summary>The reviewer sent it back with a reason.</summary>
    ChangesRequested,

    /// <summary>Cleared, but with no date — "yes, but not yet".</summary>
    Approved,

    /// <summary>Cleared with a date in the future: waiting for its moment, not for a person.</summary>
    Scheduled,

    /// <summary>Published and unchanged since.</summary>
    Published,

    /// <summary>Published, but edited since — the live post is behind the draft.</summary>
    Modified,
}

/// <summary>
/// Who approved which words: the login on the approval event, when, and the body revision and sha256
/// it covers. <paramref name="Revision"/> and <paramref name="Sha256"/> are null on approvals recorded
/// before approvals were signed (2026-10-25); the signer and the time are known for every approval.
/// </summary>
public sealed record PostSignature(
    string SignedBy, DateTimeOffset SignedAt, int? Revision, string? Sha256, string? ControlNotesSha256 = null);

/// <summary>One post as the editor index and the published blog index both see it.</summary>
/// <param name="PublishedAt">When it first went live; null while it is a draft. This is the
/// instant the listing sorts by and a reader cites — deliberately not <paramref name="UpdatedAt"/>,
/// which moves every time somebody fixes a typo.</param>
/// <param name="LiveSha256">The sha256 of the words that are live (<see cref="Post.BodySha256"/>); null while it is
/// not live, or when it went out before versions were recorded.</param>
/// <param name="ApprovedChangesWaiting">A live post whose changed words a reviewer approved and that are not live
/// yet: they go out when published, or by themselves at the approved time.</param>
public sealed record PostSummary(
    PostId Id,
    SiteId SiteId,
    Slug Slug,
    LocalizedText Title,
    DateTimeOffset? PublishedAt,
    long Version,
    long? PublishedVersion,
    DateTimeOffset UpdatedAt,
    PostReview Review = PostReview.None,
    DateTimeOffset? PublishAt = null,
    string? ReviewNote = null,
    PostSignature? Signature = null,
    string? Hold = null,
    string? Kind = null,
    IReadOnlyList<string>? Products = null,
    string? LinkedInText = null,
    string? LinkedInSender = null,
    string? LiveSha256 = null,
    bool ApprovedChangesWaiting = false)
{
    /// <summary>The products the article is about, in canonical order; empty, never null, when none is named.</summary>
    public IReadOnlyList<string> Products { get; init; } = Products ?? [];

    /// <summary>
    /// One word for where the post stands. Live beats everything — a published post that is
    /// waiting on a re-review is still on the internet, and saying "In review" about it would be
    /// a lie a reader could disprove. Below that, the review states come before the scheduling
    /// ones, because a post waiting on a PERSON is not waiting on a clock.
    ///
    /// <para><paramref name="siteRequiresReview"/> is why this takes the site's policy: a future
    /// date on a site that reviews is a PROPOSAL, and calling it "Scheduled" would promise the
    /// author something no clock will deliver — nothing publishes it until a person says so.</para>
    /// </summary>
    public PostStatus StatusAt(DateTimeOffset now, bool siteRequiresReview = false) => (PublishedVersion, Review) switch
    {
        (null, PostReview.Pending) => PostStatus.InReview,
        (null, PostReview.ChangesRequested) => PostStatus.ChangesRequested,
        (null, PostReview.Approved) when PublishAt is { } at && at > now => PostStatus.Scheduled,
        (null, PostReview.Approved) => PostStatus.Approved,
        (null, _) when !siteRequiresReview && PublishAt is { } future && future > now => PostStatus.Scheduled,
        (null, _) => PostStatus.Draft,
        (var published, _) when Version > published => PostStatus.Modified,
        _ => PostStatus.Published,
    };

    /// <summary>The status now, on a site that does not review. For callers with no clock or policy to offer.</summary>
    public PostStatus Status => StatusAt(DateTimeOffset.UtcNow);

    public bool IsLive => PublishedAt is not null;

    /// <summary>Ready to go out on its own, with no further human step — what the scheduler looks for. A live
    /// post is due only with approved changes waiting (ApprovedChangesWaiting): its words
    /// already out are never republished on a timer.</summary>
    public bool IsDueAt(DateTimeOffset now, bool siteRequiresReview) =>
        (!IsLive || ApprovedChangesWaiting)
        && PublishAt is { } at
        && at <= now
        && Hold is null
        && (!siteRequiresReview || Review is PostReview.Approved);
}

/// <summary>
/// The blog's list read model: the editor's index, the published index behind the listing page
/// and the feed, and the slug-uniqueness oracle for the slices (an accepted eventual-consistency
/// race — docs/architecture.md §Consistency).
/// </summary>
public sealed class PostList : ReadModel
{
    private sealed record Entry(
        SiteId SiteId,
        Slug Slug,
        LocalizedText Title,
        DateTimeOffset? PublishedAt,
        long Version,
        long? PublishedVersion,
        DateTimeOffset UpdatedAt,
        PostReview Review = PostReview.None,
        DateTimeOffset? PublishAt = null,
        string? ReviewNote = null,
        PostSignature? Signature = null,
        string? Hold = null,
        string? Kind = null,
        IReadOnlyList<string>? Products = null,
        string? LinkedInText = null,
        string? LinkedInSender = null,
        string? LiveSha256 = null,
        bool ApprovedChangesWaiting = false);

    private readonly Dictionary<PostId, Entry> _posts = [];

    /// <summary>Every post of a site, newest publication first, drafts after (they have no date yet).</summary>
    public IReadOnlyList<PostSummary> All(SiteId site) =>
        Ordered(_posts.Where(pair => pair.Value.SiteId == site).Select(pair => Summarize(pair.Key, pair.Value)));

    /// <summary>Only what a reader may see — what the listing page and the feed render.</summary>
    public IReadOnlyList<PostSummary> Published(SiteId site) =>
        [.. All(site).Where(post => post.IsLive)];

    public PostSummary? Get(PostId id) =>
        _posts.TryGetValue(id, out var entry) ? Summarize(id, entry) : null;

    /// <summary>Whether a slug is already used <em>within the given site</em> — slugs are unique
    /// per site, not globally.</summary>
    public bool SlugTaken(SiteId site, Slug slug, PostId? except = null) =>
        _posts.Any(pair => pair.Value.SiteId == site && pair.Value.Slug == slug && pair.Key != except);

    public override void Apply(StoredEvent @event)
    {
        if (@event.Event is PostCreated created)
        {
            Slug.TryCreate(created.Slug, out var slug, out _);
            _posts[created.PostId] = new Entry(
                created.SiteId,
                slug,
                LocalizedText.Of(created.InitialLocale, created.Title),
                PublishedAt: null,
                Version: @event.StreamVersion,
                PublishedVersion: null,
                @event.Metadata.TimestampUtc);
            NotifyChanged();
            return;
        }

        if (StreamIds.IdOf(@event.StreamId, "post-") is not { } guid)
        {
            return;
        }

        var id = PostId.From(guid);
        if (!_posts.TryGetValue(id, out var entry))
        {
            return;
        }

        if (@event.Event is PostDeleted)
        {
            // Dropped from the model entirely rather than flagged: everything that reads this
            // is a list of posts somebody may open or a reader may see, and a deleted post is
            // neither. Its stream is still in the log if it must ever be recovered.
            _posts.Remove(id);
            NotifyChanged();
            return;
        }

        var liveWasCurrent = entry.PublishedVersion is { } live && live == entry.Version;
        entry = entry with { Version = @event.StreamVersion, UpdatedAt = @event.Metadata.TimestampUtc };
        entry = @event.Event switch
        {
            PostSlugChanged changed when Slug.TryCreate(changed.Slug, out var slug, out _) => entry with { Slug = slug },
            PostTitleChanged changed => entry with { Title = entry.Title.With(changed.Locale, changed.Title) },
            // PublishedVersion is the stream position of the publish event itself, so "any event
            // after it" is what makes the post Modified.
            // The VERSION advances (that is what clears "Modified" after a re-publish) but the
            // DATE keeps its first value — the same first-wins rule the aggregate folds by, and
            // it has to be repeated here because a projection folds the log, not the aggregate.
            PostPublished published => entry with
            {
                PublishedAt = entry.PublishedAt ?? published.PublishedAt,
                PublishedVersion = @event.StreamVersion,
                LiveSha256 = published.Sha256,
                ApprovedChangesWaiting = false,
            },
            PostUnpublished => entry with
            {
                PublishedAt = null, PublishedVersion = null, LiveSha256 = null, ApprovedChangesWaiting = false,
            },
            // Any edit leaves approved changes no longer what the draft holds: the approval's hash covers the
            // words it saw, so the changes are not due until they are approved again.
            PostBodyChanged => entry with { ApprovedChangesWaiting = false },
            PostPublishDateSet dated => entry with { PublishAt = dated.PublishAt },
            PostSubmittedForReview submitted => entry with
            {
                Review = PostReview.Pending,
                PublishAt = submitted.ProposedPublishAt,
                ReviewNote = submitted.Note,
                Signature = null,
                ApprovedChangesWaiting = false,
            },
            // The signer is the event's actor: the projection, not the aggregate, sees metadata. A signature on a
            // live article whose words are current (Post.SignPublished) changes nothing that is live, so it does
            // not make the article Modified.
            // Approved words on a live post that are not the live words are changes waiting to go out (see
            // IsDueAt); a signature over the live words themselves is not.
            PostReviewApproved approved => entry with
            {
                PublishedVersion = liveWasCurrent ? @event.StreamVersion : entry.PublishedVersion,
                ApprovedChangesWaiting = entry.PublishedAt is not null && approved.Sha256 is { } signed
                    && signed != entry.LiveSha256,
                Review = PostReview.Approved,
                PublishAt = approved.PublishAt,
                ReviewNote = null,
                Signature = new PostSignature(
                    @event.Metadata.Actor, @event.Metadata.TimestampUtc, approved.Revision, approved.Sha256,
                    approved.ControlNotesSha256),
            },
            PostChangesRequested sentBack => entry with
            {
                Review = PostReview.ChangesRequested,
                ReviewNote = sentBack.Reason,
                Signature = null,
                ApprovedChangesWaiting = false,
            },
            PostApprovalLapsed => entry with { Review = PostReview.None, Signature = null, ApprovedChangesWaiting = false },
            PostHoldSet held => entry with { Hold = held.Reason },
            PostClassified classified => entry with { Kind = classified.Kind, Products = classified.Products },
            PostLinkedInChanged linkedIn => entry with { LinkedInText = linkedIn.Text, LinkedInSender = linkedIn.Sender },
            _ => entry,
        };

        _posts[id] = entry;
        NotifyChanged();
    }

    public override void Reset() => _posts.Clear();

    private static IReadOnlyList<PostSummary> Ordered(IEnumerable<PostSummary> summaries) =>
    [
        .. summaries
            .OrderByDescending(post => post.PublishedAt ?? DateTimeOffset.MaxValue)
            .ThenBy(post => post.Slug.Value, StringComparer.Ordinal),
    ];

    private static PostSummary Summarize(PostId id, Entry entry) =>
        new(id, entry.SiteId, entry.Slug, entry.Title, entry.PublishedAt, entry.Version, entry.PublishedVersion,
            entry.UpdatedAt, entry.Review, entry.PublishAt, entry.ReviewNote, entry.Signature, entry.Hold,
            entry.Kind, entry.Products ?? [], entry.LinkedInText, entry.LinkedInSender, entry.LiveSha256,
            entry.ApprovedChangesWaiting);
}
