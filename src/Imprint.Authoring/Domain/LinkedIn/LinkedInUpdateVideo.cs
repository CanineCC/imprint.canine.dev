namespace Imprint.Authoring.Domain.LinkedIn;

/// <summary>The video on a LinkedIn update: a media asset (an MP4) and its title, which LinkedIn takes instead of alt text.</summary>
public sealed record LinkedInUpdateVideo(AssetId AssetId, string Title)
{
    /// <summary>The smallest and largest file LinkedIn takes, and the one format (Videos API, "Video File Size Specifications").</summary>
    public const long MinBytes = 75_000;
    public const long MaxBytes = 500L * 1024 * 1024;
    public const string ContentType = "video/mp4";
}
