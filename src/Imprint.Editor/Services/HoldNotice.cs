using Imprint.Authoring.Domain.Posts;

namespace Imprint.Editor.Services;

/// <summary>
/// What is said when a post that is on hold is approved, sent for review or given a go-live time.
///
/// <para>A hold says nothing about the words, so neither an approval nor a date lifts it, and the scheduler passes
/// a held post over without a word. Incident 2026-12-28: an essay signed on 10 December for 28 December, 09:00
/// still carried a hold from October. The editor answered the signature with "it goes live", and nobody was told
/// otherwise until the LinkedIn post that linked to it led to a missing page.</para>
/// </summary>
public static class HoldNotice
{
    /// <summary>The warning, or null when nothing holds the post.</summary>
    /// <param name="hold">The hold's reason; null when the post is not held.</param>
    /// <param name="publishAt">The post's go-live time; null when none is set.</param>
    /// <param name="now">The present moment: a time already passed is reported as missed, not as coming.</param>
    public static string? For(string? hold, DateTimeOffset? publishAt, DateTimeOffset now) => (hold, publishAt) switch
    {
        (null, _) => null,
        (_, null) => "This post is on hold: it cannot go live until the hold is lifted.",
        (_, { } at) when at > now =>
            $"This post is on hold: it will not go live on {When(at)} unless the hold is lifted first.",
        (_, { } at) =>
            $"This post is on hold: it was due on {When(at)} and stays back until the hold is lifted.",
    };

    private static string When(DateTimeOffset at) => $"{EditorialTime.ForAuthor(at)} ({EditorialTime.Zone.Id})";
}
