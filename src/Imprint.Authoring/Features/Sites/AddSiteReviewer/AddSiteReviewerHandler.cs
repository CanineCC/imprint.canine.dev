using Imprint.Authoring.Domain.Sites;
using Imprint.EventSourcing;

namespace Imprint.Authoring.Features.Sites.AddSiteReviewer;

public sealed class AddSiteReviewerHandler(IAggregateStore store) : ICommandHandler<AddSiteReviewer>
{
    public async Task<Result> Handle(AddSiteReviewer cmd, CancellationToken ct)
    {
        var site = await store.Load<Site>(cmd.SiteId.Stream, ct);
        site.AddReviewer(cmd.Name, cmd.Email);
        await store.Save(site, ct);
        return Result.Ok();
    }
}
