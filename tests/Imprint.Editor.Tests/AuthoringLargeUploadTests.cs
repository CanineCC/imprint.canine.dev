using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace Imprint.Editor.Tests;

/// <summary>
/// A film is larger than the web server's own request limit (30,000,000 bytes), and the library takes up to 500 MB:
/// the upload route has to take what the library takes, or a film can only be uploaded by hand in the editor.
/// </summary>
public sealed class AuthoringLargeUploadTests(AuthoringPostApiHost host) : IClassFixture<AuthoringPostApiHost>
{
    [Fact]
    public async Task A_file_larger_than_the_web_servers_own_limit_is_stored()
    {
        using var content = new ByteArrayContent(new byte[31_000_000]);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/authoring/assets") { Content = content };
        request.Headers.Add("X-Filename", "large.pdf");

        using var response = await host.Client.SendAsync(request);

        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{(int)response.StatusCode}: {text}");
        Assert.NotEmpty(JsonDocument.Parse(text).RootElement.GetProperty("assetId").GetString()!);
    }
}
