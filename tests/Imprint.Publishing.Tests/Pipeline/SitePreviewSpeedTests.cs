using Imprint.Authoring.Domain;
using Imprint.Authoring.Domain.Pages;
using Imprint.Authoring.Projections;
using Imprint.Authoring.Syndication;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Imprint.Publishing.Tests.Pipeline;

/// <summary>
/// The preview plane answers in milliseconds. On 21 December the CAI site's preview took 101 s per hit: every request
/// older than five seconds re-ran a whole-site pass, and that site carries 27,079 syndicated survey pages, each read
/// from the store and unpacked again although none of them ever has a draft.
/// </summary>
public sealed class SitePreviewSpeedTests
{
    [Fact]
    public async Task A_preview_pass_leaves_syndicated_pages_out()
    {
        await using var host = new PublishingTestHost();
        var scenario = await TemplatedSiteScenario.Build(host);
        host.Services.GetRequiredService<SyndicatedPageStore>().Upsert(Survey(scenario.SiteId, "surveys/github/acme/widget"));
        var site = host.Services.GetRequiredService<SiteOverview>().Get(scenario.SiteId)!;
        var previewFolder = Path.Combine(host.Root, "preview");

        await host.Publisher.Synchronize(new PublishTarget(
            site, previewFolder, BaseUrl: null, IncludeDrafts: true, IncludeSyndicated: false));

        Assert.True(File.Exists(Path.Combine(previewFolder, "about", "index.html")));
        Assert.False(File.Exists(Path.Combine(previewFolder, "surveys", "github", "acme", "widget", "index.html")));
    }

    [Fact]
    public async Task A_syndicated_page_is_previewed_from_the_sites_live_output()
    {
        await using var host = new PublishingTestHost();
        var scenario = await TemplatedSiteScenario.Build(host);
        host.Services.GetRequiredService<SyndicatedPageStore>().Upsert(Survey(scenario.SiteId, "surveys/github/acme/widget"));
        var live = Path.Combine(host.Root, "live");
        await host.SetEnvironments(scenario.SiteId, ("Production", live));
        await host.Deploy.PublishToEnvironment(scenario.SiteId, "Production");
        var preview = Preview(host);

        var file = await preview.Serve("acme", "surveys/github/acme/widget/");

        Assert.NotNull(file);
        var html = System.Text.Encoding.UTF8.GetString(file.Bytes);
        Assert.Contains("A survey of one repository", html);
        Assert.Contains("/preview/acme/", html);
    }

    [Fact]
    public async Task A_second_hit_with_nothing_changed_runs_no_pass()
    {
        await using var host = new PublishingTestHost();
        await TemplatedSiteScenario.Build(host);
        var preview = Preview(host);

        await preview.Serve("acme", "about/");
        var lastPass = host.Status.Last;
        await Task.Delay(TimeSpan.FromSeconds(6)); // past the old five-second freshness window
        await preview.Serve("acme", "about/");

        Assert.Same(lastPass, host.Status.Last);
    }

    [Fact]
    public async Task An_edit_shows_on_the_next_hit()
    {
        await using var host = new PublishingTestHost();
        var scenario = await TemplatedSiteScenario.Build(host);
        var preview = Preview(host);
        await preview.Serve("acme", "about/");

        await host.SetTitle(scenario.AboutId, "en", "About us, edited");
        var file = await preview.Serve("acme", "about/");

        Assert.Contains("About us, edited", System.Text.Encoding.UTF8.GetString(file!.Bytes));
    }

    private static SitePreview Preview(PublishingTestHost host) => new(
        host.Publisher,
        host.Services.GetRequiredService<SiteOverview>(),
        host.Projections,
        Path.Combine(host.Root, "preview-plane"),
        NullLogger<SitePreview>.Instance);

    private static SyndicatedPage Survey(SiteId siteId, string path) =>
        new(siteId, path,
            LocalizedText.Of(PublishingTestHost.En, "acme/widget"),
            LocalizedText.Empty,
            LocalizedText.Of(PublishingTestHost.En, "A survey of one repository."),
            new SectionNode
            {
                Id = NodeId.New(),
                Children = NodeList.Of([
                    new RichTextNode
                    {
                        Id = NodeId.New(),
                        Html = LocalizedText.Of(PublishingTestHost.En, "<p>A survey of one repository.</p>"),
                    },
                ]),
            },
            "hash-1",
            DateTimeOffset.UtcNow);
}
