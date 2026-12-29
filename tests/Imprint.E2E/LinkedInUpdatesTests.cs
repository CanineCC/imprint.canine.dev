using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Imprint.E2E;

/// <summary>
/// An update planned through the MCP tools, as an agent plans one, appears on the site's LinkedIn page with its
/// time, sender and state, and can be cancelled there. Site settings offer "Connect my LinkedIn" and say when the
/// member app is not set up, as it is not here: nothing in this fixture can reach LinkedIn. Each update is shown as it
/// will look in the feed: the sender's name, the text cut where LinkedIn cuts it with "…more" to open it, and its images.
/// </summary>
[Collection("editor")]
public sealed class LinkedInUpdatesTests(EditorFixture fixture)
{
    [Fact]
    public async Task An_update_planned_through_mcp_is_listed_and_can_be_cancelled()
    {
        var page = await fixture.OpenEditor();
        await page.ClickAsync(".ed-gear");
        await page.WaitForURLAsync("**/settings");
        await page.WaitForInteractive();
        var siteId = page.Url.Split("/sites/")[1].Split('/')[0];

        await Expect(page.Locator("[data-testid='linkedin-members']")).ToContainTextAsync("not set up on this install");
        await Shot(page, "linkedin-members-settings.png", "#set-linkedin-members");

        using var mcp = new McpSession(fixture.BaseUrl);
        await mcp.Call("set_site_linkedin_senders", new JsonObject
        {
            ["siteId"] = siteId,
            ["senders"] = new JsonArray(
                new JsonObject { ["key"] = "canine", ["name"] = "Canine Development", ["organizationUrn"] = "urn:li:organization:12345" },
                new JsonObject { ["key"] = "jimmy", ["name"] = "Jimmy Borch", ["organizationUrn"] = "urn:li:person:Ab3" }),
        });
        var uploaded = await mcp.Call("upload_asset", new JsonObject
        {
            ["base64"] = OnePixelPng, ["fileName"] = "levels.png", ["contentType"] = "image/png",
        });
        var assetId = uploaded["assetId"]!.GetValue<string>();
        for (var tries = 0; tries < 100; tries++)
        {
            var asset = await mcp.Call("get_asset", new JsonObject { ["assetId"] = assetId });
            if (asset.ToJsonString().Contains("\"Ready\"", StringComparison.Ordinal)) break;
            await Task.Delay(100);
        }

        var text = $"Review cannot keep up {Guid.NewGuid():N}"[..30];
        var scheduled = await mcp.Call("schedule_linkedin_update", new JsonObject
        {
            ["siteId"] = siteId, ["sender"] = "jimmy", ["text"] = text + "\n\nLine two.\n\nLine three.\n\nThe hidden part. #AI",
            ["images"] = new JsonArray(new JsonObject { ["assetId"] = assetId, ["alt"] = "The five levels" }),
            ["publishAt"] = DateTimeOffset.UtcNow.AddDays(3).ToOffset(TimeSpan.FromHours(1)).ToString("yyyy-MM-ddTHH:mm:sszzz"),
        });
        Assert.True(scheduled["ok"]!.GetValue<bool>(), scheduled.ToJsonString());

        await page.GotoAsync($"/site/{siteId}/linkedin");
        await page.WaitForInteractive();
        var row = page.Locator("[data-testid='linkedin-update']", new() { HasText = text });
        await Expect(row.Locator("[data-testid='linkedin-update-state']")).ToHaveTextAsync("Scheduled");
        var preview = row.Locator("[data-testid='linkedin-update-preview']");
        await Expect(preview).ToContainTextAsync("Jimmy Borch");
        await Expect(preview.GetByRole(AriaRole.Img, new() { Name = "The five levels" })).ToBeVisibleAsync();
        await Expect(preview.GetByText("The hidden part.")).Not.ToBeVisibleAsync();
        await preview.Locator("[data-testid='linkedin-update-more']").ClickAsync();
        await Expect(preview.GetByText("The hidden part.")).ToBeVisibleAsync();
        await Shot(page, "linkedin-updates.png", "main");

        await Expect(page.Locator("[data-testid='linkedin-tab-planned']")).ToHaveAttributeAsync("aria-selected", "true");
        await row.Locator("[data-testid='linkedin-update-cancel']").ClickAsync();
        await Expect(row).ToHaveCountAsync(0);

        // Cancelled leaves the plan for a tab of its own, where it is still there to be seen.
        await page.Locator("[data-testid='linkedin-tab-cancelled']").ClickAsync();
        await Expect(row.Locator("[data-testid='linkedin-update-state']")).ToHaveTextAsync("Cancelled");
        await Expect(row.Locator("[data-testid='linkedin-update-cancel']")).ToHaveCountAsync(0);
        await Shot(page, "linkedin-updates-cancelled.png", "main");
        await page.Locator("[data-testid='linkedin-tab-posted']").ClickAsync();
        await Expect(page.Locator("[data-testid='linkedin-tab-empty']")).ToHaveTextAsync("Nothing has gone out yet.");

        var listed = await mcp.Call("list_linkedin_updates", new JsonObject { ["siteId"] = siteId });
        var mine = listed["updates"]!.AsArray().Single(u => u!["firstLine"]!.GetValue<string>() == text)!;
        Assert.Equal("Cancelled", mine["state"]!.GetValue<string>());
        Assert.Null(mine["firstComment"]);

        // A page's update with a first comment: the comment shows under the post, as the page's, and says it waits
        // for the post; the MCP list carries it with its state.
        var pageText = $"Your AI says it is fixed {Guid.NewGuid():N}"[..34];
        var withComment = await mcp.Call("schedule_linkedin_update", new JsonObject
        {
            ["siteId"] = siteId, ["sender"] = "canine", ["text"] = pageText + "\n\nAssure shows you whether it is.",
            ["images"] = new JsonArray(new JsonObject { ["assetId"] = assetId, ["alt"] = "The Assure board" }),
            ["publishAt"] = DateTimeOffset.UtcNow.AddDays(4).ToOffset(TimeSpan.FromHours(1)).ToString("yyyy-MM-ddTHH:mm:sszzz"),
            ["firstComment"] = "Try Assure on your own code: https://assure.canine.dev/",
        });
        Assert.True(withComment["ok"]!.GetValue<bool>(), withComment.ToJsonString());
        await page.Locator("[data-testid='linkedin-tab-planned']").ClickAsync();
        var pageRow = page.Locator("[data-testid='linkedin-update']", new() { HasText = pageText });
        var comment = pageRow.Locator("[data-testid='linkedin-update-comment']");
        await Expect(comment).ToContainTextAsync("Canine Development");
        await Expect(comment).ToContainTextAsync("Try Assure on your own code: https://assure.canine.dev/");
        await Expect(pageRow.Locator("[data-testid='linkedin-update-comment-state']")).ToHaveTextAsync("First comment: goes out right after the post.");
        await Shot(page, "linkedin-update-first-comment.png", "main");
        var planned = await mcp.Call("list_linkedin_updates", new JsonObject { ["siteId"] = siteId });
        var theirs = planned["updates"]!.AsArray().Single(u => u!["firstLine"]!.GetValue<string>() == pageText)!;
        Assert.Equal(("Try Assure on your own code: https://assure.canine.dev/", "Waiting"),
            (theirs["firstComment"]!["text"]!.GetValue<string>(), theirs["firstComment"]!["state"]!.GetValue<string>()));

        // An update with a video: the film is uploaded over the REST route, as a file too large for a tool call is, and
        // the preview plays the uploaded file with its title under it.
        using var rest = new HttpClient { BaseAddress = new Uri(fixture.BaseUrl) };
        rest.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", EditorFixture.AuthoringToken);
        using var film = new ByteArrayContent(new byte[80_000]);
        film.Headers.ContentType = new MediaTypeHeaderValue("video/mp4");
        film.Headers.Add("X-Filename", "film.mp4");
        using var stored = await rest.PostAsync("/api/authoring/assets", film);
        var filmId = JsonNode.Parse(await stored.Content.ReadAsStringAsync())!["assetId"]!.GetValue<string>();
        var filmText = $"Zero {Guid.NewGuid():N}"[..20];
        var withFilm = await mcp.Call("schedule_linkedin_update", new JsonObject
        {
            ["siteId"] = siteId, ["sender"] = "jimmy", ["text"] = filmText, ["images"] = new JsonArray(),
            ["video"] = new JsonObject { ["assetId"] = filmId, ["title"] = "The film" },
            ["publishAt"] = DateTimeOffset.UtcNow.AddDays(5).ToOffset(TimeSpan.FromHours(1)).ToString("yyyy-MM-ddTHH:mm:sszzz"),
        });
        Assert.True(withFilm["ok"]!.GetValue<bool>(), withFilm.ToJsonString());
        var player = page.Locator("[data-testid='linkedin-update']", new() { HasText = filmText }).Locator("[data-testid='linkedin-update-video']");
        await Expect(player).ToBeVisibleAsync();
        await Expect(player).ToHaveAttributeAsync("aria-label", "The film");
        using var played = await rest.GetAsync(await player.GetAttributeAsync("src"));
        Assert.Equal(("video/mp4", 80_000L), (played.Content.Headers.ContentType!.MediaType, played.Content.Headers.ContentLength));

        // A repost: the member's own text, and under it the page's post as LinkedIn shows a reposted one.
        var ownWords = $"Our AI asks first {Guid.NewGuid():N}"[..28];
        var repost = await mcp.Call("schedule_linkedin_update", new JsonObject
        {
            ["siteId"] = siteId, ["sender"] = "jimmy", ["text"] = ownWords, ["images"] = new JsonArray(),
            ["repostOf"] = withComment["updateId"]!.GetValue<string>(),
            ["publishAt"] = DateTimeOffset.UtcNow.AddDays(4).AddMinutes(15).ToOffset(TimeSpan.FromHours(1)).ToString("yyyy-MM-ddTHH:mm:sszzz"),
        });
        Assert.True(repost["ok"]!.GetValue<bool>(), repost.ToJsonString());
        var reposted = page.Locator("[data-testid='linkedin-update']", new() { HasText = ownWords }).Locator("[data-testid='linkedin-update-reposted']");
        await Expect(reposted).ToContainTextAsync("Canine Development");
        await Expect(reposted).ToContainTextAsync(pageText);
        await Expect(reposted.GetByRole(AriaRole.Img, new() { Name = "The Assure board" })).ToBeVisibleAsync();
        await Shot(page, "linkedin-update-repost.png", "main");

        await page.GotoAsync("/");
        await page.WaitForInteractive();
        await Expect(page.Locator("[data-testid='site-linkedin']").First).ToBeVisibleAsync();
    }

    private const string OnePixelPng =
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkaPhfDwAEhQGAhKmMIQAAAABJRU5ErkJggg==";

    private static async Task Shot(IPage page, string name, string selector)
    {
        if (Environment.GetEnvironmentVariable("IMPRINT_E2E_SHOTS") is { Length: > 0 } shots)
        {
            await page.Locator(selector).ScrollIntoViewIfNeededAsync();
            await page.ScreenshotAsync(new() { Path = Path.Combine(shots, name), FullPage = true });
        }
    }
}
