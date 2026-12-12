using System.Net;
using System.Net.Sockets;
using Imprint.Authoring.Domain;
using Imprint.Authoring.Domain.Posts.Events;
using Imprint.Authoring.Domain.Sites.Events;
using Imprint.Authoring.Projections;
using Imprint.Editor.Notifications;
using Imprint.EventSourcing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace Imprint.Editor.Tests;

/// <summary>
/// The mails about a post that waits for review, through the real relay to a mail server on the loopback: one when
/// it is submitted, a reminder after three days and then weekly, until somebody answers. A refused mail is tried
/// again, and a restart neither loses one nor repeats one.
/// </summary>
public sealed class ReviewMailerTests : IDisposable
{
    private static readonly DateTimeOffset Start = new(2026, 12, 12, 9, 0, 0, TimeSpan.Zero);

    private readonly DirectoryInfo _data = Directory.CreateTempSubdirectory("imprint-review-");
    private readonly MailServer _server = new();
    private readonly Clock _clock = new();
    private readonly PostReviewQueue _queue = new();
    private readonly PostList _posts = new();
    private readonly SiteOverview _sites = new();
    private readonly SiteId _site = SiteId.New();
    private readonly Dictionary<string, long> _versions = [];
    private long _position;

    public ReviewMailerTests()
    {
        OnSite(new SiteCreated(_site, "Resource Center", new Locale("en")));
        OnSite(new SiteReviewerAdded("Ada", "ada@example.com"));
        OnSite(new SiteReviewerAdded("Grace", "grace@example.com"));
    }

    [Fact]
    public async Task A_submission_is_mailed_once_to_every_reviewer_and_then_reminded_about_until_it_is_answered()
    {
        await Pass(); // the first run ever: nothing is waiting
        var post = Submitted("Outlook");

        await Pass();
        await PassAfter(TimeSpan.FromDays(3) - TimeSpan.FromMinutes(1));
        Assert.Single(_server.Mails);
        Assert.Contains("ada@example.com", _server.Mails[0], StringComparison.Ordinal);
        Assert.Contains("grace@example.com", _server.Mails[0], StringComparison.Ordinal);
        Assert.Contains("Review requested: Outlook", _server.Mails[0], StringComparison.Ordinal);

        await PassAfter(TimeSpan.FromMinutes(1));
        Assert.Equal(2, _server.Mails.Count);
        Assert.Contains("Still waiting for review: Outlook", _server.Mails[1], StringComparison.Ordinal);

        await PassAfter(TimeSpan.FromDays(6));
        Assert.Equal(2, _server.Mails.Count);
        await PassAfter(TimeSpan.FromDays(1));
        Assert.Equal(3, _server.Mails.Count);

        OnPost(post, new PostChangesRequested("Shorter."));
        await PassAfter(TimeSpan.FromDays(30));
        Assert.Equal(3, _server.Mails.Count);

        OnPost(post, new PostSubmittedForReview(null, null));
        await Pass();
        Assert.Equal(4, _server.Mails.Count);
        Assert.Contains("Review requested: Outlook", _server.Mails[3], StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_refused_mail_is_tried_again_and_not_every_tick()
    {
        await Pass();
        Submitted("Outlook");
        _server.Refuses = true;

        await Pass();
        await PassAfter(TimeSpan.FromMinutes(1));
        Assert.Equal(1, _server.Refused);

        _server.Refuses = false;
        await PassAfter(TimeSpan.FromMinutes(15));
        await PassAfter(TimeSpan.FromMinutes(15));
        Assert.Single(_server.Mails);
        Assert.Contains("Review requested", _server.Mails[0], StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_post_already_waiting_when_the_ledger_is_new_is_reminded_about_not_announced()
    {
        Submitted("Outlook");

        await Pass();
        await Pass();
        Assert.Empty(_server.Mails);

        await PassAfter(TimeSpan.FromDays(3));
        Assert.Contains("Still waiting for review", Assert.Single(_server.Mails), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_archived_site_is_not_mailed_about()
    {
        await Pass();
        Submitted("Outlook");
        OnSite(new SiteArchived());

        await Pass();
        await PassAfter(TimeSpan.FromDays(30));

        Assert.Empty(_server.Mails);
    }

    public void Dispose()
    {
        _server.Dispose();
        _data.Delete(recursive: true);
    }

    // A new mailer each pass, reading the ledger from disk: every pass is also a restart.
    private Task Pass()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Contact:Smtp:Host"] = "127.0.0.1",
            ["Contact:Smtp:Port"] = _server.Port.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["Contact:Smtp:UseSsl"] = "false",
            ["Contact:From"] = "imprint@example.com",
            ["ImprintBaseUrl"] = "https://imprint.example.com/",
        }).Build();
        var mailer = new ReviewMailer(
            null!, _queue, _posts, _sites, new SmtpRelay(configuration, NullLogger<SmtpRelay>.Instance),
            new ReviewNoticeLedger(_data.FullName), configuration, _clock, NullLogger<ReviewMailer>.Instance);
        return mailer.Notify(TestContext.Current.CancellationToken);
    }

    private Task PassAfter(TimeSpan time)
    {
        _clock.Now += time;
        return Pass();
    }

    private PostId Submitted(string title)
    {
        var post = PostId.New();
        OnPost(post, new PostCreated(post, _site, title.ToLowerInvariant(), new Locale("en"), title));
        OnPost(post, new PostSubmittedForReview(null, "Please read it."));
        return post;
    }

    private void OnSite(object @event) => Apply($"site-{_site.Compact}", @event);

    private void OnPost(PostId post, object @event) => Apply($"post-{post.Compact}", @event);

    private void Apply(string stream, object @event)
    {
        var version = _versions[stream] = _versions.GetValueOrDefault(stream) + 1;
        var stored = new StoredEvent(
            ++_position, stream, version, @event.GetType().Name, @event,
            new EventMetadata("service:test", _clock.Now, Guid.Empty, Guid.Empty));
        _sites.Apply(stored);
        _posts.Apply(stored);
        _queue.Apply(stored);
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = Start;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    /// <summary>Just enough SMTP for the relay's client, on a port of its own.</summary>
    private sealed class MailServer : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);

        public MailServer()
        {
            _listener.Start();
            _ = Accept();
        }

        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

        /// <summary>Each accepted message: its recipients, then its text.</summary>
        public List<string> Mails { get; } = [];

        public bool Refuses { get; set; }

        public int Refused { get; private set; }

        public void Dispose() => _listener.Stop();

        private async Task Accept()
        {
            while (true)
            {
                TcpClient client;
                try
                {
                    client = await _listener.AcceptTcpClientAsync();
                }
                catch (Exception e) when (e is SocketException or ObjectDisposedException)
                {
                    return;
                }

                using (client)
                {
                    await Converse(client.GetStream());
                }
            }
        }

        private async Task Converse(NetworkStream stream)
        {
            using var reader = new StreamReader(stream);
            await using var writer = new StreamWriter(stream) { NewLine = "\r\n", AutoFlush = true };
            await writer.WriteLineAsync("220 test");
            var message = "";
            while (await reader.ReadLineAsync() is { } line)
            {
                if (line.StartsWith("MAIL", StringComparison.Ordinal) && Refuses)
                {
                    Refused++;
                    await writer.WriteLineAsync("451 not now");
                }
                else if (line.StartsWith("RCPT", StringComparison.Ordinal))
                {
                    message += line + "\n";
                    await writer.WriteLineAsync("250 ok");
                }
                else if (line == "DATA")
                {
                    await writer.WriteLineAsync("354 go on");
                    while (await reader.ReadLineAsync() is { } text && text != ".")
                    {
                        message += text + "\n";
                    }

                    Mails.Add(message);
                    message = "";
                    await writer.WriteLineAsync("250 ok");
                }
                else if (line == "QUIT")
                {
                    await writer.WriteLineAsync("221 bye");
                    return;
                }
                else
                {
                    await writer.WriteLineAsync("250 ok");
                }
            }
        }
    }
}
