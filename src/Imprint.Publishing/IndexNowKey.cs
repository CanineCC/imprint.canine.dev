using System.Security.Cryptography;
using System.Text;
using Imprint.Authoring.Domain;

namespace Imprint.Publishing;

/// <summary>
/// The key a site proves itself with to IndexNow (docs/publishing.md §IndexNow): the protocol asks for a text file at
/// the site's root that is named after the key and holds it. The key is public by design, so it is derived from the
/// site's id instead of stored: every publish writes the same file, and nothing has to be set up or kept secret.
/// </summary>
public static class IndexNowKey
{
    public static string For(SiteId site) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("imprint-indexnow:" + site.Compact)))[..32];

    public static string FileFor(SiteId site) => For(site) + ".txt";
}
