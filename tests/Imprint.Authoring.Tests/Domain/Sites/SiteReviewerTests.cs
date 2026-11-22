using Imprint.Authoring.Domain;
using Imprint.Authoring.Domain.Sites;
using Imprint.Authoring.Domain.Sites.Events;
using Imprint.TestKit;

namespace Imprint.Authoring.Tests.Domain.Sites;

/// <summary>
/// A site may name several public-relations reviewers (owner 2026-11-21: Lasse and Jimmy both clear the
/// resource center's articles). Each is a login that may approve, send back and sign; the name is what a
/// signed article prints. The older single-reviewer event still replaces the whole list.
/// </summary>
public sealed class SiteReviewerTests
{
    private static readonly SiteId Id = SiteId.New();
    private static SiteCreated Created => new(Id, "Resource Center", new Locale("en"));

    private static Site Folded(params object[] events)
    {
        var site = new Site();
        site.LoadFrom([Created, .. events]);
        return site;
    }

    [Fact]
    public void A_second_reviewer_is_added_beside_the_first() =>
        AggregateSpec.For<Site>()
            .Given(Created, new SiteReviewerSet("Jimmy Borch", "jimmy@example.com"))
            .When(s => s.AddReviewer("Lasse Overgaard", "lasse@example.com"))
            .ThenRaised(new SiteReviewerAdded("Lasse Overgaard", "lasse@example.com"));

    [Fact]
    public void The_name_and_email_are_trimmed_and_a_blank_name_is_none() =>
        AggregateSpec.For<Site>()
            .Given(Created)
            .When(s => s.AddReviewer("   ", "  lasse@example.com  "))
            .ThenRaised(new SiteReviewerAdded(null, "lasse@example.com"));

    [Fact]
    public void Adding_someone_who_already_reviews_is_rejected_case_insensitively() =>
        AggregateSpec.For<Site>()
            .Given(Created, new SiteReviewerSet("Jimmy Borch", "Jimmy@Example.com"))
            .When(s => s.AddReviewer("Jimmy", "jimmy@example.com"))
            .ThenFails("already reviews posts");

    [Fact]
    public void A_value_that_does_not_look_like_an_email_is_rejected() =>
        AggregateSpec.For<Site>()
            .Given(Created)
            .When(s => s.AddReviewer("Lasse", "not-an-email"))
            .ThenFails("does not look like an email");

    [Fact]
    public void Adding_beyond_the_cap_is_rejected() =>
        AggregateSpec.For<Site>()
            .Given([
                Created,
                .. Enumerable.Range(0, Site.MaxCollaborators)
                    .Select(i => new SiteReviewerAdded($"Person {i}", $"person{i}@example.com")),
            ])
            .When(s => s.AddReviewer("One too many", "one-too-many@example.com"))
            .ThenFails($"at most {Site.MaxCollaborators} reviewers");

    [Fact]
    public void Both_reviewers_are_reviewers_and_the_first_named_comes_first()
    {
        var site = Folded(
            new SiteReviewerSet("Jimmy Borch", "jimmy@example.com"),
            new SiteReviewerAdded("Lasse Overgaard", "lasse@example.com"));

        Assert.True(site.HasReviewer);
        Assert.True(site.IsReviewer("jimmy@example.com"));
        Assert.True(site.IsReviewer("LASSE@example.com"));
        Assert.False(site.IsReviewer("someone-else@example.com"));
        Assert.False(site.IsReviewer(null));
        Assert.Equal("Lasse Overgaard", site.ReviewerFor("lasse@example.com")?.Name);
        Assert.Equal(["jimmy@example.com", "lasse@example.com"], site.Reviewers.Select(r => r.Email));
        Assert.Equal("Jimmy Borch or Lasse Overgaard", site.ReviewerLabels("or"));
        Assert.Equal("Jimmy Borch and Lasse Overgaard", site.ReviewerLabels("and"));
    }

    [Fact]
    public void A_reviewer_without_a_name_is_labelled_by_their_email()
    {
        var site = Folded(new SiteReviewerAdded(null, "lasse@example.com"));
        Assert.Equal("lasse@example.com", site.ReviewerLabels("or"));
    }

    [Fact]
    public void A_site_with_no_reviewer_has_no_labels() =>
        Assert.Null(Folded().ReviewerLabels("or"));

    [Fact]
    public void Three_reviewers_read_as_one_phrase()
    {
        var site = Folded(
            new SiteReviewerAdded("A", "a@example.com"),
            new SiteReviewerAdded("B", "b@example.com"),
            new SiteReviewerAdded("C", "c@example.com"));
        Assert.Equal("A, B or C", site.ReviewerLabels("or"));
    }

    // The single-reviewer event is what every site wrote before a site could name several: it still names
    // one person and replaces the whole list, so set_site_reviewer and the API keep meaning what they did.
    [Fact]
    public void Setting_a_reviewer_replaces_every_reviewer_the_site_had()
    {
        var site = Folded(
            new SiteReviewerSet("Jimmy Borch", "jimmy@example.com"),
            new SiteReviewerAdded("Lasse Overgaard", "lasse@example.com"),
            new SiteReviewerSet("Aphinya", "aphinya@example.com"));
        Assert.Equal(["aphinya@example.com"], site.Reviewers.Select(r => r.Email));
    }

    [Fact]
    public void Clearing_the_reviewer_clears_them_all()
    {
        var site = Folded(
            new SiteReviewerSet("Jimmy Borch", "jimmy@example.com"),
            new SiteReviewerAdded("Lasse Overgaard", "lasse@example.com"),
            new SiteReviewerSet(null, null));
        Assert.False(site.HasReviewer);
        Assert.Empty(site.Reviewers);
    }

    [Fact]
    public void Setting_the_same_single_reviewer_again_raises_nothing() =>
        AggregateSpec.For<Site>()
            .Given(Created, new SiteReviewerSet("Jimmy Borch", "jimmy@example.com"))
            .When(s => s.SetReviewer("Jimmy Borch", "JIMMY@example.com"))
            .ThenNothing();

    [Fact]
    public void Setting_one_reviewer_on_a_site_with_two_is_a_change() =>
        AggregateSpec.For<Site>()
            .Given(
                Created,
                new SiteReviewerSet("Jimmy Borch", "jimmy@example.com"),
                new SiteReviewerAdded("Lasse Overgaard", "lasse@example.com"))
            .When(s => s.SetReviewer("Jimmy Borch", "jimmy@example.com"))
            .ThenRaised(new SiteReviewerSet("Jimmy Borch", "jimmy@example.com"));

    [Fact]
    public void Removing_a_reviewer_raises_removed() =>
        AggregateSpec.For<Site>()
            .Given(
                Created,
                new SiteReviewerSet("Jimmy Borch", "jimmy@example.com"),
                new SiteReviewerAdded("Lasse Overgaard", "lasse@example.com"))
            .When(s => s.RemoveReviewer("lasse@example.com"))
            .ThenRaised(new SiteReviewerRemoved("lasse@example.com"));

    [Fact]
    public void Removal_keeps_the_other_reviewer_and_matches_case_insensitively()
    {
        var site = Folded(
            new SiteReviewerSet("Jimmy Borch", "jimmy@example.com"),
            new SiteReviewerAdded("Lasse Overgaard", "Lasse@Example.com"));
        site.RemoveReviewer("lasse@example.com");
        Assert.Equal(["jimmy@example.com"], site.Reviewers.Select(r => r.Email));
    }

    [Fact]
    public void Removing_someone_who_does_not_review_is_rejected() =>
        AggregateSpec.For<Site>()
            .Given(Created, new SiteReviewerSet("Jimmy Borch", "jimmy@example.com"))
            .When(s => s.RemoveReviewer("stranger@example.com"))
            .ThenFails("not a reviewer");

    [Fact]
    public void Removing_the_last_reviewer_lets_posts_publish_without_review()
    {
        var site = Folded(new SiteReviewerAdded("Lasse Overgaard", "lasse@example.com"));
        site.RemoveReviewer("lasse@example.com");
        Assert.False(site.HasReviewer);
    }
}
