// uSync.Portal, as the ready-made container image runs it. Sites go in /config/sites.json,
// sign-in and secrets in environment variables or /config/appsettings.json (see docs/docker.md).
var builder = WebApplication.CreateBuilder(args);
builder.AddUSyncPortal();

var app = builder.Build();
app.UseUSyncPortal();
app.Run();
