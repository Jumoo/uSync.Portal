using System.Text.Json;
using System.Text.Json.Nodes;

using uSync.Portal.Sites;

namespace uSync.Portal.Endpoints;

/// <summary>Helpers components use to answer the browser.</summary>
public static class PortalResults
{
    /// <summary>A site's own answer, passed on as it came.</summary>
    public static IResult Raw(SiteResponse result)
        => Results.Content(string.IsNullOrEmpty(result.Body) ? "null" : result.Body,
            "application/json; charset=utf-8", statusCode: result.StatusCode);

    public static IResult UnknownSite()
        => Results.NotFound(new { title = "Unknown site or feature not enabled for it" });

    /// <summary>One part of a combined answer: <c>{ ok, statusCode, body }</c>, so each can fail alone.</summary>
    public static object Part(SiteResponse r)
        => new { ok = r.IsSuccess, statusCode = r.StatusCode, body = TryParse(r.Body) };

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
    ///  A url the site handed back, as a path on that same site under /umbraco/, or null.
    ///  Stops a site's answer from sending the portal anywhere else.
    /// </summary>
    public static string? ToSitePath(SiteConfig site, string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;

        if (!Uri.TryCreate(new Uri(site.Url), url, out var absolute)) return null;
        if (!string.Equals(absolute.GetLeftPart(UriPartial.Authority), new Uri(site.Url).GetLeftPart(UriPartial.Authority), StringComparison.OrdinalIgnoreCase))
            return null;

        var path = absolute.PathAndQuery;
        return path.StartsWith("/umbraco/", StringComparison.OrdinalIgnoreCase) ? path : null;
    }
}
