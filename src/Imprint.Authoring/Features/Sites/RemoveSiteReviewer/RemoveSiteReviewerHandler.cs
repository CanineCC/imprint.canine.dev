using Imprint.Authoring.Domain.Sites;
using Imprint.EventSourcing;

namespace Imprint.Authoring.Features.Sites.RemoveSiteReviewer;

public sealed class RemoveSiteReviewerHandler(IAggregateStore store) : ICommandHandler<RemoveSiteReviewer>
{
    public async Task<Result> Handle(RemoveSiteReviewer cmd, CancellationToken ct)
    {
        var site = await store.Load<Site>(cmd.SiteId.Stream, ct);
        site.RemoveReviewer(cmd.Email);
        await store.Save(site, ct);
        return Result.Ok();
    }
}
