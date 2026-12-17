using Imprint.Authoring.Domain.Posts;
using Imprint.Editor.Services;

namespace Imprint.Editor.Tests;

/// <summary>
/// The post editor's "Go live" box, read the way a decision button reads it. Incident 2026-12-17: in Firefox a
/// datetime-local with a date picked and no time typed has the value "", the editor took "" for "to be decided",
/// and the reviewer's Approve carried no date while the box still showed tomorrow. An entry the browser cannot
/// turn into an instant is now an error that stops the action, never a silent "to be decided".
/// </summary>
public sealed class GoLiveBoxTests
{
    [Fact]
    public void An_empty_complete_box_is_to_be_decided()
    {
        var box = GoLiveBox.Read("", incomplete: false);

        Assert.True(box.IsValid);
        Assert.Null(box.At);
    }

    [Fact]
    public void A_date_and_time_is_read_in_the_editorial_zone()
    {
        var box = GoLiveBox.Read("2026-12-18T09:00", incomplete: false);

        Assert.True(box.IsValid);
        Assert.Equal(EditorialTime.FromLocal(new DateTime(2026, 12, 18, 9, 0, 0)), box.At);
    }

    [Fact]
    public void A_box_the_browser_reports_as_incomplete_is_an_error_not_to_be_decided()
    {
        // What Firefox reports for "18/12/2026, --:--": no value, and validity.badInput.
        var box = GoLiveBox.Read("", incomplete: true);

        Assert.False(box.IsValid);
        Assert.Contains("time", box.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("tomorrow")]
    [InlineData("2026-13-40T09:00")]
    public void Text_that_is_not_an_instant_is_an_error(string text)
    {
        var box = GoLiveBox.Read(text, incomplete: false);

        Assert.False(box.IsValid);
        Assert.Null(box.At);
    }
}
