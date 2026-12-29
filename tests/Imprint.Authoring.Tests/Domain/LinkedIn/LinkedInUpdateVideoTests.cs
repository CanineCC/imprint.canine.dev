using Imprint.Authoring.Domain;
using Imprint.Authoring.Domain.LinkedIn;
using Imprint.Authoring.Domain.LinkedIn.Events;
using Imprint.EventSourcing;

namespace Imprint.Authoring.Tests.Domain.LinkedIn;

/// <summary>An update carries images or one video, never both: LinkedIn takes one kind of media on a post.</summary>
public sealed class LinkedInUpdateVideoTests
{
    private static readonly LinkedInUpdateId Id = LinkedInUpdateId.New();
    private static readonly SiteId Site = SiteId.New();
    private static readonly DateTimeOffset Now = new(2027, 1, 20, 8, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Launch = new(2027, 2, 4, 6, 45, 0, TimeSpan.Zero);
    private static readonly LinkedInUpdateVideo Film = new(AssetId.New(), "The film");

    private static LinkedInUpdate Schedule(LinkedInUpdateVideo? video, params LinkedInUpdateImage[] images) =>
        LinkedInUpdate.Schedule(Id, Site, "jimmy", "Zero.", images, Launch, Now, video: video);

    [Fact]
    public void Scheduling_records_the_video_with_its_title_trimmed()
    {
        var update = Schedule(Film with { Title = "  The film\n" });

        Assert.Equal(new LinkedInUpdateScheduled(Id, Site, "jimmy", "Zero.", [], Launch, Now, Video: Film), Assert.Single(update.UncommittedEvents));
        Assert.Equal(Film, update.Video);
    }

    [Fact]
    public void Two_updates_that_differ_only_in_their_video_are_not_the_same()
    {
        var with = new LinkedInUpdateEdited("jimmy", "Zero.", [], Launch, Now, Video: Film);

        Assert.NotEqual(with, with with { Video = null });
        Assert.NotEqual(new LinkedInUpdateScheduled(Id, Site, "jimmy", "Zero.", [], Launch, Now, Video: Film),
            new LinkedInUpdateScheduled(Id, Site, "jimmy", "Zero.", [], Launch, Now));
    }

    [Fact]
    public void A_video_beside_images_is_refused() =>
        Assert.Contains("images or a video", Assert.Throws<DomainException>(() =>
            Schedule(Film, new LinkedInUpdateImage(AssetId.New(), "A chart"))).Message);

    [Fact]
    public void A_video_without_a_title_is_refused() =>
        Assert.Contains("title", Assert.Throws<DomainException>(() => Schedule(Film with { Title = " " })).Message);

    [Fact]
    public void An_edit_restates_the_video_and_leaving_it_out_removes_it()
    {
        var update = Schedule(null);

        update.Edit("jimmy", "Zero.", [], Launch, Now, video: Film);
        Assert.Equal(Film, update.Video);

        update.Edit("jimmy", "Zero.", [], Launch, Now);
        Assert.Null(update.Video);
    }
}
