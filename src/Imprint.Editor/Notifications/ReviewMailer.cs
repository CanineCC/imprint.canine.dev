using Imprint.Authoring.Domain.Posts;
using Imprint.Authoring.Domain.Sites;
using Imprint.Authoring.Projections;
using Imprint.EventSourcing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Imprint.Editor.Notifications;

/// <summary>
/// Tells the reviewers that something is waiting for them, and reminds them until one of them answers
/// (<see cref="ReviewNoticeSchedule"/>). Driven by the event log rather than by the button that was pressed, so
/// a submission made through the authoring API or a script sends the same mail as one made in the editor.
///
/// <para>What has been delivered is kept in <see cref="ReviewNoticeLedger"/>, never assumed: a mail the relay
/// refused is tried again, and a restart neither loses a notice nor repeats one. The first run ever finds no
/// ledger, and takes the submissions already in the log as told when they were made.</para>
/// </summary>
public sealed class ReviewMailer(
    ProjectionEngine projections,
    PostReviewQueue queue,
    PostList posts,
    SiteOverview sites,
    SmtpRelay relay,
    ReviewNoticeLedger ledger,
    IConfiguration configuration,
    TimeProvider clock,
    ILogger<ReviewMailer> logger) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(15);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval);
        while (await SafeWait(timer, stoppingToken))
        {
            try
            {
                await projections.CatchUp(stoppingToken);
                await Notify(stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Review notification pass failed; retrying at the next tick.");
            }
        }
    }

    private static async Task<bool> SafeWait(PeriodicTimer timer, CancellationToken ct)
    {
        try
        {
            return await timer.WaitForNextTickAsync(ct);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    /// <summary>One pass over every post that waits for a reviewer.</summary>
    internal async Task Notify(CancellationToken ct)
    {
        if (!relay.Configured)
        {
            return; // nothing can be told, so nothing is recorded as told
        }

        var waiting = Waiting();
        if (!ledger.Exists)
        {
            ledger.Write(waiting.ToDictionary(
                item => item.Post.Id.Compact,
                item => new ReviewNotice(item.Request.Position, [item.Request.At])));
            logger.LogInformation("Review notices start with {Count} post(s) already waiting.", waiting.Count);
            return;
        }

        var notices = ledger.Read();
        foreach (var (site, post, request) in waiting)
        {
            var key = post.Id.Compact;
            var now = clock.GetUtcNow();
            var known = notices.GetValueOrDefault(key);
            var due = ReviewNoticeSchedule.DueAt(now, request.Position, known);
            if (due is ReviewNoticeDue.Nothing)
            {
                continue;
            }

            // Every reviewer: any one of them may answer, so each has to know it is waiting.
            var title = post.Title.Resolve(site.DefaultLocale, site.DefaultLocale);
            var delivered = await relay.Send(
                [.. site.Reviewers.Select(r => r.Email)],
                $"[{site.Name}] {(due is ReviewNoticeDue.Reminder ? "Still waiting for review" : "Review requested")}: {title}",
                Body(request, post, title, site.Name, due),
                replyTo: request.SubmittedBy.Contains('@') ? request.SubmittedBy : null,
                ct);

            var before = known?.Submission == request.Position ? known : new ReviewNotice(request.Position, []);
            notices[key] = delivered
                ? before with { Delivered = [.. before.Delivered, now], FailedAt = null }
                : before with { FailedAt = now };
            // After each mail, not after the pass: a restart half way must not repeat the ones that went out.
            ledger.Write(notices);
        }

        var stillWaiting = waiting.Select(item => item.Post.Id.Compact).ToHashSet();
        if (notices.Keys.Any(key => !stillWaiting.Contains(key)))
        {
            ledger.Write(notices.Where(pair => stillWaiting.Contains(pair.Key)).ToDictionary());
        }
    }

    private List<(Site Site, PostSummary Post, PostReviewRequest Request)> Waiting() =>
    [
        .. from site in sites.Active
           where site.HasReviewer
           from post in posts.All(site.Id)
           where post.Review is PostReview.Pending
           let request = queue.Latest(post.Id)
           where request is not null
           select (site, post, request),
    ];

    private string Body(PostReviewRequest request, PostSummary post, string title, string siteName, ReviewNoticeDue due)
    {
        var link = $"{(configuration["ImprintBaseUrl"] ?? "").TrimEnd('/')}/posts/{request.PostId.Compact}";
        // The post's date, not the submission's: it can be moved while the post waits.
        var when = post.PublishAt is { } at
            ? $"{EditorialTime.ForAuthor(at)} ({EditorialTime.Zone.Id})"
            : "to be decided — you choose";
        var opening = due is ReviewNoticeDue.Reminder
            ? $"A post on {siteName} has waited for public relations review since {EditorialTime.ForAuthor(request.At)}."
            : $"{request.SubmittedBy} has sent a post on {siteName} for public relations review.";

        return $"""
            {opening}

            Post:            {title}
            Proposed go-live: {when}
            {(string.IsNullOrWhiteSpace(request.Note) ? "" : $"Note from the author: {request.Note}\n")}
            Open it to read it, set or change the date, and approve or send it back:

                {link}

            Nothing is published until you approve it. Approving without a date keeps it waiting
            until someone sets one. You are reminded until one of you approves it or sends it back.
            """;
    }
}
