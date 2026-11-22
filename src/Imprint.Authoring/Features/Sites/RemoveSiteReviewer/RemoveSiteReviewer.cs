using Imprint.Authoring.Domain;
using Imprint.EventSourcing;

namespace Imprint.Authoring.Features.Sites.RemoveSiteReviewer;

/// <summary>Takes one public-relations reviewer off the site; the others keep reviewing.</summary>
public sealed record RemoveSiteReviewer(SiteId SiteId, string Email) : ICommand;
