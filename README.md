# Umbraco sites dashboard, findings

Status: research plus a working local spike, a single ASP.NET Core app (see [The spike](#the-spike)). Started 2026-12-07, moved off Static Web Apps on 2026-12-08. Dev only for now.

The idea is a small portal that lists several Umbraco v17+ sites from one config file. It shows their health and calls their Management APIs: rebuild indexes, run uSync between sites, trigger a deploy. You sign in with OAuth, and the per-site API secrets stay on the server.

## Short answer

It works, and with little code. Every site action we want already exists as a Management API endpoint on v17. The work is mostly a thin server that keeps the secrets, swaps them for tokens, and calls an allowlist of endpoints.

The spike started as an Azure Static Web App with managed Functions. That worked, but it tied the dashboard to SWA: the API was Functions code, and login, roles and routing came from the platform. It's now one ASP.NET Core app with the same TypeScript and Lit front end. `dotnet publish` gives a folder that runs anywhere .NET 10 does:

| Where | How |
|---|---|
| Your machine | `npm start`, or the published `uSync.Portal.Site.exe` |
| IIS | Copy the publish folder to a site with the ASP.NET Core Hosting Bundle. `web.config` is in the output. |
| Azure App Service | Zip deploy the publish folder. F1 (free) runs it; B1 for always on. Key Vault via managed identity. |
| Containers / Linux hosts | `dotnet uSync.Portal.Site.dll` behind any reverse proxy. Set `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true` so login callbacks use https. |

What we gave up from SWA: its free built-in sign-in page and role invitations. The app does its own login now (about 200 lines in `src/uSync.Portal.Core/Auth/PortalAuth.cs`), which also means it isn't limited to GitHub and Entra.

## How a dashboard talks to a site

### Auth: API Users and client credentials

v17 has API Users. An API User is a normal backoffice user with no password and one or more client credentials. It sits in user groups like any other user, so its permissions are whatever its group allows.

- Token: `POST {site}/umbraco/management/api/v1/security/back-office/token` with `grant_type=client_credentials`, `client_id`, `client_secret` (form encoded).
- The client id must start with `umbraco-back-office-`, for example `umbraco-back-office-dashboard`.
- The docs example token lives 299 seconds. Cache it per site and refresh it when it expires.
- No OpenID discovery document. Hard-code the token path.
- This works in production. Only Swagger/Postman clients are dev-only.

Per site, create a "Dashboard" user group with the sections it needs and nothing more. Settings covers indexes and health checks, and uSync's policy (`TreeAccessuSync`) also needs settings access. Then add one API User to that group.

Docs: https://docs.umbraco.com/umbraco-cms/fundamentals/data/users/api-users

### Core CMS endpoints worth using

The public docs don't list these. I pulled the route segments out of `Umbraco.Cms.Api.Management.dll` 17.8.2. The full paths below are how those segments put together under `/umbraco/management/api/v1/`. Check them against a dev site's `/umbraco/openapi` before writing code.

| Feature | Endpoint |
|---|---|
| Up / version | `GET server/status`, `GET server/information` |
| Troubleshooting info | `GET server/troubleshooting` |
| List indexes and their state | `GET indexer`, `GET indexer/{indexName}` |
| Rebuild an index | `POST indexer/{indexName}/rebuild` |
| Rebuild published cache | `POST published-cache/rebuild`, `GET published-cache/rebuild/status` |
| Reload published cache | `POST published-cache/reload` |
| Logs | `GET log-viewer/log`, `GET log-viewer/level-count`, `GET log-viewer/saved-search` |
| Health checks | `GET health-check-group`, `POST health-check-group/{name}/check`, `POST health-check/execute-action` |

Index rebuilds and cache rebuilds return before the work finishes, so the dashboard calls them and then polls.

### uSync endpoints

These come from our own source (`uSync.Backoffice.Management.Api` and `uSync.Complete/uSync.Publisher`). Routes sit under `/umbraco/usync/api/v1/`.

uSync (free):

- `POST Perform` runs one step of report, import or export. It takes `{ requestId, action, stepNumber, options }`. You call it again until `Complete` comes back. Larger runs come back with `InBackground` and an `OperationId`.
- `GET Status?operationId=`, `GET Running`, `GET StartupStatus`. That last one is there for deployment pipelines. It suits a "did the import after deploy work?" badge.
- `POST Download` (admin only) zips the uSync folder. `POST ProcessUpload?tempKey=` (admin only) unpacks a zip that was sent to the core temporary-file endpoint first.

uSync.Complete Publisher:

- `POST Publisher/Start` starts a push or pull headless in one call (`Mode`, `Server`, `Items`, `EntityType`). It returns 202 with a status URL to poll, or 409 if a run is already going.

"Do uSync things between sites" means uSync.Complete Publisher. The dashboard calls `Publisher/Start` on the source site. Publisher already handles site-to-site trust and transfer, so the dashboard only presses the button and shows progress. Publisher's `SaveServer` endpoint also lets the dashboard add one site as a push target of another.

(The free-uSync zip broker, export on A and import on B through the dashboard, is dropped. It needed admin API users on both sites and passed the zip through the dashboard.)

## Hosting notes

- **Secrets come from .NET configuration.** User secrets in dev; environment variables, App Service settings or Key Vault (`AddAzureKeyVault` with a managed identity) elsewhere. `secretRef` in `sites.json` is just a configuration key, so the same file works everywhere.
- **No platform timeouts.** Every call still starts work and polls, but nothing stops us adding hosted services later: scheduled health checks, history, long uSync jobs.
- **Known outbound IPs** on App Service or our own server, so sites can IP-restrict `/umbraco` to the dashboard.
- **App Service Easy Auth is optional.** The app's own login works the same on every host, so we don't need it.

## Login

The app signs people in with a cookie session. Any of these can be turned on in `appsettings.json`, and the sign-in screen lists each one:

- **GitHub OAuth.** Register an OAuth app with callback `https://<host>/signin-github`. It asks for `read:user` only. Natural if deploy-triggering matters most, since everyone who deploys already has a GitHub account.
- **OpenID Connect.** Entra ID, Auth0, Okta, Google, anything with a discovery document. Callback `https://<host>/signin-oidc`. Use a single-tenant Entra authority to lock it to the Jumoo tenant; client staff can come in as guests.

Signing in isn't enough: `Auth:Admins` lists who gets the `admin` role, and every `/api/sites` call needs it. Entries are `github:<login>` or `oidc:<preferred_username or email>`. Display names never count, because users can set those.

In Development with no provider set up, a "Local developer" login signs you straight in, for requests from this machine only. Outside Development, the app refuses to start without a provider.

## Triggering site deploys

The user wants the dashboard to kick off each site's deployment and show progress.

- **GitHub Actions.** `POST /repos/{owner}/{repo}/actions/workflows/{workflow}/dispatches` with a `ref`, then `GET .../actions/runs?event=workflow_dispatch` to find and poll the run. Each site's workflow needs an `on: workflow_dispatch` trigger. Authenticate with a **GitHub App** installed on the org with `actions: write`. Don't use the signed-in user's token: the login only asks for `read:user`, and a shared deploy shouldn't depend on one person's account. The App's private key is one more secret for Key Vault.
- **Azure DevOps.** `POST {org}/{project}/_apis/pipelines/{id}/runs`, with a PAT or service principal.
- **App Service slot swap.** With a managed identity and Website Contributor on the site, the dashboard can swap slots via ARM. It's a good "promote staging" button.

After a deploy, `GET StartupStatus` on uSync tells us whether the import on boot worked. That gives a full "deployed, booted, synced" line per site.

## Config file sketch

`sites.json`, kept in the repo. It holds names and references, never secrets.

```json
{
  "sites": [
    {
      "id": "acme-live",
      "name": "Acme (live)",
      "url": "https://www.acme.example",
      "group": "Acme",
      "clientId": "umbraco-back-office-dashboard",
      "secretRef": "SiteSecrets:acme-live",
      "features": ["indexes", "healthChecks", "usync", "publisher"],
      "deploy": {
        "type": "github",
        "repo": "Jumoo/acme-site",
        "workflow": "deploy-live.yml",
        "ref": "main"
      }
    },
    {
      "id": "acme-staging",
      "name": "Acme (staging)",
      "url": "https://staging.acme.example",
      "group": "Acme",
      "clientId": "umbraco-back-office-dashboard",
      "secretRef": "SiteSecrets:acme-staging",
      "features": ["indexes", "usync"],
      "publisherServers": { "live": "acme-live" }
    }
  ]
}
```

## Security rules for the backend

- **No generic proxy.** The backend exposes named actions (`rebuildIndex`, `publisherPush`, `triggerDeploy`) and maps each to one fixed endpoint. A pass-through `/api/proxy?url=` would turn a stolen dashboard login into admin on every site.
- Tokens and secrets stay on the server. The browser gets results only.
- Give each site's API User the least it needs.
- Log every action with who ran it. The app writes `AUDIT` lines to the normal .NET log; App Insights or a table later.
- Cookie auth means CSRF matters. The session cookie is `SameSite=Strict`, and every POST to `/api` or `/auth` must carry an `X-Dashboard: 1` header, which a cross-site form can't send.
- If a site IP-restricts `/umbraco`, add the dashboard's outbound IPs.

## Open questions

- Will the sites be ours only, or will client staff log in too? That decides Entra guests vs GitHub admins list.
- History (uptime, last index rebuild, last deploy) is a later add-on. It needs storage and a hosted service, both easy now.
- Does the Management API answer on sites that put `/umbraco` behind IP rules or Front Door? Each site needs checking.

## The spike

One ASP.NET Core app (.NET 10) that serves the API, the login and the built front end on one port. The app itself is a few lines; the code is in the `uSync.Portal.*` libraries under `src/`. Tested locally against two Umbraco 17.8.2 sites with uSync.Complete. Dev only.

The front end is TypeScript and Lit, built with Vite, using the Umbraco UI library (UUI 2) for components, so it looks like the backoffice. A sun / moon button in the header flips between the light and dark UUI themes. It starts on the OS setting, and once clicked the choice is kept in the browser (`localStorage`). `app/src/theme.ts` swaps the theme stylesheet, because both UUI themes set their variables on `:root`.

```
app/                           front end (Vite root), builds into server/wwwroot
  index.html                   UUI icon registry, modal and toast containers
  src/main.ts                  UUI theme, UUI components, the app
  src/api.ts                   fetch helper, response types
  src/ui.ts                    UUI toasts and confirm dialogs
  src/site-state.ts            each site's status and branch state, shared by the list and the open site
  src/extensions/registry.ts   the extension registry and manifest types (see Extensions below)
  src/extensions/manifests.ts  the built-in site views, one manifest each
  src/components/              dashboard-app (sign-in, header, layout), site-list, site-card
  src/components/panels/       one element per site view, loaded when its tab first opens
server/                        the site you deploy (uSync.Portal.Site): nothing but setup
  Program.cs                   AddUSyncPortal() and UseUSyncPortal(), five lines
  sites.json                   the site list (no secrets), reloaded when it changes
  appsettings.json             login providers, admins, deploy credentials (empty)
  wwwroot/                     the built front end (Vite writes it)
src/                           the libraries, .NET 10, namespace uSync.Portal.*
  uSync.Portal.Core/           the host and what every component uses
    Hosting/                   AddUSyncPortal / UseUSyncPortal: config, security headers, CSRF check, static files
    Components/                IPortalComponent, discovery, PortalBuilder
    Auth/PortalAuth.cs         cookie session, GitHub OAuth, OIDC, dev login, admins list, /api/me
    Sites/                     sites.json model and registry; UmbracoSiteClient (token per site, cached, one retry on 401)
    Endpoints/                 SiteActions (forward one fixed call, with the audit line), PortalResults helpers
  uSync.Portal.Umbraco/        component: status, details, thumbnails (headless Edge or Chrome), indexes, cache, checks, logs
  uSync.Portal.Publisher/      component: Publisher servers, link, push and pull runs; its view in client/
  uSync.Portal.Deploy/         component: branch state, deploy, runs, promote, for any provider; IDeployProvider
  uSync.Portal.Deploy.GitHub/  the GitHub provider: Actions workflows, branches, compares (App or token auth)
  uSync.Portal.Deploy.AzureDevOps/  the Azure DevOps provider: Pipelines, Azure Repos branches and compares (PAT)
tests/uSync.Portal.Deploy.AzureDevOps.Tests/  the Azure DevOps provider against a stub, plus a live test (AZDO_LIVE=1)
  uSync.Portal/                meta-package: Core and every built-in component, the one reference a site needs
uSync.Portal.slnx              all of the above
scripts/Set-LocalSecrets.ps1   puts the test sites' secrets in the app's user secrets
```

### What it does

The sites are listed down the left, grouped as in `sites.json`. Each row is a fixed height and shows a status dot, the host and version, and a tag when the site isn't in step with its branch. Statuses for every site load once at the start, so the list doesn't shift about as they come in. Clicking a site opens it on the right. The open site is in the address (`#/site/<id>`), and the tab you're on stays open when you switch to another site that has it.

The open site is laid out like a backoffice workspace. A header bar runs across the top with the site's name, version, status and branch tags, and its site and backoffice links on the left. The views sit on the right of the header as icon tabs, The chosen view opens in a box in the main area below, which scrolls between the fixed header and a footer. The footer shows when the site was last checked and has a Refresh button, which reloads the status, branch state and the open view. The Info view (the default) shows a thumbnail of the home page next to what the site says about itself:
version, runtime mode, deployed commit, uSync's last startup import, models builder mode, the
backoffice's system information (OS, .NET, web server, database, server role), languages,
installed packages with versions, the last 24 hours of log counts and the number of webhooks.
The thumbnail is a screenshot the dashboard server takes with a headless Edge or Chrome
(`Thumbnails:BrowserPath`, or the usual install paths), cached for 10 minutes; Refresh takes a new
one. It's a screenshot rather than an iframe because real sites usually refuse to be framed. After that there's a view for each feature the site has enabled:

- Examine indexes with document counts and health, and a Rebuild button.
- Published cache rebuild, polling until the site stops rebuilding.
- Checks (health checks): lists the groups and runs one, showing results.
- Logs: the site's log, as the backoffice log viewer reads it. Pick a period (an hour to everything), toggle levels (each button shows its count for the period, and Fatal, Error and Warning are on to start), and search with text or a Serilog filter expression, or pick one of the site's saved searches. Entries come 50 a page, newest first; click one to see its exception and properties. The server checks every part of the query (known levels and periods only, page size up to 100) before passing it on.
- Publisher: lists the site's Publisher servers. Each server has a row for Settings, Content, Media and All, each with its own Push and Pull buttons. All runs three Publisher runs in order (settings, media, content) and stops at the first failure. Pull only shows when the server allows it. Progress and the final counts show under the server. The box's Add server menu adds another dashboard site as a push target.
- Deploy: for sites with a `deploy` block, a Deploy button starts the site's GitHub Actions workflow, and the panel lists the last five runs. After a deploy succeeds the card refreshes, so the uSync startup line shows whether the import on boot worked.

Anything that changes a site asks first in a UUI dialog, and results show as UUI toasts. Every action is logged with the user's name (`AUDIT ... ran '...' on ...`).

### Server components

The site that gets deployed is only setup. `server/Program.cs` is:

```cs
var builder = WebApplication.CreateBuilder(args);
builder.AddUSyncPortal();

var app = builder.Build();
app.UseUSyncPortal();
app.Run();
```

Everything else lives in the `uSync.Portal.*` libraries. The core is the host: sites.json, the
site client, sign-in, security headers and the CSRF check, the front end and `/api/sites`. Every
feature is a component:

```cs
public class MyComponent : IPortalComponent
{
    public void ConfigureServices(IServiceCollection services, IConfiguration configuration) { }  // optional

    public void MapEndpoints(PortalEndpoints endpoints)
    {
        // endpoints.Sites is /api/sites, already admins only
        endpoints.Sites.MapGet("{id}/my-thing", (SiteActions c, string id)
            => c.Forward(id, "mything", s => c.Client.GetAsync(s, "/umbraco/management/api/v1/...")));
    }
}
```

- **Discovery.** `AddUSyncPortal` finds every public `IPortalComponent` with a parameterless
  constructor in the site's own assembly and in any library the site was built with that
  references uSync.Portal.Core. It goes by the site's dependency list (`.deps.json`), not by
  scanning the bin folder. So adding a component is adding a package reference, or a class in
  the site itself. The log lists what loaded: `uSync.Portal components: ...`.
- **By hand.** `builder.AddUSyncPortal(portal => portal.AddComponent<MyComponent>())`,
  `RemoveComponent<T>()`, or `portal.Discover = false` to list them yourself.
- **SiteActions.** `Forward(id, feature, call, auditAction)` checks the site exists and has the
  feature, writes the AUDIT line for anything that changes a site, calls one fixed endpoint and
  passes the answer on. A 202 with a status url comes back with `dashboardStatusPath` for polling.
  `Audit(...)` is there for actions that don't go through `Forward` (GitHub deploys).
- The built-ins are components too: Umbraco (`uSync.Portal.Umbraco`), Publisher
  (`uSync.Portal.Publisher`), deploys (`uSync.Portal.Deploy`) and the GitHub deploy provider
  (`uSync.Portal.Deploy.GitHub`).
- Discovery follows references through: a provider that references `uSync.Portal.Deploy`, which
  references the core, is found too.

### Deploy providers

Deploys go through a provider, picked per site by `deploy.type` in sites.json. The deploy
component (`uSync.Portal.Deploy`) owns everything the browser sees: the endpoints, reading the
commit a site runs, the promote sha check and the AUDIT lines. A provider only answers about
branches and runs:

```cs
public interface IDeployProvider
{
    string Type { get; }          // "github": matches deploy.type
    string DisplayName { get; }   // "GitHub": "compare on GitHub", "not on GitHub"

    Task<DeployResult<CommitInfo>> GetHeadAsync(DeployConfig deploy, string? branch = null, CancellationToken ct = default);
    Task<DeployResult<CompareInfo>> CompareAsync(DeployConfig deploy, string baseSha, string headSha, CancellationToken ct = default);
    Task<DeployResult<IReadOnlyList<DeployRun>>> ListRunsAsync(DeployConfig deploy, int count, CancellationToken ct = default);
    Task<DeployResult> StartDeployAsync(DeployConfig deploy, CancellationToken ct = default);
    Task<DeployResult> FastForwardAsync(DeployConfig deploy, string sha, CancellationToken ct = default);  // 409 if not a fast-forward
}
```

A provider package is a component that registers it:
`services.AddSingleton<IDeployProvider, MyProvider>()`. Results are provider-neutral records
(`CommitInfo`, `CompareInfo`, `DeployRun`), so the front end doesn't change between providers.
`deploy.repo` and `deploy.workflow` mean whatever the provider needs (GitHub: `owner/name` and
the workflow file), and `deploy.options` holds anything else (an Azure DevOps organisation and
project, say). A site whose type has no provider installed gets "No deploy provider for
'azure-devops'. Installed: github".

#### Azure DevOps

```json
"deploy": {
  "type": "azure-devops",
  "repo": "MyProject/my-site",            // project/repository
  "workflow": "deploy-live",               // the pipeline's name, or its numeric id
  "ref": "main",
  "promoteFrom": "main",                   // optional, as for GitHub
  "inputs": { "target": "live" },          // the pipeline's runtime parameters
  "options": { "organization": "jumoo" }   // or Deploy:AzureDevOps:Organization
}
```

- Credentials: `Deploy:AzureDevOps:Token`, a personal access token with Code (read and write) for
  promote and Build (read and execute) for runs and deploys. With no token only public projects
  can be read. `options.baseUrl` points at Azure DevOps Server instead of dev.azure.com.
- Deploy runs the pipeline (Pipelines API) on the site's branch, with `inputs` as its runtime
  `parameters:`. Recent runs come from the Build API, which can filter by branch and says which
  commit each run built.
- Branch state uses Azure Repos: the newest commit on a branch, Diffs - Get for the counts, and
  commitsbatch for the commits in between.
- Promote: Azure Repos has no fast-forward call, so the provider checks the branch has nothing
  the new commit lacks, then updates the ref with the head it checked as the old value. A push in
  between makes the update fail (409) rather than lose commits. A branch policy that requires pull
  requests refuses the update; the portal says so.
- Without credentials Azure DevOps redirects to its sign-in page (or answers 203 with it); the
  provider turns that into a 401 that names the setting.
- Tested against a stub (19 tests), the runs list on a public project (`dnceng-public`), and
  branch state on a private project (jumoo, `portal test site`, a copy of the deploy test repo):
  the same counts and commits as GitHub for stage and live. Diffs - Get's aheadCount is how far
  base is behind; commitsbatch wants the base as itemVersion and the head as compareVersion, and
  its `remoteUrl` doesn't escape spaces, so commit links are built from the repo path. Promote
  moved `release/live` to `main` there, and a stale sha got a 409. A deploy from the portal ran
  the project's pipeline on a self-hosted agent and put stage on the new commit; the runs list
  shows it with its result, who started it and the commit. The site
  references the `uSync.Portal` meta-package, which brings all of them.

The built-in views are still in the site's `wwwroot` and registered in the front end. A
component can also bring its own (see "Components that bring their own views" below).

### Extensions

The views on an open site aren't hardwired into the site card. Each is a manifest in an
extension registry, in the style of the backoffice's, and the site card shows whatever is
registered:

```ts
{
  type: 'siteView',
  alias: 'uds.siteView.logs',        // unique; registering it again replaces it
  name: 'Log viewer',
  weight: 700,                        // tab order, higher first
  element: () => import('../components/panels/logs-panel.js'),
  elementName: 'uds-logs-panel',
  meta: { label: 'Logs', icon: 'clipboard', ownBox: false },
  conditions: { feature: 'logs' },    // only sites with this feature in sites.json
}
```

- `extensions.register(manifest)`, `registerMany`, `unregister(alias)` and `byType(type)`. The
  registry fires `change`, and the site card redraws its tabs, so views can come and go at run time.
- A view's module loads the first time its tab opens, so the production build has a chunk per
  panel and the first page load carries none of them.
- Every view element is given the same context, `SiteViewContext`: `site`, `state` (the shared
  site state), `allSites` and `fresh` (set after Refresh). It reads what it needs.
- `meta.ownBox`: the view draws its own `uui-box`es (Info, Publisher, Deploy, Checks).
  Otherwise the card puts it in one box headed with the label.
- `siteView` is the only type so far.

#### Components that bring their own views

A component can ship its view with it, the way our Umbraco packages do. The IIS
(`uSync.Portal.Iis`) and Publisher (`uSync.Portal.Publisher`) components do:

- **Razor class library.** The project uses `Microsoft.NET.Sdk.Razor`, so its `wwwroot` is
  static web assets, served at `/_content/uSync.Portal.Iis/`. A publish copies them into the
  site's `wwwroot/_content`.
- **A manifest file, registered by the component.** `wwwroot/portal-manifest.json` holds the
  same manifests as above, with `js` (relative to the file) in place of `element`. The component
  registers it in `ConfigureServices` with `services.AddPortalClientManifest<IisComponent>()`. No
  folder scan: `GET /api/extensions` lists what components registered, and the front end loads
  each file after sign-in and registers its manifests. A file that fails to load is logged and
  skipped.
- **One copy of Lit.** Views import from `@usync/portal` (`app/src/sdk.ts`): Lit plus `api`,
  `notify`, `confirmAction`, `panelStyles` and the registry. The portal's build puts that module
  at `/sdk/portal.js`, and a component's Vite build leaves the import out and rewrites it to that
  URL, so the view shares the portal's Lit and its own bundle is a few kB. UUI elements are
  registered by the portal; views just use the tags. In dev, Vite serves the source at the same
  URL and proxies `/_content` to the app.
- **Building.** The component's csproj runs its Vite build (`client/vite.config.ts`, from the
  repo root's `node_modules`) before the build when the view's source changed, so `dotnet build`
  is enough. `-p:SkipFrontEnd=true` skips it. Built `.js` in component `wwwroot`s is git-ignored.
- **Config blocks.** `SiteRegistry.GetSection<T>(id, "iis")` binds a component's own block on a
  site in sites.json, so a component adds settings without a change to `SiteConfig`.

#### IIS: start, stop, recycle

For sites hosted in IIS on the portal's own server. Add the `iis` feature and a block:

```json
"features": [ "iis" ],
"iis": { "site": "DeployTest-stage", "appPool": "DeployTest-stage" }   // appPool optional: the root app's pool
```

- `GET /api/sites/{id}/iis`: site and pool state, whether the pool is shared, the bindings.
  `POST .../iis/start|stop|recycle`, each with an AUDIT line. The IIS names only come from
  sites.json.
- Start starts the pool, then the site. Stop stops the site, and its pool unless other IIS sites
  use it. Recycle recycles the pool.
- Uses Microsoft.Web.Administration, so Windows only, and the portal has to run as an identity
  that can manage IIS (an administrator, or an app pool identity given that right). Without it
  the view says so (503) instead of failing.
- Tested 2026-12-08: the IIS tab shows on the two DeployTest sites, loaded from the component's
  `_content` with Lit from `/sdk/portal.js`. A non-elevated portal gets the access message.
  Start, stop and recycle against real IIS not yet run (needs an elevated portal).

### Git deploys: is a site in step with its branch?

The model: every site runs from one repo. You change a local dev copy, commit and push. Each server tracks a branch, and a deploy builds that branch and copies it onto the server. Each site's `deploy.ref` in `sites.json` sets its branch, so both models work: every server on `main` with a different workflow input per server, or a branch per server (`release/stage`, `release/live`). The test repo uses both: stage tracks `main` and live tracks `release/live`.

- The site says what it runs. `GET /umbraco/management/api/v1/deployment/info` (a small controller in the site, backoffice auth) returns the commit from `deploy-info.json`, which the deploy workflow writes. A local build falls back to the commit the .NET SDK stamps into the assembly version.
- The dashboard asks GitHub for the head of the site's branch and compares (`/repos/{repo}/compare/{site}...{head}`). The card header gets a tag such as `main: up to date`, `main: 3 behind` or `release/live: diverged`, and the Deploy tab lists the commits waiting to go out.
- A site with `deploy.repo` and `deploy.ref` but no `workflow` (a dev copy) gets the check without a Deploy button.
- Reading a private repo needs `Deploy:GitHub:Token` too, not only for starting a deploy.
- A site with `deploy.promoteFrom` (live: `"promoteFrom": "main"`) gets a Promote button in its Deploy tab. It lists the commits on `main` that `release/live` lacks, and fast-forwards `release/live` to `main`'s head. It never merges or forces: if `release/live` has commits of its own, the button is off and you merge by hand. The browser sends the sha it showed you, and the server refuses (409) if `main` has moved since. Promoting doesn't deploy; press Deploy after.

The test site is `KevinJump/umbraco-deploy-test` (private), checked out at `C:\Source\Testing\v17\DeployTest`. Its README covers its workflow, targets file, the one-off IIS and runner setup, and the gotchas below.

### Tested on 2026-12-08 (git deploys)

Three sites from the test repo: the dev copy (`dotnet run`, https 54611) and two IIS sites on this PC, stage (http 8091, `main`) and live (http 8092, `release/live`). A self-hosted runner does the deploys.

| Check | Result |
|---|---|
| Stage before a deploy | `main: N behind`, the commits listed under "Waiting to deploy" |
| Deploy button on stage | Workflow dispatched, run followed to success in about 33s, card reloads |
| Stage after the deploy | Running shows the commit, "deployed from main", run link and actor; `main: up to date` |
| Doc type change on dev (Quote description), commit, push, deploy stage | uSync startup import on stage: 94 items, 1 change; no reinstall |
| Promote (`git push origin main:release/live`), then deploy live | First boot: unattended install, uSync import of 102 items, 55 changes; `release/live: up to date` |
| Promote with a sha `main` has moved past | 409 "main has moved since you looked" |
| Promote on a site without `promoteFrom` | 404 |
| Promote with an Actions-only token | 403, "The token needs Contents read and write"; AUDIT line logged |
| Live before its first deploy | "Could not get an access token for this site" (nothing installed yet) |

The first attempts failed for reasons outside the dashboard: a dispatch token with Actions read only (403), an ARR rule from another rig proxying the new IIS sites (502.3), Umbraco 17 refusing tokens over http, and robocopy deleting the database on every deploy. The test repo's README has the details.

### Tested on 2026-12-07 (SWA version)

Against the `C:\Source\Testing\v17\UmbDashboard` Source/Target pair:

| Check | Result |
|---|---|
| No principal / signed in without `admin` | 401 / 403 from the API |
| Status, information, uSync StartupStatus | Both sites. Source shows its startup import (102 items, 55 changes). Target shows "import at startup is off". |
| Index list and rebuild `ExternalIndex` | 200 |
| Published cache rebuild and status | 200, `isRebuilding` polled to false |
| Health check group `Configuration` | Results shown, including the default notification email error |
| Publisher link Source to Target (`SaveServer`) | `true`, Target then listed as a server |
| Publisher push all content | Completed, 23 items, 14 changes, 0 errors |
| Publisher push all media (from the UI) | Completed, 7 items, 1 change, 0 errors |
| Status path pointing at another host | Refused ("Not a status url on this site") |
| Settings push Source to Target | Completed, 102 items, 44 changes, 0 errors |
| Settings pull straight after | Completed, 102 items, 0 changes: the sites match |
| Content pull from Target | Completed, 20 items, 2 changes, 0 errors |
| Unknown scope (`users`) | 400 |
| Deploy run list, anonymous, public repo (`KevinJump/uSync`, `dotnet-build.yml`) | Last 5 runs shown with status, sha, actor, link |
| Deploy start with no GitHub credentials | 401 "Requires authentication (no GitHub credentials configured)" |
| Deploy on a site with no `deploy` block | 404 |

After the move to Lit and UUI, I ran these again in the browser, in both light and dark themes: settings push, index list, the `Configuration` health checks, cache rebuild, and the Deploy tab with its no-credentials error toast.

Not tested here: starting a real deploy. That came with the git deploy tests on 2026-12-08.

### Tested on 2026-12-08 (ASP.NET version)

| Check | Result |
|---|---|
| `/api/sites` signed out | 401 |
| POST without `X-Dashboard` header | 400 |
| Dev login with `returnUrl=//evil.com` | Signed in, redirected to `/` |
| Status, indexes, cache status, `Configuration` health checks | 200 on both sites |
| Settings push Source to Target, from the browser | Completed, 102 items, 0 changes. Audit line names "local developer (dev)". |
| Sign out | Sign-in screen, `/api/sites` 401 again |
| Publisher "Sync all" push Source to Target | Settings 102 items, media 7, content 20, all completed with 0 errors |
| Unknown `/api/...` path | 404, not the SPA page |
| `npm run build`, then the app alone on 5080 | Page, assets and API from one port, CSP on, no console errors |
| `dotnet publish` | Folder with `wwwroot`, `web.config`, `sites.json` |
| Published app as Production, no provider | Refuses to start: "No login provider is set up" |
| Published app as Production, GitHub client id set | `/api/me` lists GitHub only, dev login refused, `/auth/login` redirects to GitHub with `redirect_uri=.../signin-github` and PKCE |

Not tested yet: a real GitHub or OIDC sign-in, and with it the `Auth:Admins` check and the no-access screen. They need an OAuth app registration. Real deploys are covered below.

### Running it

You need the test pair running (`dotnet run --project Source` and `--project Target` in `C:\Source\Testing\v17\UmbDashboard`). Then, from this folder:

```powershell
npm install
npm run secrets
```

For front-end work, run these two in separate terminals and open http://localhost:5173. Front-end edits hot reload, and `dotnet watch` restarts the server on C# changes. Vite proxies `/api`, `/auth` and the login callbacks to the server on 5080.

```powershell
npm run server
```

```powershell
npm run app
```

To run it as the single app, build the front end and start the server, then open http://localhost:5080:

```powershell
npm start
```

`npm run publish` writes a deployable folder to `publish/` (it builds the front end first).

### Configuration

- **Sites:** `server/sites.json`. Edits take effect without a restart.
- **Site secrets:** the configuration key named by each site's `secretRef` (`SiteSecrets:source` and so on). In dev, `npm run secrets` writes the test pair's into user secrets; to add one by hand, run `dotnet user-secrets set "SiteSecrets:<id>" "<secret>" --project server`. On a server, use the environment variable `SiteSecrets__<id>`, or Key Vault secret `SiteSecrets--<id>`.
- **Login:** `Auth:GitHub:ClientId` / `ClientSecret`, or `Auth:Oidc:Authority` / `ClientId` / `ClientSecret` / `DisplayName`, plus `Auth:Admins`. Client secrets go in user secrets or environment variables, not `appsettings.json`.
- **Deploy credentials:** `Deploy:GitHub:Token` (a fine-grained token with Actions read and write, plus Contents read and write if any site uses Promote), or a GitHub App: `Deploy:GitHub:AppId`, `InstallationId` and `PrivateKey` (the PEM; `\n` escapes are accepted). Use the App for anything shared. It belongs to the org rather than a person, it only reaches the repos it is installed on, and its tokens last an hour. With neither set, run lists still work for public repos.

To add a deploy to a site, add `"deploy"` to its `features` and a block like this:

```json
"deploy": {
  "type": "github",
  "repo": "Jumoo/acme-site",
  "workflow": "deploy.yml",
  "ref": "main",
  "inputs": { "environment": "staging" }
}
```

The workflow needs an `on: workflow_dispatch` trigger. The repo, workflow, ref and inputs only come from config. The browser can only say "deploy this site".

To add a real site, add an entry to `server/sites.json` and its secret under the `secretRef` key. On the site, create an API User with a client id starting `umbraco-back-office-`, in a group with Settings access. Publisher pushes also need the two sites to share Publisher `AppId`/`AppKey` settings. The test pair gets these from `New-TestSite`.

### Things learned

- **Bearer tokens just work.** Every endpoint, uSync and Publisher included, accepts the API User's client credentials token. No package changes were needed.
- **Parallel token requests can stall a site.** Asking one SQLite test site for three client credentials tokens at once left two hanging until the 30s timeout. This was the "checking…" that stuck on first load in the SWA version. The client now fetches one token per site at a time and the others reuse it; a cold status call takes about 0.1s.
- **Publisher's headless API fits well.** `Publisher/Start` answers 202 with `statusUrl` pointing at `/umbraco/jumoo/api/v1/processing/PipelineStatus/{id}`. That returns `complete`, `succeeded`, `progress.action` and `summary.counts`, which is all the UI needs. The API only follows status URLs on the same site under `/umbraco/`.
- **Settings sync reuses the backoffice's UDIs.** Settings push and pull use `Publisher/Start` with mode `SettingsPush`/`SettingsPull`. The items are the root UDI of each settings type: document, data, member and media types, blueprints, languages, dictionary, templates, partial views, scripts and stylesheets. That's the same list the Publisher server screen sends. No new uSync API was needed.
- **GitHub doesn't hand back the run.** `workflow_dispatch` answers 204 with no run id. The UI notes the newest run before it dispatches, then watches the list for a newer one and follows that. If two people deploy the same site at once they could follow each other's run. That's fine for dev.
- **The move off SWA was small.** `UmbracoSiteClient`, `GitHubClient` and the site list carried over with only config changes, and each Function became a minimal API endpoint. The front end changed only in sign-in and sign-out.
- **`wwwroot` must exist at startup.** ASP.NET only watches the web root if the folder is there when the app starts, so a dev server started before the first `npm run build` served 404s. `Program.cs` now creates it.
- **UUI 2 is self-contained.** `@umbraco-ui/uui` 2.x ships its own light and dark themes and the Lato fonts, so there's no `uui-css` package. Importing the whole library makes a 475 kB bundle (105 kB gzipped, both themes included). Importing only the components used would cut that if it matters.
- **CSP allows inline styles.** Lit and UUI set styles at runtime, so `style-src` allows `'unsafe-inline'`. Scripts stay `'self'` only.
- **GitHub's compare reads from the branch's side.** `compare/{site}...{head}` gives `ahead_by` for the branch, which is how far the site is behind. Its `status` ("ahead") describes the branch too, so the tag is built from the counts instead.
- **Umbraco 17 wants https for API tokens.** `Global:UseHttps` defaults to true, and OpenIddict then refuses token requests over http with "This server only accepts HTTPS requests". Plain http servers need it set to false.
- **A deploy must leave the `umbraco` folder alone.** It holds the SQLite database, logs and temp, and isn't in the published build, so a mirror copy deletes it. Each deploy was a fresh install until the script excluded the whole folder.
- **Dispatching a workflow needs Actions write.** A fine-grained token with Actions read lists runs but gets 403 on dispatch.
- **A dev copy can't be deployed, only rebuilt.** It reports the commit the SDK stamped at build time, so after a commit it shows the old one until the next `dotnet run`.
- **The test pair's API user is an admin.** `New-TestSite -Mcp` creates an admin API user, which is fine for local work. Real sites want a dedicated group.

### Not built yet

- A real GitHub or OIDC login run, end to end (see above).
- Key Vault wiring (`Azure.Extensions.AspNetCore.Configuration.Secrets`); the `secretRef` keys are already Key Vault friendly.
- Pushing selected items rather than whole trees. `Publisher/Start` takes `items` with UDIs, so it needs a content picker or a UDI box.
- Choosing which settings types to sync. It's all of them for now.
- Other deploy providers (App Service slot swap).
- Deploying the dashboard anywhere but this machine.
- Loading extension manifests and their modules from the server (from each component), and
  manifest types beyond `siteView` (header apps, actions on the list, dashboards).
- Telling apart "behind" and "behind, but only README changes". Every push to `main` makes stage look out of date.
