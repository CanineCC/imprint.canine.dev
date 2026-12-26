namespace Imprint.Publishing;

/// <summary>How <see cref="IndexNowAnnouncer"/> talks to IndexNow. The defaults are the ones to run with.</summary>
public sealed record IndexNowOptions
{
    /// <summary>One address is enough: a participating engine shares what it receives with the others.</summary>
    public Uri Endpoint { get; init; } = new("https://api.indexnow.org/indexnow");

    /// <summary>How long changes are gathered before they are sent, so an editing session is one message.</summary>
    public TimeSpan Gather { get; init; } = TimeSpan.FromMinutes(2);

    /// <summary>The wait before the second try; every further wait is twice the one before.</summary>
    public TimeSpan RetryAfter { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>Tries in all before the changes are given up. The sitemap still lists the pages.</summary>
    public int Tries { get; init; } = 5;

    /// <summary>The protocol's own limit for one message.</summary>
    public int UrlsPerMessage { get; init; } = 10_000;
}
