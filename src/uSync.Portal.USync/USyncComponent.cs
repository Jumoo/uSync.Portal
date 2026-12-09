using System.Text.Json.Nodes;

using uSync.Portal.Components;
using uSync.Portal.Endpoints;
using uSync.Portal.Sites.Status;

namespace uSync.Portal.USync;

/// <summary>
///  The uSync dashboard, from the portal: list a site's handler groups and run a report, import
///  or export on one of them. For sites with the <c>usync</c> feature.
/// </summary>
/// <remarks>
///  uSync runs an action one handler at a time. In its default mode each step is a request, so the
///  browser calls <c>perform</c> again with the request id and the next step until it's complete.
///  With uSync's background processing mode the first call starts the whole run on the site and
///  hands back an operation id, which the browser follows through <c>status</c>.
///  Zip download and upload aren't here: uSync keeps them for backoffice admins.
/// </remarks>
public class USyncComponent : IPortalComponent
{
    public const string Feature = "usync";
    private const string USync = "/umbraco/usync/api/v1";

    public void ConfigureServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddPortalClientManifest<USyncComponent>();
        services.AddSingleton<ISiteStatusContributor, USyncStartupStatus>();
    }

    public void MapEndpoints(PortalEndpoints endpoints)
    {
        var usync = endpoints.Sites.MapGroup("{id}/usync");

        usync.MapGet("sets", (SiteActions c, string id)
            => c.Forward(id, Feature, s => c.Client.GetAsync(s, $"{USync}/Sets")));

        usync.MapGet("actions", (SiteActions c, string id, string? set)
            => IsName(set ?? DefaultSet)
                ? c.Forward(id, Feature, s => c.Client.GetAsync(s, $"{USync}/ActionsBySet?setName={Uri.EscapeDataString(set ?? DefaultSet)}"))
                : Task.FromResult(Results.BadRequest(new { title = "Not a handler set name" })));

        usync.MapGet("running", (SiteActions c, string id)
            => c.Forward(id, Feature, s => c.Client.GetAsync(s, $"{USync}/Running")));

        usync.MapGet("status", (SiteActions c, string id, Guid operationId)
            => c.Forward(id, Feature, s => c.Client.GetAsync(s, $"{USync}/Status?operationId={operationId}")));

        usync.MapPost("perform", Perform);
    }

    private const string DefaultSet = "Default";

    /// <summary>
    ///  One step of a report, import or export. The body is checked and rebuilt here, so only
    ///  these fields reach the site.
    /// </summary>
    private static async Task<IResult> Perform(SiteActions c, string id, HttpRequest req)
    {
        if (PerformRequest.From(await PortalResults.ReadBodyAsync(req)) is not { } request)
            return Results.BadRequest(new { title = "action (Report, Import or Export), group and set are required" });

        // a report changes nothing, and a run is logged once, on its first step.
        var audit = request.Action != "Report" && request.StepNumber == 0
            ? $"usync {request.Describe()}"
            : null;

        return await c.Forward(id, Feature, s => c.Client.PostAsync(s, $"{USync}/Perform", new
        {
            requestId = request.RequestId?.ToString() ?? "",
            action = request.Action,
            stepNumber = request.StepNumber,
            options = new
            {
                group = request.Group,
                set = request.Set,
                force = request.Force,
                clean = request.Clean,
                files = false,
            },
        }), audit);
    }

    /// <summary>A handler group or set name: letters, digits, '-' and '_' only.</summary>
    public static bool IsName(string? value)
        => value is { Length: > 0 and <= 64 } && value.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_');

    public record PerformRequest(string Action, string Group, string Set, bool Force, bool Clean, Guid? RequestId, int StepNumber)
    {
        private static readonly string[] Actions = ["Report", "Import", "Export"];

        /// <summary>The request from the browser's body, or null when any part of it isn't valid.</summary>
        public static PerformRequest? From(JsonNode? body)
        {
            if (body is not JsonObject json) return null;

            var action = Actions.FirstOrDefault(a => string.Equals(a, String(json, "action"), StringComparison.OrdinalIgnoreCase));
            var group = String(json, "group");
            var set = String(json, "set") ?? DefaultSet;
            if (action is null || !IsName(group) || !IsName(set)) return null;

            Guid? requestId = null;
            if (String(json, "requestId") is { Length: > 0 } rid)
            {
                if (!Guid.TryParse(rid, out var parsed)) return null;
                requestId = parsed;
            }

            // uSync has a dozen or so handlers per run, and a step past the last one finishes it.
            var step = Value<int>(json, "stepNumber") ?? 0;
            if (step is < 0 or > 100) return null;
            if (step > 0 && requestId is null) return null;

            return new PerformRequest(action, group!, set, Value<bool>(json, "force") ?? false, Value<bool>(json, "clean") ?? false, requestId, step);
        }

        public string Describe()
            => $"{Action.ToLowerInvariant()}{(Force ? " (force)" : "")}{(Clean ? " (clean)" : "")} {Group}";

        private static string? String(JsonObject json, string name)
            => json[name] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

        private static T? Value<T>(JsonObject json, string name) where T : struct
            => json[name] is JsonValue v && v.TryGetValue<T>(out var t) ? t : null;
    }
}
