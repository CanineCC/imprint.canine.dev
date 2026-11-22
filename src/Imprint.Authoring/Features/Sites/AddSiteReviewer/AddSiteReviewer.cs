using Imprint.Authoring.Domain;
using Imprint.EventSourcing;

namespace Imprint.Authoring.Features.Sites.AddSiteReviewer;

/// <summary>
/// Names a further public-relations reviewer beside the site's others. Email shape, duplicates and the cap
/// are validated by the aggregate, whose messages are already written for humans.
/// </summary>
public sealed record AddSiteReviewer(SiteId SiteId, string? Name, string Email) : ICommand;
