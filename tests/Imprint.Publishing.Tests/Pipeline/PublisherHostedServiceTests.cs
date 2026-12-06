using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Imprint.Publishing.Tests.Pipeline;

public sealed class PublisherHostedServiceTests
{
    [Fact]
    public async Task Hosted_service_publishes_at_startup_and_after_debounced_changes()
    {
        await using var host = new PublishingTestHost();
        var siteId = await host.CreateSite();
        var pageId = await host.CreatePage(siteId, "home", "Home");
        await host.SetNavigation(siteId, pageId);
        await host.Publish(pageId);

        var service = host.Services.GetServices<IHostedService>().OfType<PublisherHostedService>().Single();
        await service.StartAsync(CancellationToken.None);
        try
        {
            // Initial synchronize at startup.
            await WaitFor(() => host.FileExists("index.html"), "initial publish");
            Assert.Contains("<title>Home · Acme Studio</title>", host.ReadText("index.html"));

            // A change → CaughtUp → debounced republish, without anyone calling Synchronize.
            await host.SetTitle(pageId, "en", "Welcome");
            await host.Publish(pageId);
            await WaitFor(
                () => host.ReadText("index.html").Contains("<title>Welcome · Acme Studio</title>", StringComparison.Ordinal),
                "debounced republish");

            Assert.NotNull(host.Status.Last);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task Auto_sync_renders_the_first_environment_against_its_own_site_address()
    {
        await using var host = new PublishingTestHost();
        var siteId = await host.CreateSite();
        var pageId = await host.CreatePage(siteId, "home", "Home");
        await host.SetNavigation(siteId, pageId);
        await host.Publish(pageId);
        var envFolder = Path.Combine(host.Root, "auto-env");
        await host.SetEnvironments(siteId, ("Production", envFolder, "https://acme.example"));

        var service = host.Services.GetServices<IHostedService>().OfType<PublisherHostedService>().Single();
        await service.StartAsync(CancellationToken.None);
        try
        {
            var index = Path.Combine(envFolder, "index.html");
            var robots = Path.Combine(envFolder, "robots.txt");
            // Wait for BOTH files read below: the publisher writes the pages first and robots.txt
            // after them, so on a loaded machine index.html can exist while robots.txt does not yet.
            await WaitFor(() => File.Exists(index) && File.Exists(robots), "auto-sync publish of the environment");

            Assert.Contains("<link rel=\"canonical\" href=\"https://acme.example/\" />", await File.ReadAllTextAsync(index));
            Assert.Contains("Sitemap: https://acme.example/sitemap.xml", await File.ReadAllTextAsync(robots));
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
        }
    }

    // An archived site is retired: "nothing of it can be published until it is restored" (SiteArchived). The auto-sync
    // kept republishing archived sites anyway, and with them every live widget they carry: on 2026-12-06 the retired
    // Watchdog and Canine Blog sites had the publisher fetch app.watchdog.canine.dev (a permanent redirect) about 120
    // times an hour, for output no address serves. The archived site is created FIRST so that, were it a target, the
    // same pass would write it before the live site the test waits for.
    [Fact]
    public async Task Auto_sync_never_publishes_an_archived_site()
    {
        await using var host = new PublishingTestHost();
        var retired = await host.CreateSite("Retired");
        var retiredHome = await host.CreatePage(retired, "home", "Home");
        await host.SetNavigation(retired, retiredHome);
        await host.Publish(retiredHome);
        var retiredFolder = Path.Combine(host.Root, "retired-env");
        await host.SetEnvironments(retired, ("Production", retiredFolder));
        await host.ArchiveSite(retired);

        var live = await host.CreateSite("Live");
        var liveHome = await host.CreatePage(live, "home", "Home");
        await host.SetNavigation(live, liveHome);
        await host.Publish(liveHome);
        var liveFolder = Path.Combine(host.Root, "live-env");
        await host.SetEnvironments(live, ("Production", liveFolder));

        var service = host.Services.GetServices<IHostedService>().OfType<PublisherHostedService>().Single();
        await service.StartAsync(CancellationToken.None);
        try
        {
            await WaitFor(
                () => File.Exists(Path.Combine(liveFolder, "index.html")) && File.Exists(Path.Combine(liveFolder, "robots.txt")),
                "auto-sync publish of the live site");

            Assert.Empty(PublishingTestHost.FilesUnder(retiredFolder));
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
        }
    }

    // The budget is generous on purpose. This waits on a DEBOUNCED background publish, so
    // the wall-clock it needs depends on how loaded the machine is, not on whether the code
    // is correct — and at the old 10s it failed intermittently when the full solution ran
    // its projects in parallel while passing every time in isolation. A slow machine
    // reported as a broken one is the worst kind of test, because the fix is to ignore it.
    // A passing run still returns on the first poll; only a genuinely stuck one waits.
    private static async Task WaitFor(Func<bool> condition, string what)
    {
        var deadline = DateTime.UtcNow.AddSeconds(60);
        do
        {
            if (condition())
            {
                return;
            }

            await Task.Delay(50);
        }
        while (DateTime.UtcNow < deadline);

        Assert.Fail($"Timed out waiting for {what}.");
    }
}
