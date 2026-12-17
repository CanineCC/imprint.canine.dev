using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Imprint.E2E;

/// <summary>
/// Owner, 2026-12-17: a live article whose words were edited showed "Send for review", and the button failed
/// ("already live"); the only way to get the edited words reviewed was to take the article offline. Changed words on
/// a live article now go to the reviewer while the live version stays, and "Publish changes" puts the approved words
/// live. With sign-in off (as here) the editor treats the visitor as author and reviewer both.
/// </summary>
[Collection("editor")]
public sealed class LivePostChangesTests(EditorFixture fixture)
{
    [Fact]
    public async Task Edited_words_on_a_live_article_are_reviewed_and_published_without_taking_it_offline()
    {
        var page = await fixture.OpenEditor();
        using var mcp = new McpSession(fixture.BaseUrl);
        var site = (await mcp.Call("create_blog", new JsonObject { ["name"] = "Live changes", ["kind"] = "resource-center" }))["siteId"]!.GetValue<string>();
        var post = (await mcp.Call("create_post", new JsonObject
        {
            ["siteId"] = site, ["title"] = "Live changes", ["slug"] = "live-changes", ["locale"] = "en", ["kind"] = "guide",
        }))["postId"]!.GetValue<string>();
        await mcp.Call("set_post_body", new JsonObject { ["postId"] = post, ["markdown"] = "# Hello\n\nLive words.\n", ["locale"] = "en" });
        await Publish(post);
        await mcp.Call("set_site_reviewer", new JsonObject { ["siteId"] = site, ["name"] = "Jimmy", ["email"] = "jimmy@example.com" });
        try
        {
            await ReviewAndPublishChanges(page, mcp, site, post);
        }
        finally
        {
            // The collection shares one editor, and the dashboard's first Posts link may lead to this site: a
            // reviewer left on it would make every later test's direct Publish a refusal.
            await mcp.Call("remove_site_reviewer", new JsonObject { ["siteId"] = site, ["email"] = "jimmy@example.com" });
        }
    }

    private async Task ReviewAndPublishChanges(IPage page, McpSession mcp, string site, string post)
    {
        await page.GotoAsync($"/posts/{post}");
        await page.WaitForInteractive();
        var status = page.Locator("[data-testid='post-status']");
        await Expect(status).ToHaveTextAsync("Published");

        // Live and unsigned: the reviewer signs the live words where they stand.
        await page.ClickAsync("[data-testid='post-sign']");
        await Expect(page.Locator("[data-testid='post-signature-line']")).ToContainTextAsync("Signed by");
        await Expect(page.Locator("[data-testid='post-sign']")).ToHaveCountAsync(0);

        // ---- the author edits the live words: they go to the reviewer, not straight out
        await page.FillAsync("[data-testid='post-body']", "# Hello\n\nLive words, edited after they went out.\n");
        await Expect(status).ToHaveTextAsync("Unpublished changes");
        await Expect(page.Locator("[data-testid='post-publish']")).ToHaveCountAsync(0);
        await page.ClickAsync("[data-testid='post-submit-review']");
        await Expect(page.Locator("[data-testid='post-review-line']")).ToContainTextAsync("The changes are with Jimmy for review");
        await Shot(page, "live-changes-in-review.png");

        // ---- the reviewer approves with no date: "Publish changes" puts them live
        await page.ClickAsync("[data-testid='post-approve']");
        var publishChanges = page.Locator("[data-testid='post-publish']");
        await Expect(publishChanges).ToHaveTextAsync("Publish changes");
        await Expect(page.Locator("[data-testid='post-signature-line']")).ToContainTextAsync("It signs the changes");
        await Shot(page, "live-changes-approved.png");

        await publishChanges.ClickAsync();
        await Expect(status).ToHaveTextAsync("Published");
        await Expect(page.Locator("[data-testid='post-signature-line']")).ToContainTextAsync("Signed by");
        await Expect(page.Locator("[data-testid='post-sign']")).ToHaveCountAsync(0);
        await Shot(page, "live-changes-published.png");

        var live = await mcp.Call("get_post", new JsonObject { ["postId"] = post });
        Assert.Equal("Published", live["post"]!["status"]!.GetValue<string>());

        // ---- words that went out unreviewed (published while the site had no reviewer): the signature names
        // other words, so the reviewer is offered Sign for the live ones.
        await mcp.Call("remove_site_reviewer", new JsonObject { ["siteId"] = site, ["email"] = "jimmy@example.com" });
        await mcp.Call("set_post_body", new JsonObject { ["postId"] = post, ["markdown"] = "# Hello\n\nWords that went out unreviewed.\n", ["locale"] = "en" });
        await Publish(post);
        await mcp.Call("set_site_reviewer", new JsonObject { ["siteId"] = site, ["name"] = "Jimmy", ["email"] = "jimmy@example.com" });

        await page.ReloadAsync();
        await page.WaitForInteractive();
        await Expect(status).ToHaveTextAsync("Published");
        await page.ClickAsync("[data-testid='post-sign']");
        await Expect(page.Locator("[data-testid='post-sign']")).ToHaveCountAsync(0);
        await Expect(page.Locator("[data-testid='post-signature-line']")).ToContainTextAsync("Signed by");
    }

    private async Task Publish(string post)
    {
        using var http = new HttpClient { BaseAddress = new Uri(fixture.BaseUrl) };
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", EditorFixture.AuthoringToken);
        using var response = await http.PostAsync($"/api/authoring/posts/{post}/publish", null);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    }

    private static async Task Shot(IPage page, string name)
    {
        if (Environment.GetEnvironmentVariable("IMPRINT_E2E_SHOTS") is { Length: > 0 } shots)
        {
            await page.ScreenshotAsync(new() { Path = Path.Combine(shots, name), FullPage = true });
        }
    }
}
