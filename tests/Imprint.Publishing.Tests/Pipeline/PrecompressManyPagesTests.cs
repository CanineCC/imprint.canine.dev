using System.IO.Compression;
using Imprint.Authoring.Domain;
using Imprint.Authoring.Domain.Pages;
using Imprint.Authoring.Syndication;
using Microsoft.Extensions.DependencyInjection;

namespace Imprint.Publishing.Tests.Pipeline;

/// <summary>
/// Compression runs in parallel batches (a navigation edit on the CAI site re-compressed 27,102 pages one at a time
/// for 16 minutes). Every page across more than one batch must still get both siblings, each holding exactly its page.
/// </summary>
public sealed class PrecompressManyPagesTests
{
    [Fact]
    public async Task Every_page_across_several_batches_gets_siblings_that_decompress_to_it()
    {
        await using var host = new PublishingTestHost();
        var scenario = await TemplatedSiteScenario.Build(host);
        var store = host.Services.GetRequiredService<SyndicatedPageStore>();
        const int pages = 1100; // more than two batches of 512
        for (var i = 0; i < pages; i++)
        {
            store.Upsert(Page(scenario.SiteId, $"surveys/github/acme/repo-{i}", $"Repository number {i}"));
        }

        await host.Publisher.Synchronize();

        for (var i = 0; i < pages; i += 97)
        {
            var html = host.ReadBytes($"surveys/github/acme/repo-{i}/index.html");
            Assert.Equal(html, Inflate(new BrotliStream(File.OpenRead(host.FullPath($"surveys/github/acme/repo-{i}/index.html.br")), CompressionMode.Decompress)));
            Assert.Equal(html, Inflate(new GZipStream(File.OpenRead(host.FullPath($"surveys/github/acme/repo-{i}/index.html.gz")), CompressionMode.Decompress)));
        }

        Assert.Equal(
            host.FilesMatching("surveys/github/acme/", "index.html").Count,
            host.FilesMatching("surveys/github/acme/", "index.html.br").Count);
    }

    private static byte[] Inflate(Stream stream)
    {
        using (stream)
        using (var buffer = new MemoryStream())
        {
            stream.CopyTo(buffer);
            return buffer.ToArray();
        }
    }

    private static SyndicatedPage Page(SiteId siteId, string path, string heading) =>
        new(siteId, path,
            LocalizedText.Of(PublishingTestHost.En, heading),
            LocalizedText.Empty,
            LocalizedText.Of(PublishingTestHost.En, "One repository."),
            new SectionNode
            {
                Id = NodeId.New(),
                Children = NodeList.Of([
                    new RichTextNode { Id = NodeId.New(), Html = LocalizedText.Of(PublishingTestHost.En, $"<p>{heading}.</p>") },
                ]),
            },
            $"hash-{path}",
            DateTimeOffset.UtcNow);
}
