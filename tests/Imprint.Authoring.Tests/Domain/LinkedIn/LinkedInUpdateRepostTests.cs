using Imprint.Authoring.Domain;
using Imprint.Authoring.Domain.LinkedIn;
using Imprint.Authoring.Domain.LinkedIn.Events;
using Imprint.EventSourcing;

namespace Imprint.Authoring.Tests.Domain.LinkedIn;

/// <summary>An update may repost another update with a text of its own; the reposted post brings the picture.</summary>
public sealed class LinkedInUpdateRepostTests
{
    private static readonly LinkedInUpdateId Id = LinkedInUpdateId.New();
    private static readonly LinkedInUpdateId Original = LinkedInUpdateId.New();
    private static readonly SiteId Site = SiteId.New();
    private static readonly DateTimeOffset Now = new(2027, 1, 20, 8, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Day7 = new(2027, 1, 28, 6, 45, 0, TimeSpan.Zero);

    private static LinkedInUpdate Schedule(LinkedInUpdateId? repostOf, IReadOnlyList<LinkedInUpdateImage>? images = null, LinkedInUpdateVideo? video = null) =>
        LinkedInUpdate.Schedule(Id, Site, "jimmy", "Seven.", images ?? [], Day7, Now, video: video, repostOf: repostOf);

    [Fact]
    public void Scheduling_records_which_update_it_reposts()
    {
        var update = Schedule(Original);

        Assert.Equal(new LinkedInUpdateScheduled(Id, Site, "jimmy", "Seven.", [], Day7, Now, RepostOf: Original), Assert.Single(update.UncommittedEvents));
        Assert.Equal(Original, update.RepostOf);
    }

    [Fact]
    public void Two_updates_that_differ_only_in_what_they_repost_are_not_the_same()
    {
        var edited = new LinkedInUpdateEdited("jimmy", "Seven.", [], Day7, Now, RepostOf: Original);
        var scheduled = new LinkedInUpdateScheduled(Id, Site, "jimmy", "Seven.", [], Day7, Now, RepostOf: Original);

        Assert.NotEqual(edited, edited with { RepostOf = null });
        Assert.NotEqual(scheduled, scheduled with { RepostOf = null });
    }

    [Fact]
    public void A_repost_with_an_image_or_a_video_of_its_own_is_refused()
    {
        Assert.Contains("repost", Assert.Throws<DomainException>(() =>
            Schedule(Original, images: [new LinkedInUpdateImage(AssetId.New(), "A chart")])).Message);
        Assert.Contains("repost", Assert.Throws<DomainException>(() =>
            Schedule(Original, video: new LinkedInUpdateVideo(AssetId.New(), "The film"))).Message);
    }

    [Fact]
    public void An_update_cannot_repost_itself()
    {
        Assert.Contains("itself", Assert.Throws<DomainException>(() => Schedule(Id)).Message);
        Assert.Contains("itself", Assert.Throws<DomainException>(() => Schedule(null).Edit("jimmy", "Seven.", [], Day7, Now, repostOf: Id)).Message);
    }

    [Fact]
    public void An_edit_restates_the_repost_and_leaving_it_out_removes_it()
    {
        var update = Schedule(null);

        update.Edit("jimmy", "Seven.", [], Day7, Now, repostOf: Original);
        Assert.Equal(Original, update.RepostOf);

        update.Edit("jimmy", "Seven.", [], Day7, Now);
        Assert.Null(update.RepostOf);
    }
}
