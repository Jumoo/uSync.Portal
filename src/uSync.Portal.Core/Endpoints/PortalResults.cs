using System.Text.Json;
using System.Text.Json.Nodes;

using uSync.Portal.Sites;

namespace uSync.Portal.Endpoints;

/// <summary>Helpers components use to answer the browser.</summary>
public static class PortalResults
{
    /// <summary>
    ///  A site's own answer: as it came when it succeeded, otherwise only its problem title and
    ///  detail (no stack traces or exception details from a site in debug mode). A site's 401 or
    ///  403 is the portal's API user being refused, not the person: it's passed on as 502.
    /// </summary>
    public static IResult Raw(SiteResponse result)
        => result.IsSuccess
            ? Results.Content(string.IsNullOrEmpty(result.Body) ? "null" : result.Body, "application/json; charset=utf-8", statusCode: result.StatusCode)
            : Results.Json(Problem(result), statusCode: UpstreamStatus(result.StatusCode));

    /// <summary>The status code to answer with for a site's error.</summary>
    public static int UpstreamStatus(int status) => status is 401 or 403 ? StatusCodes.Status502BadGateway : status;

    /// <summary>A site's error answer cut down to <c>{ title, detail, status }</c>.</summary>
    public static object Problem(SiteResponse r)
    {
        string? title = null, detail = null;
        try
        {
            if (JsonNode.Parse(r.Body) is JsonObject json)
            {
                title = (json["title"] as JsonValue)?.TryGetValue<string>(out var t) == true ? t : null;
                detail = (json["detail"] as JsonValue)?.TryGetValue<string>(out var d) == true ? d : null;
            }
        }
        catch (JsonException) { }

        title ??= r.StatusCode switch
        {
            401 => "The site refused the portal's API user (401)",
            403 => "The portal's API user isn't allowed to do that on the site (403)",
            _ => $"The site answered {r.StatusCode}",
        };
        return new { title = Clip(title), detail = Clip(detail), status = r.StatusCode };
    }

    private static string? Clip(string? s) => s is { Length: > 300 } ? s[..300] + "..." : s;

    public static IResult UnknownSite()
        => Results.NotFound(new { title = "Unknown site or feature not enabled for it" });

    /// <summary>One part of a combined answer: <c>{ ok, statusCode, body }</c>, so each can fail alone.</summary>
    public static object Part(SiteResponse r)
        => new { ok = r.IsSuccess, statusCode = r.StatusCode, body = r.IsSuccess ? TryParse(r.Body) : JsonSerializer.SerializeToNode(Problem(r)) };

    public static JsonNode? TryParse(string body)
    {
        if (string.IsNullOrWhiteSpace(body)) return null;
        try { return JsonNode.Parse(body); }
        catch (JsonException) { return JsonValue.Create(body); }
    }

    /// <summary>The problem title in a site's error answer, or its status code.</summary>
    public static string? Title(SiteResponse response)
    {
        try { return JsonNode.Parse(response.Body)?["title"]?.GetValue<string>() ?? $"{response.StatusCode}"; }
        catch (JsonException) { return $"{response.StatusCode}"; }
    }

    public static async Task<JsonNode?> ReadBodyAsync(HttpRequest req)
    {
        try { return await JsonNode.ParseAsync(req.Body); }
        catch (JsonException) { return null; }
    }

    /// <summary>
    ///  A url the site handed back, as a path on that same site the portal may call (see
    ///  <see cref="SiteTypes.IsAllowedPath"/>), or null. Stops a site's answer from sending the
    ///  portal anywhere else.
    /// </summary>
    public static string? ToSitePath(SiteConfig site, string? url, SiteTypes types)
        => ToSitePath(site, url) is { } path && types.IsAllowedPath(site, path) ? path : null;

    /// <summary>
    ///  A url the site handed back, as a plain path on that same site, or null. The caller holds
    ///  it to the shape it expects.
    /// </summary>
    public static string? ToSitePath(SiteConfig site, string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;

        if (!Uri.TryCreate(new Uri(site.Url), url, out var absolute)) return null;
        if (!string.Equals(absolute.GetLeftPart(UriPartial.Authority), new Uri(site.Url).GetLeftPart(UriPartial.Authority), StringComparison.OrdinalIgnoreCase))
            return null;

        var path = absolute.PathAndQuery;
        return SiteTypes.IsLocalPath(path) ? path : null;
    }
}
