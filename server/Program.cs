using Microsoft.Extensions.Configuration.Json;

// uSync.Portal. Sites go in sites.json, sign-in and secrets in appsettings or user secrets.
// Every component the site references is found and loaded by AddUSyncPortal.
var builder = WebApplication.CreateBuilder(args);
builder.AddUSyncPortal();

// This dev host only: a git-ignored sites.local.json replaces sites.json when it's there, so
// your own test sites and deploy repos stay out of the repo. See CONTRIBUTING.md.
if (File.Exists(Path.Combine(builder.Environment.ContentRootPath, "sites.local.json")))
{
    var shared = builder.Configuration.Sources.OfType<JsonConfigurationSource>().First(s => s.Path == "sites.json");
    builder.Configuration.Sources.Remove(shared);
    builder.Configuration.AddJsonFile("sites.local.json", optional: false, reloadOnChange: true);
}

var app = builder.Build();
app.UseUSyncPortal();
app.Run();
