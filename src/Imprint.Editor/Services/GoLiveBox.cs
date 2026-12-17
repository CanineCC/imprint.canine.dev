using Imprint.Authoring.Domain.Posts;

namespace Imprint.Editor.Services;

/// <summary>
/// What the post editor's "Go live" box says, read at the moment a decision button is pressed.
///
/// <para><b>Why not the last change event.</b> A datetime-local hands Blazor its value only when the entry is
/// complete. In Firefox the picker sets the date and leaves the time blank, so a reviewer who picks "tomorrow"
/// sees tomorrow in the box while the input's value is "" and no change ever reaches the server. Reading ""
/// as "to be decided" is how two posts approved for tomorrow went out at once (incident 2026-12-17). An empty
/// box is "to be decided" only when the browser says it is really empty; an entry it cannot complete is an
/// error that stops the action.</para>
/// </summary>
/// <param name="At">The instant, in the editorial zone; null for "to be decided".</param>
/// <param name="Error">Why the box cannot be used; null when it can.</param>
public sealed record GoLiveBox(DateTimeOffset? At, string? Error)
{
    public bool IsValid => Error is null;

    /// <param name="value">The input's value ("yyyy-MM-ddTHH:mm", or "").</param>
    /// <param name="incomplete">The browser's validity.badInput: something typed or picked that is not a whole
    /// date and time.</param>
    public static GoLiveBox Read(string? value, bool incomplete)
    {
        var text = value?.Trim() ?? "";
        if (incomplete)
        {
            return new(null, "The go-live box is not complete: give both a date and a time, or press TBD to leave it open.");
        }

        if (text.Length == 0)
        {
            return new(null, null);
        }

        return DateTime.TryParse(text, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out var local)
            ? new(EditorialTime.FromLocal(local), null)
            : new(null, $"'{text}' is not a date and time: give both, or press TBD to leave it open.");
    }
}
