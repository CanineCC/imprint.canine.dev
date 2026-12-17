using System.Text.Json;
using Imprint.Authoring.Domain;
using Imprint.Authoring.Domain.Pages;
using Imprint.Authoring.Domain.Posts;
using Imprint.Authoring.Projections;
using Imprint.Editor.Mcp;
using Imprint.EventSourcing;
using Microsoft.Extensions.Configuration;
using SchedulePostCmd = Imprint.Authoring.Features.Posts.SchedulePost.SchedulePost;
using UnpublishPostCmd = Imprint.Authoring.Features.Posts.UnpublishPost.UnpublishPost;

namespace Imprint.Editor.Tests;

/// <summary>
/// The post tools that match the page tools schedule_page_publish and unpublish_page: set, move or cancel a
/// post's go-live time, and take a live post down. Each forwards to the command the editor itself uses (their
/// rules are pinned in the Authoring tests: an approved post is never published before its approved time);
/// pinned here is what the tools send, and that they send nothing when they refuse.
/// </summary>
public sealed class McpPostScheduleTests
{
    private static readonly EventMetadata Meta = new("alice", DateTimeOffset.UnixEpoch, Guid.Empty, Guid.Empty);

    private sealed class FakeDispatcher : ICommandDispatcher
    {
        public List<ICommand> Dispatched { get; } = [];

        public Task<Result> Dispatch(ICommand command, CancellationToken ct = default)
        {
            Dispatched.Add(command);
            return Task.FromResult(Result.Ok());
        }
    }

    private static (PostId Id, PostList Posts) APost()
    {
        var id = PostId.New();
        Slug.TryCreate("hello", out var slug, out _);
        var post = Post.Create(id, SiteId.New(), slug, new Locale("en"), "Hello");
        var posts = new PostList();
        long position = 0, version = 0;
        foreach (var @event in post.UncommittedEvents)
        {
            posts.Apply(new StoredEvent(++position, post.StreamId, ++version, @event.GetType().Name, @event, Meta));
        }

        return (id, posts);
    }

    private static JsonElement Json(object result) => JsonSerializer.SerializeToElement(result);

    private static IConfiguration Config => new ConfigurationBuilder().Build();

    [Fact]
    public async Task Scheduling_sends_the_instant_with_its_offset()
    {
        var (id, posts) = APost();
        var dispatcher = new FakeDispatcher();

        var result = await ImprintAuthoringMcpTools.SchedulePostPublish(id.Compact, "2026-12-18T09:00:00+01:00", dispatcher, Config, posts);

        Assert.True(Json(result).GetProperty("ok").GetBoolean());
        var sent = Assert.IsType<SchedulePostCmd>(Assert.Single(dispatcher.Dispatched));
        Assert.Equal(id, sent.PostId);
        Assert.Equal(new DateTimeOffset(2026, 12, 18, 9, 0, 0, TimeSpan.FromHours(1)), sent.PublishAt);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public async Task Omitting_the_time_cancels_the_schedule(string? publishAt)
    {
        var (id, posts) = APost();
        var dispatcher = new FakeDispatcher();

        var result = await ImprintAuthoringMcpTools.SchedulePostPublish(id.Compact, publishAt, dispatcher, Config, posts);

        Assert.True(Json(result).GetProperty("ok").GetBoolean());
        Assert.Null(Assert.IsType<SchedulePostCmd>(Assert.Single(dispatcher.Dispatched)).PublishAt);
    }

    [Theory]
    [InlineData("tomorrow")]
    [InlineData("2026-12-18T09:00")]
    public async Task A_time_that_is_not_an_instant_with_an_offset_is_refused_and_nothing_is_sent(string publishAt)
    {
        // "2026-12-18T09:00" names no zone: guessing one is how a post goes out an hour early.
        var (id, posts) = APost();
        var dispatcher = new FakeDispatcher();

        var result = await ImprintAuthoringMcpTools.SchedulePostPublish(id.Compact, publishAt, dispatcher, Config, posts);

        Assert.False(Json(result).GetProperty("ok").GetBoolean());
        Assert.Empty(dispatcher.Dispatched);
    }

    [Fact]
    public async Task Unpublishing_sends_the_editors_command()
    {
        var (id, posts) = APost();
        var dispatcher = new FakeDispatcher();

        var result = await ImprintAuthoringMcpTools.UnpublishPost(id.Compact, dispatcher, Config, posts);

        Assert.True(Json(result).GetProperty("ok").GetBoolean());
        Assert.Equal(id, Assert.IsType<UnpublishPostCmd>(Assert.Single(dispatcher.Dispatched)).PostId);
    }

    [Fact]
    public async Task An_unknown_post_is_refused_by_both_tools_and_nothing_is_sent()
    {
        var (_, posts) = APost();
        var dispatcher = new FakeDispatcher();
        var stranger = Guid.NewGuid().ToString("N");

        var scheduled = await ImprintAuthoringMcpTools.SchedulePostPublish(stranger, "2026-12-18T09:00:00+01:00", dispatcher, Config, posts);
        var unpublished = await ImprintAuthoringMcpTools.UnpublishPost(stranger, dispatcher, Config, posts);

        Assert.False(Json(scheduled).GetProperty("ok").GetBoolean());
        Assert.False(Json(unpublished).GetProperty("ok").GetBoolean());
        Assert.Empty(dispatcher.Dispatched);
    }
}
