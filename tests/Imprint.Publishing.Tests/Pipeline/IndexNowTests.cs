using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using Imprint.Authoring.Domain;
using Imprint.Authoring.Domain.Pages;
using Imprint.Authoring.Projections;
using Imprint.Authoring.Syndication;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Http;

namespace Imprint.Publishing.Tests.Pipeline;

/// <summary>What a publish tells IndexNow, when it says nothing, and that it never gets in a publish's way.</summary>
public sealed class IndexNowTests
{
    private const string Live = "https://acme.example";

    /// <summary>The internet as the announcer sees it: the site's own files, and IndexNow taking messages.</summary>
    private sealed class Internet : HttpMessageHandler
    {
        public string SiteFolder { get; set; } = "";
        public Queue<HttpStatusCode> Answers { get; } = new();
        public BlockingCollection<JsonElement> Messages { get; } = [];
        public int KeyLookups;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.Method == HttpMethod.Get)
            {
                Interlocked.Increment(ref KeyLookups);
                var file = Path.Combine(SiteFolder, request.RequestUri!.AbsolutePath.TrimStart('/'));
                return File.Exists(file)
                    ? new HttpResponseMessage { Content = new StringContent(await File.ReadAllTextAsync(file, ct)) }
                    : new HttpResponseMessage(HttpStatusCode.NotFound);
            }

            var body = await request.Content!.ReadAsStringAsync(ct);
            Messages.Add(JsonDocument.Parse(body).RootElement, ct);
            return new HttpResponseMessage(Answers.TryDequeue(out var answer) ? answer : HttpStatusCode.Accepted);
        }

        public string[] NextUrls()
        {
            Assert.True(Messages.TryTake(out var message, TimeSpan.FromSeconds(10)), "IndexNow was told nothing.");
            return [.. message.GetProperty("urlList").EnumerateArray().Select(url => url.GetString()!)];
        }

        public void SaysNothingMore() =>
            Assert.False(Messages.TryTake(out var message, TimeSpan.FromMilliseconds(400)), $"IndexNow was told {message}.");
    }

    private sealed class Scene : IAsyncDisposable
    {
        public required PublishingTestHost Host { get; init; }
        public required Internet Internet { get; init; }
        public required SiteId Site { get; init; }
        public required PageId Home { get; init; }
        public required PageId About { get; init; }
        public string Folder(string name) => Path.Combine(Host.Root, name);
        public string KeyFile => IndexNowKey.FileFor(Site);

        public async ValueTask DisposeAsync()
        {
            await Host.Services.GetRequiredService<IndexNowAnnouncer>().StopAsync(CancellationToken.None);
            await Host.DisposeAsync();
        }
    }

    private static async Task<Scene> Start(int urlsPerMessage = 10_000)
    {
        var internet = new Internet();
        var host = new PublishingTestHost(configure: services =>
        {
            services.AddImprintIndexNow(new IndexNowOptions
            {
                Gather = TimeSpan.FromMilliseconds(30),
                RetryAfter = TimeSpan.FromMilliseconds(30),
                Tries = 3,
                UrlsPerMessage = urlsPerMessage,
            });
            services.Configure<HttpClientFactoryOptions>(IndexNowAnnouncer.HttpClientName, client =>
                client.HttpMessageHandlerBuilderActions.Add(builder => builder.PrimaryHandler = internet));
        });
        var site = await host.CreateSite("Acme", "en");
        var home = await Page(host, site, "home", "Welcome");
        var about = await Page(host, site, "about", "About us");
        await host.SetHomePage(site, home);
        await host.SetEnvironments(site, ("Production", Path.Combine(host.Root, "live"), Live));
        var scene = new Scene { Host = host, Internet = internet, Site = site, Home = home, About = about };
        internet.SiteFolder = scene.Folder("live");
        await host.Services.GetRequiredService<IndexNowAnnouncer>().StartAsync(CancellationToken.None);
        return scene;
    }

    private static async Task<PageId> Page(PublishingTestHost host, SiteId site, string slug, string text)
    {
        var page = await host.CreatePage(site, slug, text);
        await Write(host, page, text);
        return page;
    }

    private static async Task Write(PublishingTestHost host, PageId page, string text)
    {
        await host.AddSection(page, new SectionNode
        {
            Id = NodeId.New(),
            Children = NodeList.Of(new HeadingNode
            {
                Id = NodeId.New(), Level = 2, Text = LocalizedText.Of(PublishingTestHost.En, text),
            }),
        });
        await host.Publish(page);
    }

    [Fact]
    public async Task A_new_site_is_announced_whole_with_its_key_at_the_root()
    {
        await using var scene = await Start();

        await scene.Host.Deploy.PublishToEnvironment(scene.Site, "Production");

        Assert.True(scene.Internet.Messages.TryTake(out var message, TimeSpan.FromSeconds(10)));
        var key = IndexNowKey.For(scene.Site);
        Assert.Equal("acme.example", message.GetProperty("host").GetString());
        Assert.Equal(key, message.GetProperty("key").GetString());
        Assert.Equal($"{Live}/{key}.txt", message.GetProperty("keyLocation").GetString());
        Assert.Equal([$"{Live}/", $"{Live}/about/"],
            message.GetProperty("urlList").EnumerateArray().Select(url => url.GetString()));
        Assert.Equal(key, await File.ReadAllTextAsync(Path.Combine(scene.Folder("live"), scene.KeyFile)));
        Assert.Matches("^[a-f0-9]{32}$", key);
    }

    [Fact]
    public async Task Only_the_page_that_changed_is_announced_and_an_unchanged_site_says_nothing()
    {
        await using var scene = await Start();
        await scene.Host.Deploy.PublishToEnvironment(scene.Site, "Production");
        scene.Internet.NextUrls();

        await Write(scene.Host, scene.About, "And a new paragraph");
        await scene.Host.Deploy.PublishToEnvironment(scene.Site, "Production");
        Assert.Equal([$"{Live}/about/"], scene.Internet.NextUrls());

        await scene.Host.Deploy.PublishToEnvironment(scene.Site, "Production");
        scene.Internet.SaysNothingMore();
        Assert.True(File.Exists(Path.Combine(scene.Folder("live"), scene.KeyFile)));
    }

    [Fact]
    public async Task A_page_that_asks_not_to_be_listed_is_not_announced()
    {
        await using var scene = await Start();
        var store = scene.Host.Services.GetRequiredService<SyndicatedPageStore>();
        foreach (var (path, listed) in new[] { ("surveys/known", true), ("surveys/unknown", false) })
        {
            var title = LocalizedText.Of(PublishingTestHost.En, path);
            store.Upsert(new SyndicatedPage(scene.Site, path, title, title, title,
                new HeadingNode { Id = NodeId.New(), Level = 1, Text = title }, path, DateTimeOffset.UnixEpoch, listed));
        }

        await scene.Host.Deploy.PublishToEnvironment(scene.Site, "Production");

        Assert.True(scene.Internet.Messages.TryTake(out var message, TimeSpan.FromSeconds(10)));
        Assert.Equal([$"{Live}/", $"{Live}/about/", $"{Live}/surveys/known/"],
            message.GetProperty("urlList").EnumerateArray().Select(url => url.GetString()));
    }

    [Fact]
    public async Task A_new_look_renders_every_page_again_and_announces_none()
    {
        await using var scene = await Start();
        await scene.Host.Deploy.PublishToEnvironment(scene.Site, "Production");
        scene.Internet.NextUrls();

        await scene.Host.SetThemeToken(scene.Site, "primary", "#123456", "#abcdef");
        var report = await scene.Host.Deploy.PublishToEnvironment(scene.Site, "Production");

        Assert.Equal(2, report.PagesRendered);
        scene.Internet.SaysNothingMore();
    }

    [Fact]
    public async Task A_moved_page_is_announced_at_both_addresses_and_a_removed_one_at_its_old()
    {
        await using var scene = await Start();
        await scene.Host.Deploy.PublishToEnvironment(scene.Site, "Production");
        scene.Internet.NextUrls();

        await scene.Host.ChangeSlug(scene.About, "company");
        await scene.Host.Publish(scene.About);
        await scene.Host.Deploy.PublishToEnvironment(scene.Site, "Production");
        Assert.Equal([$"{Live}/about/", $"{Live}/company/"], scene.Internet.NextUrls());

        await scene.Host.Unpublish(scene.About);
        await scene.Host.Deploy.PublishToEnvironment(scene.Site, "Production");
        Assert.Equal([$"{Live}/company/"], scene.Internet.NextUrls());
    }

    [Fact]
    public async Task A_test_environment_is_never_announced_but_promoting_to_the_last_one_is()
    {
        await using var scene = await Start();
        await scene.Host.SetEnvironments(scene.Site,
            ("Test", scene.Folder("test"), "https://test.acme.example"), ("Production", scene.Folder("live"), Live));

        await scene.Host.Deploy.PublishToEnvironment(scene.Site, "Test");
        scene.Internet.SaysNothingMore();

        await scene.Host.Deploy.Promote(scene.Site, "Test", "Production");
        Assert.Equal([$"{Live}/", $"{Live}/about/"], scene.Internet.NextUrls());
    }

    [Theory]
    [InlineData("http://localhost:8080")]
    [InlineData(null)]
    public async Task An_address_that_is_not_public_is_never_announced(string? address)
    {
        await using var scene = await Start();
        await scene.Host.SetEnvironments(scene.Site, ("Production", scene.Folder("live"), address));

        await scene.Host.Deploy.PublishToEnvironment(scene.Site, "Production");

        scene.Internet.SaysNothingMore();
    }

    [Fact]
    public async Task Nothing_is_announced_until_the_address_answers_with_the_sites_own_key()
    {
        await using var scene = await Start();
        scene.Internet.SiteFolder = scene.Folder("somebody-elses");

        var report = await scene.Host.Deploy.PublishToEnvironment(scene.Site, "Production");

        Assert.Empty(report.Errors);
        // The three tries come first, however slow the machine is: a fixed wait for them failed on a busy one.
        SpinWait.SpinUntil(() => Volatile.Read(ref scene.Internet.KeyLookups) >= 3, TimeSpan.FromSeconds(10));
        scene.Internet.SaysNothingMore();
        Assert.Equal(3, scene.Internet.KeyLookups); // tried as often as allowed, then given up
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.Forbidden)] // the first message with a new key: it is looked up only after the refusal
    [InlineData(HttpStatusCode.BadGateway)]
    public async Task An_answer_that_may_change_gets_the_same_pages_again_and_a_refusal_is_final(HttpStatusCode first)
    {
        await using var scene = await Start();
        scene.Internet.Answers.Enqueue(first);
        await scene.Host.Deploy.PublishToEnvironment(scene.Site, "Production");
        Assert.Equal(scene.Internet.NextUrls(), scene.Internet.NextUrls());

        scene.Internet.Answers.Enqueue(HttpStatusCode.UnprocessableEntity);
        await Write(scene.Host, scene.About, "More");
        await scene.Host.Deploy.PublishToEnvironment(scene.Site, "Production");
        scene.Internet.NextUrls();
        scene.Internet.SaysNothingMore();
    }

    [Fact]
    public async Task More_pages_than_one_message_may_hold_go_in_several()
    {
        await using var scene = await Start(urlsPerMessage: 1);

        await scene.Host.Deploy.PublishToEnvironment(scene.Site, "Production");

        Assert.Equal([$"{Live}/"], scene.Internet.NextUrls());
        Assert.Equal([$"{Live}/about/"], scene.Internet.NextUrls());
    }

    [Fact]
    public async Task Without_IndexNow_no_key_file_is_written()
    {
        await using var host = new PublishingTestHost();
        var site = await host.CreateSite("Acme", "en");
        await Page(host, site, "home", "Welcome");

        await host.Publisher.Synchronize();

        Assert.False(host.FileExists(IndexNowKey.FileFor(site)));
    }

    [Fact]
    public void A_figure_that_moves_on_its_own_is_not_news()
    {
        static PublishManifest With(params string[] tokens) => new()
        {
            Pages = new Dictionary<string, PublishManifest.PageEntry> { ["a"] = new() { Paths = ["/"], Dependencies = tokens } },
        };

        Assert.Empty(With("bake:/price:x:2").PathsChangedSince(With("bake:/price:x:1")));
        Assert.Equal(["/"], With("syndicated:2").PathsChangedSince(With("syndicated:1")));
    }
}
