namespace Imprint.Authoring.Domain.Sites;

/// <summary>
/// One person who clears posts on a site before they go public. A site may name several: each of them is
/// mailed when a post is submitted, and any one of them may approve it, send it back or sign a live article.
/// The email is the login they sign in with; the name is what a signed article prints.
/// </summary>
public sealed record SiteReviewer(string? Name, string Email)
{
    /// <summary>The name, or the email when no name was given: what the editor shows.</summary>
    public string Label => Name is { Length: > 0 } name ? name : Email;

    /// <summary>Several words as one phrase for a sentence: "A", "A or B", "A, B or C".</summary>
    public static string Join(IReadOnlyList<string> words, string conjunction) => words.Count switch
    {
        0 => "",
        1 => words[0],
        _ => $"{string.Join(", ", words.Take(words.Count - 1))} {conjunction} {words[^1]}",
    };
}
