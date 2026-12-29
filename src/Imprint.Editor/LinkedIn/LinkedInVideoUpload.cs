using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;
using Imprint.Authoring.Features.LinkedIn;

namespace Imprint.Editor.LinkedIn;

/// <summary>
/// A video through LinkedIn's Videos API: LinkedIn says which parts it wants, each part goes up and answers with an
/// id, the parts are joined, and LinkedIn prepares the video before a post can show it. Nothing is on LinkedIn until
/// the post is made, so whatever goes wrong here, a lost connection too, is a refusal that says so and never an
/// unknown result a person has to look into.
/// </summary>
internal sealed class LinkedInVideoUpload(HttpClient http, LinkedInCaller caller, ILogger logger, TimeProvider clock)
{
    private static readonly TimeSpan AskEvery = TimeSpan.FromSeconds(5);

    // Well inside the two hours an update may be late, and longer than LinkedIn takes for a few minutes' film.
    private static readonly TimeSpan GiveUpAfter = TimeSpan.FromMinutes(10);

    private sealed record Part(string Url, long First, long Last);

    private string Videos => $"{caller.App.ApiBase.TrimEnd('/')}/rest/videos";

    /// <summary>The video's URN once a post may carry it, or why it could not go up.</summary>
    public async Task<(string? Urn, LinkedInSendResult? Refusal)> Send(string owner, Stream film, CancellationToken ct)
    {
        try
        {
            return await Upload(owner, film, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException or InvalidOperationException or FormatException)
        {
            logger.LogWarning(ex, "A video did not reach LinkedIn");
            return (null, Refused($"the video did not reach it ({ex.GetType().Name}: {ex.Message})", LinkedInAnswers.Wait(null, clock.GetUtcNow())));
        }
    }

    private async Task<(string? Urn, LinkedInSendResult? Refusal)> Upload(string owner, Stream film, CancellationToken ct)
    {
        using var begun = await Post("initializeUpload", new JsonObject
        {
            ["owner"] = owner, ["fileSizeBytes"] = film.Length, ["uploadCaptions"] = false, ["uploadThumbnail"] = false,
        }, ct);
        if (!begun.IsSuccessStatusCode)
        {
            return (null, Refused(begun, "starting a video upload"));
        }

        var value = JsonNode.Parse(await begun.Content.ReadAsStringAsync(ct))?["value"];
        var parts = (value?["uploadInstructions"]?.AsArray() ?? []).Select(p => new Part(
            p!["uploadUrl"]!.GetValue<string>(), p["firstByte"]!.GetValue<long>(), p["lastByte"]!.GetValue<long>())).ToList();
        if (value?["video"]?.GetValue<string>() is not { Length: > 0 } urn || !Covers(parts, film.Length))
        {
            return (null, Refused("its answer did not say where the whole video goes", null));
        }

        var ids = new JsonArray();
        foreach (var part in parts)
        {
            var bytes = new byte[part.Last - part.First + 1];
            film.Position = part.First;
            await film.ReadExactlyAsync(bytes, ct);
            using var stored = await caller.Send(http, token => Put(part.Url, bytes, token), ct);
            if (!stored.IsSuccessStatusCode)
            {
                return (null, Refused(stored, "uploading a part of the video"));
            }

            // Not Headers.ETag: LinkedIn's are paths without quotes, which that property does not read.
            if (!stored.Headers.NonValidated.TryGetValues("ETag", out var etag) || etag.ToString().Trim('"') is not { Length: > 0 } id)
            {
                return (null, Refused("it stored a part of the video without giving it an id", null));
            }

            ids.Add(id);
        }

        using var joined = await Post("finalizeUpload", new JsonObject
        {
            ["video"] = urn, ["uploadToken"] = value["uploadToken"]?.GetValue<string>() ?? "", ["uploadedPartIds"] = ids,
        }, ct);
        return joined.IsSuccessStatusCode ? await Ready(urn, ct) : (null, Refused(joined, "joining the parts of the video"));
    }

    private async Task<(string? Urn, LinkedInSendResult? Refusal)> Ready(string urn, CancellationToken ct)
    {
        var until = clock.GetUtcNow() + GiveUpAfter;
        while (clock.GetUtcNow() < until)
        {
            using var answer = await caller.Send(http, token =>
            {
                var get = new HttpRequestMessage(HttpMethod.Get, $"{Videos}/{Uri.EscapeDataString(urn)}");
                LinkedInUpdateClient.Headers(get, token, caller.App);
                return get;
            }, ct);
            if (answer.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                // The sender may post the video but not ask about it. LinkedIn takes a post whose video is still being
                // prepared and shows it when it is ready (PUBLISH_REQUESTED, Posts API), and refuses one it cannot show.
                logger.LogWarning("LinkedIn does not say whether {Video} is ready: {Status}", urn, (int)answer.StatusCode);
                return (urn, null);
            }

            if (answer.IsSuccessStatusCode && JsonNode.Parse(await answer.Content.ReadAsStringAsync(ct)) is JsonObject video)
            {
                switch (video["status"]?.GetValue<string>())
                {
                    case "AVAILABLE":
                        return (urn, null);
                    case "PROCESSING_FAILED":
                        return (null, Refused($"it could not prepare the video ({video["processingFailureReason"]?.GetValue<string>() ?? "no reason given"})", null));
                }
            }

            await Task.Delay(AskEvery, clock, ct);
        }

        return (null, Refused($"the video was still being prepared after {GiveUpAfter.TotalMinutes:0} minutes", LinkedInAnswers.Wait(null, clock.GetUtcNow())));
    }

    /// <summary>Whether the parts follow each other from the first byte to the last: a hole would make a broken film.</summary>
    private static bool Covers(IReadOnlyList<Part> parts, long length)
    {
        var next = 0L;
        foreach (var part in parts)
        {
            if (part.First != next || part.Last < part.First)
            {
                return false;
            }

            next = part.Last + 1;
        }

        return next == length;
    }

    private Task<HttpResponseMessage> Post(string action, JsonObject request, CancellationToken ct)
    {
        var body = new JsonObject { [action + "Request"] = request };
        return caller.Send(http, token => LinkedInUpdateClient.Json(HttpMethod.Post, $"{Videos}?action={action}", body, token, caller.App), ct);
    }

    private static HttpRequestMessage Put(string url, byte[] bytes, string token)
    {
        var put = new HttpRequestMessage(HttpMethod.Put, url) { Content = new ByteArrayContent(bytes) };
        put.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        put.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return put;
    }

    private LinkedInSendResult Refused(HttpResponseMessage response, string step)
    {
        var status = (int)response.StatusCode;
        logger.LogWarning("LinkedIn refused {Step}: {Status}", step, status);
        return Refused($"LinkedIn refused {step} ({status})", status is 429 or >= 500 ? LinkedInAnswers.Wait(response.Headers.RetryAfter, clock.GetUtcNow()) : null, "");
    }

    // Tried again only with a wait: a film is sent whole each time.
    private static LinkedInSendResult Refused(string what, TimeSpan? retryAfter, string who = "LinkedIn did not get the video ready: ") =>
        new(LinkedInSendStatus.Refused, Reason: $"{who}{what}; nothing was posted.", Retryable: retryAfter is not null, RetryAfter: retryAfter);
}
