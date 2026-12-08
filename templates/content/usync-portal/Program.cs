// uSync.Portal. Sites go in sites.json, sign-in and secrets in appsettings or user secrets.
// Every component the site references is found and loaded by AddUSyncPortal.
var builder = WebApplication.CreateBuilder(args);
builder.AddUSyncPortal();

var app = builder.Build();
app.UseUSyncPortal();
app.Run();
