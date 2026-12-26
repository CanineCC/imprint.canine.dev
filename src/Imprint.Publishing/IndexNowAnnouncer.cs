using System.Net;
using System.Net.Http.Json;
using Imprint.Authoring.Domain;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Imprint.Publishing;

/// <summary>
/// Tells the search engines behind IndexNow (Bing and others; Google does not take part) which pages a publish added,
/// changed or removed, so they need not wait for the next crawl.
/// </summary>
/// <remarks>
/// <para>
/// A publish only hands its pages over (<see cref="Announce"/>) and never waits: nothing that happens here can fail or
/// slow a publish. What cannot be delivered is tried again a few times and then dropped with a warning, because the
/// sitemap lists the same pages.
/// </para>
/// <para>
/// ★ THE SITE HAS TO ANSWER WITH ITS OWN KEY FIRST. A copy of the data on another machine, or an address that does not
/// point here yet, would otherwise announce pages nobody can read.
/// </para>
/// </remarks>
public sealed class IndexNowAnnouncer(
    IHttpClientFactory http, IndexNowOptions options, ILogger<IndexNowAnnouncer> logger) : BackgroundService
{
    public const string HttpClientName = "indexnow";

    private sealed class Waiting
    {
        public required string Key { get; init; }
        public HashSet<string> Urls { get; } = new(StringComparer.Ordinal);
        public int Tries { get; set; }
    }

    private enum Outcome { Delivered, TryAgain, Refused }

    private readonly Lock _gate = new();
    private readonly Dictionary<Uri, Waiting> _waiting = [];
    private readonly SemaphoreSlim _news = new(0, 1);

    /// <summary>Hand over the root-relative paths of a site's changed pages. Returns at once.</summary>
    public void Announce(SiteId site, string? baseUrl, IReadOnlyCollection<string> paths)
    {
        if (paths.Count == 0
            || !Uri.TryCreate(baseUrl, UriKind.Absolute, out var origin)
            || origin.Scheme != Uri.UriSchemeHttps)
        {
            return;
        }

        lock (_gate)
        {
            if (!_waiting.TryGetValue(origin, out var waiting))
            {
                _waiting[origin] = waiting = new Waiting { Key = IndexNowKey.For(site) };
            }

            waiting.Urls.UnionWith(paths.Select(path => new Uri(origin, path).AbsoluteUri));
            if (_news.CurrentCount == 0)
            {
                _news.Release();
            }
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var retryAfter = Timeout.InfiniteTimeSpan;
        try
        {
            while (true)
            {
                if (await _news.WaitAsync(retryAfter, stoppingToken))
                {
                    await Task.Delay(options.Gather, stoppingToken);
                }

                var tries = await SendWaiting(stoppingToken);
                retryAfter = tries == 0
                    ? Timeout.InfiniteTimeSpan
                    : options.RetryAfter * Math.Pow(2, tries - 1);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal shutdown.
        }
    }

    /// <summary>Sends everything that waits; returns the fewest tries among what still waits, 0 when nothing does.</summary>
    private async Task<int> SendWaiting(CancellationToken ct)
    {
        List<(Uri Origin, Waiting Waiting)> due;
        lock (_gate)
        {
            due = [.. _waiting.Select(pair => (pair.Key, pair.Value))];
            _waiting.Clear();
        }

        foreach (var (origin, waiting) in due)
        {
            var (outcome, why) = await Send(origin, waiting, ct);
            waiting.Tries++;
            if (outcome == Outcome.Delivered)
            {
                logger.LogInformation("Told IndexNow about {Count} changed page(s) on {Host}.", waiting.Urls.Count, origin.Host);
            }
            else if (outcome == Outcome.Refused || waiting.Tries >= options.Tries)
            {
                logger.LogWarning(
                    "IndexNow was not told about {Count} changed page(s) on {Host}: {Why} The sitemap still lists them.",
                    waiting.Urls.Count, origin.Host, why);
            }
            else
            {
                PutBack(origin, waiting);
            }
        }

        lock (_gate)
        {
            return _waiting.Count == 0 ? 0 : Math.Max(1, _waiting.Values.Min(waiting => waiting.Tries));
        }
    }

    private void PutBack(Uri origin, Waiting waiting)
    {
        lock (_gate)
        {
            // Changes handed over while the message was on its way join it.
            if (_waiting.TryGetValue(origin, out var newer))
            {
                waiting.Urls.UnionWith(newer.Urls);
            }

            _waiting[origin] = waiting;
        }
    }

    private async Task<(Outcome Outcome, string Why)> Send(Uri origin, Waiting waiting, CancellationToken ct)
    {
        try
        {
            using var client = http.CreateClient(HttpClientName);
            var keyLocation = new Uri(origin, "/" + waiting.Key + ".txt");
            using (var answer = await client.GetAsync(keyLocation, ct))
            {
                if (!answer.IsSuccessStatusCode
                    || (await answer.Content.ReadAsStringAsync(ct)).Trim() != waiting.Key)
                {
                    return (Outcome.TryAgain, "the site does not answer with its own key file.");
                }
            }

            foreach (var urls in waiting.Urls.Order(StringComparer.Ordinal).Chunk(options.UrlsPerMessage))
            {
                using var answer = await client.PostAsJsonAsync(
                    options.Endpoint,
                    new { host = origin.Host, key = waiting.Key, keyLocation = keyLocation.AbsoluteUri, urlList = urls },
                    ct);
                if (!answer.IsSuccessStatusCode)
                {
                    // 403 is also how a key is met the first time: the message is refused, and the key file is fetched a
                    // second later (seen on codeassuranceindex.info, 26 Dec 2026). The same message is taken afterwards.
                    var again = answer.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.Forbidden
                        || (int)answer.StatusCode >= 500;
                    return (again ? Outcome.TryAgain : Outcome.Refused, $"it answered {(int)answer.StatusCode}.");
                }
            }

            return (Outcome.Delivered, "");
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            return (Outcome.TryAgain, e.Message);
        }
    }

    public override void Dispose()
    {
        _news.Dispose();
        base.Dispose();
    }
}
