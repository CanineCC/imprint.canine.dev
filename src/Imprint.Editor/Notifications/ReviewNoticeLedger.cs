using System.Text.Json;

namespace Imprint.Editor.Notifications;

/// <summary>What the reviewers have been told about one submission.</summary>
/// <param name="Submission">The submission's position in the log. A new submission of the same post starts over.</param>
/// <param name="Delivered">When each mail about it was accepted by the relay: the request, then the reminders.</param>
/// <param name="FailedAt">The newest attempt the relay refused, until one is accepted.</param>
public sealed record ReviewNotice(long Submission, IReadOnlyList<DateTimeOffset> Delivered, DateTimeOffset? FailedAt = null);

public enum ReviewNoticeDue
{
    Nothing,
    Request,
    Reminder,
}

/// <summary>When a waiting post is mailed about: at once, after three days, and then every week until somebody
/// answers. A mail the relay refused is tried again after a quarter of an hour.</summary>
public static class ReviewNoticeSchedule
{
    public static readonly TimeSpan FirstReminder = TimeSpan.FromDays(3);
    public static readonly TimeSpan NextReminders = TimeSpan.FromDays(7);
    public static readonly TimeSpan RetryAfter = TimeSpan.FromMinutes(15);

    public static ReviewNoticeDue DueAt(DateTimeOffset now, long submission, ReviewNotice? notice)
    {
        if (notice is null || notice.Submission != submission)
        {
            return ReviewNoticeDue.Request;
        }

        if (notice.FailedAt is { } failed && now < failed + RetryAfter)
        {
            return ReviewNoticeDue.Nothing;
        }

        if (notice.Delivered.Count == 0)
        {
            return ReviewNoticeDue.Request;
        }

        var wait = notice.Delivered.Count == 1 ? FirstReminder : NextReminders;
        return now >= notice.Delivered[^1] + wait ? ReviewNoticeDue.Reminder : ReviewNoticeDue.Nothing;
    }
}

/// <summary>
/// The notices in one file in the data directory. On disk, because it has to survive a restart in both
/// directions: a submission made while the editor was restarting is still mailed, and one mailed yesterday is
/// not mailed again. Not an event: a mail is nothing the post's author did.
/// </summary>
public sealed class ReviewNoticeLedger(string dataDirectory)
{
    private readonly string _path = Path.Combine(dataDirectory, "review-notices.json");

    /// <summary>False on the first run ever, when nothing is known about the submissions already in the log.</summary>
    public bool Exists => File.Exists(_path);

    public Dictionary<string, ReviewNotice> Read() =>
        Exists ? JsonSerializer.Deserialize<Dictionary<string, ReviewNotice>>(File.ReadAllText(_path)) ?? [] : [];

    public void Write(IReadOnlyDictionary<string, ReviewNotice> notices)
    {
        Directory.CreateDirectory(dataDirectory);
        var temporary = _path + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(notices));
        File.Move(temporary, _path, overwrite: true);
    }
}
