using Imprint.Editor.Services;

namespace Imprint.Editor.Tests;

/// <summary>
/// What a person is told when they sign or schedule a post that is on hold. Incident 2026-12-28: an essay signed
/// for 09:00 still carried an old hold, the editor said it would go live, and it did not.
/// </summary>
public sealed class HoldNoticeTests
{
    private static readonly DateTimeOffset GoLive = new(2026, 12, 28, 9, 0, 0, TimeSpan.FromHours(1));

    [Fact]
    public void A_post_that_is_not_held_gives_no_notice()
    {
        Assert.Null(HoldNotice.For(null, GoLive, GoLive.AddDays(-1)));
        Assert.Null(HoldNotice.For(null, null, GoLive));
    }

    [Fact]
    public void Before_its_time_a_held_post_is_said_not_to_go_live_then() =>
        Assert.Equal(
            "This post is on hold: it will not go live on 28 Dec 2026, 09:00 (Europe/Copenhagen) unless the hold is lifted first.",
            HoldNotice.For("Waits for figures.", GoLive, GoLive.AddDays(-18)));

    [Fact]
    public void At_its_time_and_after_a_held_post_is_said_to_have_been_due()
    {
        const string due = "This post is on hold: it was due on 28 Dec 2026, 09:00 (Europe/Copenhagen) and stays back until the hold is lifted.";

        Assert.Equal(due, HoldNotice.For("Waits for figures.", GoLive, GoLive));
        Assert.Equal(due, HoldNotice.For("Waits for figures.", GoLive, GoLive.AddHours(1.5)));
    }

    [Fact]
    public void Without_a_date_a_held_post_is_said_to_be_unable_to_go_live() =>
        Assert.Equal("This post is on hold: it cannot go live until the hold is lifted.", HoldNotice.For("Waits for figures.", null, GoLive));
}
