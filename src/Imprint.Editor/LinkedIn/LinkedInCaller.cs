using System.Net;

namespace Imprint.Editor.LinkedIn;

/// <summary>The app and the token a sender's calls go out with. A member's token is used as it is; a page's is
/// renewed once when LinkedIn answers 401, which proves the call did nothing, and the call is made again. Shared by
/// a page's updates (<see cref="LinkedInUpdateClient"/>) and its comments (<see cref="LinkedInPageComments"/>).</summary>
internal sealed class LinkedInCaller(LinkedInOptions app, string token, LinkedInPageConnection? page)
{
    public LinkedInOptions App => app;

    public bool IsPage => page is not null;

    private string Token { get; set; } = token;

    public async Task<HttpResponseMessage> Send(HttpClient http, Func<string, HttpRequestMessage> build, CancellationToken ct)
    {
        HttpResponseMessage response;
        using (var request = build(Token))
        {
            response = await http.SendAsync(request, ct);
        }

        if (page is null || response.StatusCode != HttpStatusCode.Unauthorized
            || await page.AccessToken(rejected: Token, ct) is not { } fresh)
        {
            return response;
        }

        response.Dispose();
        Token = fresh;
        using var again = build(Token);
        return await http.SendAsync(again, ct);
    }
}
