using Microsoft.AspNetCore.Hosting;

namespace uSync.Portal.Hosting;

/// <summary>
///  Whether the portal insists on HTTPS: <c>Portal:UseHttps</c>, on by default everywhere but
///  Development. When on, plain HTTP requests are redirected to HTTPS (or refused, when the
///  HTTPS port isn't known), HSTS is sent outside Development, and the sign-in cookie is only
///  ever sent over HTTPS.
/// </summary>
/// <remarks>
///  Turn it off only when something in front of the portal makes sure of HTTPS itself and
///  can't pass the scheme on (see ASPNETCORE_FORWARDEDHEADERS_ENABLED). The sign-in cookie and
///  the site secrets the portal handles need HTTPS.
/// </remarks>
public static class PortalHttps
{
    public const string SettingKey = "Portal:UseHttps";

    public static bool IsRequired(IConfiguration configuration, IHostEnvironment environment)
        => configuration.GetValue<bool?>(SettingKey) ?? !environment.IsDevelopment();

    /// <summary>
    ///  Redirects plain HTTP to HTTPS. A request still on HTTP after that (the HTTPS port isn't
    ///  known, so it can't be redirected) is refused rather than served.
    /// </summary>
    internal static void UsePortalHttps(this WebApplication app)
    {
        app.UseHttpsRedirection();
        app.Use(async (context, next) =>
        {
            if (!context.Request.IsHttps)
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                await context.Response.WriteAsJsonAsync(new { title = "HTTPS required" });
                return;
            }
            await next();
        });
    }
}
