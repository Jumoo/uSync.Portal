using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.StaticFiles;

namespace uSync.Portal.Hosting;

/// <summary>
///  The name and icon in the header's top left, from <c>Portal:Brand</c>:
///  <code>"Brand": { "Name": "Acme", "NameSuffix": " sites", "Icon": "/acme-logo.svg" }</code>
///  Name is shown bold and NameSuffix lighter after it, as written (keep a leading space if you
///  want one); with neither set the header says uSync.Portal. Icon is an image file in the site's
///  wwwroot (the portal's Content-Security-Policy only allows its own images); with none, the
///  uSync logo. Read on each request, so a settings change
///  shows on the next page load.
/// </summary>
/// <remarks>
///  Anonymous: the header shows it before sign-in too. Nothing in it is secret. A wwwroot icon is
///  served at /api/brand/icon, so it also reaches the front end's dev server, which only passes
///  /api and a few other paths on to the portal.
/// </remarks>
internal static class PortalBrand
{
    public const string Section = "Portal:Brand";

    private const string DefaultName = "uSync";
    private const string DefaultSuffix = ".Portal";
    private const int MaxLength = 60;

    /// <summary>Images only: the icon is shown in an img element.</summary>
    private static readonly HashSet<string> IconTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "image/svg+xml", "image/png", "image/jpeg", "image/gif", "image/webp", "image/x-icon", "image/vnd.microsoft.icon",
    };

    public static void MapPortalBrand(this WebApplication app)
    {
        app.MapGet("/api/brand", (IConfiguration configuration, IWebHostEnvironment env) =>
        {
            var section = configuration.GetSection(Section);
            var name = Clean(section["Name"])?.Trim();
            var suffix = Clean(section["NameSuffix"]);

            return Results.Json(new
            {
                // a Name of its own drops the default ".Portal" unless NameSuffix says otherwise.
                name = name ?? DefaultName,
                nameSuffix = name is null && suffix is null ? DefaultSuffix : suffix ?? string.Empty,
                icon = LocalIcon(env, section["Icon"]) is not null ? "/api/brand/icon" : null,
            });
        });

        app.MapGet("/api/brand/icon", (IConfiguration configuration, IWebHostEnvironment env) =>
            LocalIcon(env, configuration.GetSection(Section)["Icon"]) is { } file
                ? Results.Stream(file.Info.CreateReadStream(), file.ContentType)
                : Results.NotFound());
    }

    private static string? Clean(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        return value.Length > MaxLength ? value[..MaxLength] : value;
    }

    /// <summary>
    ///  An image file under wwwroot, by its path there ("/acme-logo.svg"). The file provider keeps
    ///  it inside wwwroot ("../" and absolute paths don't resolve), and only image types are served.
    /// </summary>
    private static (Microsoft.Extensions.FileProviders.IFileInfo Info, string ContentType)? LocalIcon(IWebHostEnvironment env, string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var path = value.Trim();
        if (!path.StartsWith('/') || path.StartsWith("//") || path.Contains('\\') || path.Contains("..") || path.Any(char.IsControl)) return null;

        var info = env.WebRootFileProvider.GetFileInfo(path);
        if (!info.Exists || info.IsDirectory) return null;
        return new FileExtensionContentTypeProvider().TryGetContentType(path, out var type) && IconTypes.Contains(type)
            ? (info, type)
            : null;
    }
}
