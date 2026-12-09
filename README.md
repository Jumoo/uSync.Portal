# uSync Portal

A small dashboard for several sites, listed in one config file. It's built for Umbraco v17+ sites, but any web site can be listed too (see [Site types](#site-types)). It shows each site's health and, for Umbraco, calls its Management API: rebuild indexes and caches, run health checks, read logs, run uSync reports, imports and exports, push and pull with uSync.Complete Publisher, and trigger deploys (GitHub Actions or Azure DevOps). Per-site API secrets stay on the server.

It's one ASP.NET Core (.NET 10) app with a TypeScript, Lit and UUI front end. Experimental, dev only.

## Setting up

A portal is a small ASP.NET Core site made from the `dotnet new` template. The portal itself, front end included, comes from the `uSync.Portal` NuGet package, so the site has no front-end build.

### Prerequisites

- .NET 10 SDK
- One or more Umbraco v17+ sites

### Each Umbraco site

1. Create a user group with only the sections the dashboard needs (Settings covers indexes, health checks and uSync).
2. Add an API User to that group, with a client credential whose id starts `umbraco-back-office-` (for example `umbraco-back-office-dashboard`).
3. For Publisher pushes, the sites need matching Publisher `AppId`/`AppKey` settings.
4. The uSync view (the `usync` feature) runs reports, imports and exports. Zip download and upload stay in the backoffice, where uSync keeps them for admins.
5. For the `deploy` feature, install `uSync.Portal.Umbraco.Agent` in the site. It adds `GET /umbraco/management/api/v1/deployment/info`, which tells the portal which commit the site runs. There is no code to write and no pipeline step:
   - On GitHub Actions and Azure Pipelines, the package's build file stamps the commit, branch, run and actor into the site's assembly when it is built.
   - On other CI, pass them yourself: `dotnet publish -p:USyncPortalCommit=<sha> -p:USyncPortalBranch=<branch> -p:USyncPortalRunUrl=<url>`.
   - A local build reports the commit the .NET SDK stamps in, as a local build.
   - A pipeline that builds once and deploys that build to several servers can drop a `deploy-info.json` (`commit`, `branch`, `runUrl`, `deployedAt`, ...) next to the app at deploy time; it wins over the build stamp.

   Set `uSyncPortal:Agent:DeploymentInfo` to `false` to turn the endpoint off, or `<USyncPortalStampBuild>false</USyncPortalStampBuild>` to stop the stamping. The site-type-agnostic part (the stamping and reading) is in `uSync.Portal.Agent`, for agents on other kinds of ASP.NET Core site later.

### Create the portal

```powershell
dotnet new install uSync.Portal.Templates
```

```powershell
dotnet new usync-portal -n MyPortal
```

Options: `--https-port` and `--port` (the local HTTPS and HTTP ports, default 7080 and 5080) and `--portal-version` (the `uSync.Portal` version to reference, by default the template's own). Each site gets its own `UserSecretsId`.

The packages aren't on nuget.org yet. Use the Jumoo nightly feed or a local pack (see [Packing locally](#packing-locally)).

### Configure

1. Add each site to `sites.json` (no secrets; edits apply without a restart):

   ```json
   {
     "id": "acme-live",
     "name": "Acme (live)",
     "url": "https://www.acme.example",
     "group": "Acme",
     "clientId": "umbraco-back-office-dashboard",
     "secretRef": "SiteSecrets:acme-live",
     "features": ["indexes", "health", "logs", "usync", "publisher", "deploy"],
     "deploy": { "type": "github", "repo": "Jumoo/acme-site", "workflow": "deploy.yml", "ref": "main" }
   }
   ```

2. Set each site's secret, under its `secretRef`. The template's `Set-Secret.ps1` prompts for it, so it stays out of your shell history:

   ```powershell
   ./Set-Secret.ps1 SiteSecrets:acme-live
   ```

   On a server, use the `SiteSecrets__<id>` environment variable or a Key Vault secret `SiteSecrets--<id>`.

3. Optional settings (user secrets or environment variables, not `appsettings.json`):
   - **Sign-in:** see [Sign-in](#sign-in) below.
   - **GitHub deploys:** `Deploy:GitHub:Token` (Actions read/write, plus Contents read/write for Promote), or a GitHub App: `Deploy:GitHub:AppId`, `InstallationId`, `PrivateKey`.
   - **Azure DevOps deploys:** `Deploy:AzureDevOps:Token` (Code read/write, Build read/execute) and `Deploy:AzureDevOps:Organization`.

### Site types

Each site in `sites.json` has a `type`. It decides how the portal signs in to the site, which paths it may call there, how its status is read and which views it gets. Leave it out and the site is `umbraco`, so files written before types existed still work.

- **`umbraco`** signs in as the site's API User (`clientId`, `secretRef`), may only call `/umbraco/` paths, and reads its status from the Management API. It gets the Logs, Checks, Indexes and Cache views, the Umbraco box in Info, and the Backoffice link.
- **`http`** is any other web site: an ASP.NET app, a static site, anything with a url. Its status is a plain request for its url, or for its `status` endpoint if it has one. It gets Info (thumbnail, status, version, facts), Deploy and IIS.

```json
{
  "id": "shop",
  "name": "Shop",
  "url": "https://shop.example",
  "type": "http",
  "endpoints": { "status": "/health", "version": "/version", "deploymentInfo": "/deployment-info" },
  "credentials": { "type": "header", "headerName": "X-Api-Key" },
  "secretRef": "SiteSecrets:shop",
  "links": [ { "label": "App Insights", "url": "https://portal.azure.com/..." } ],
  "features": ["deploy", "iis"],
  "deploy": { "type": "github", "repo": "acme/shop", "workflow": "deploy.yml" }
}
```

- **`endpoints`** are paths on the site, by name. Only these paths, and the type's own prefixes, can be called on it.
  - `status`: an ASP.NET Core health check works, and its `Healthy`, `Degraded` or `Unhealthy` is read.
  - `version`: JSON with a `version` property, or plain text.
  - `deploymentInfo`: JSON with the running `commit` (and `branch`, `source`), for the Deploy view.
- **`credentials`** says how to sign in. The secret is always the one under `secretRef`.
  - `none`: no sign-in. The default for `http` sites.
  - `bearer`: the secret as a bearer token.
  - `header`: the secret in the header `headerName` names, an API key.
  - `basic`: HTTP Basic, with `username` (or `clientId`) and the secret as the password. WordPress application passwords work this way.
  - `clientCredentials`: an OAuth token from `tokenPath`, which is always on the site itself. Umbraco sites use this.
- **`links`** adds links to the site's header.

A component package can add a site type with `services.AddSiteType(new SiteType { ... })`, a way of signing in with an `ISiteAuthenticator` (`services.AddSiteAuthenticator<T>()`, picked by `credentials.type`, with its own settings in `credentials.options`), its status with an `ISiteStatusProvider`, and facts in every site's Info view with an `ISiteStatusContributor`. Its views pick their sites with `"conditions": { "siteType": "my-type" }` in its client manifest, and it can add boxes to the Info view with `infoSection` extensions.

### Settings schemas

The site's `appsettings.json` and `sites.json` start with a `"$schema"` that points at `appsettings-schema.json` and `sites-schema.json`. They describe every setting, and Visual Studio, VS Code and Rider use them for completion, hover help and warnings on a wrong name or value. The `uSync.Portal` package copies them into the site's folder on each build (overwriting them, and leaving them out of the publish). Set `<USyncPortalCopySchemas>false</USyncPortalCopySchemas>` in the site's project to stop that.

### Name and icon

The header's top left says uSync.Portal with the uSync logo. Set `Portal:Brand` to change it:

```json
"Portal": {
  "Brand": { "Name": "Acme", "NameSuffix": " sites", "Icon": "/acme-logo.svg" }
}
```

`Name` is bold and `NameSuffix` lighter after it; the browser tab's title is the two together. `Icon` is an image file in the site's `wwwroot` (the portal's Content-Security-Policy only allows its own images). Changes show on the next page load.

### Sign-in

With no provider set up, Development offers a "Local developer" login, for requests from this machine only. Production refuses to start without a provider.

Add providers under `Auth:Providers`, as many as you need, each under its own key. Register the portal with each provider using the callback `https://<host>/signin-<key>`, and put each `ClientSecret` in user secrets or an environment variable, not in the settings file:

```json
"Auth": {
  "Providers": {
    "microsoft": { "Type": "oidc", "DisplayName": "Microsoft", "Authority": "https://login.microsoftonline.com/<tenant id>/v2.0", "ClientId": "..." },
    "google":    { "Type": "oidc", "DisplayName": "Google", "Authority": "https://accounts.google.com", "ClientId": "..." },
    "github":    { "Type": "github", "ClientId": "..." }
  },
  "Access": [
    { "Provider": "microsoft", "Tenant": "<tenant id>" },
    { "Provider": "google", "EmailDomain": "jumoo.co.uk" },
    { "Provider": "github", "Org": "Jumoo" }
  ]
}
```

- **`oidc`** is any OpenID Connect provider: Entra ID, Google, Okta, Auth0, Keycloak and so on. **`github`** is a GitHub OAuth app.
- Anyone a provider knows can sign in, but only people an `Auth:Access` rule matches can use the portal. Everyone else sees "No access".
- A rule names one provider, and every condition in it must match:
  - `Anyone`
  - `User`
  - `Subject`
  - `Email` and `EmailDomain` (verified addresses only)
  - `Tenant` (Entra)
  - `Org` (GitHub)
- A settings mistake, such as a rule for a provider that isn't set up, stops the app starting. So does a rule a stranger could meet:
  - `Anyone` on GitHub (everyone with a GitHub account).
  - An OIDC `User` rule (`preferred_username`, which most providers let people choose) without a `Tenant`, unless the provider has `TrustUsername: true`.
  - An Entra ID `common`/`organizations`/`consumers` authority with a rule that has no `Tenant` or `Subject`, or with `TrustEmail`/`TrustUsername`.
  - An `http://` authority.
- Weaker choices are logged as warnings at start-up, such as a GitHub `User` rule (logins can be renamed and taken over: use `Subject`, the numeric id the sign-in log line shows).
- `appsettings-schema.json` describes every setting (see [Settings schemas](#settings-schemas)).
- The older `Auth:GitHub`, `Auth:Oidc` and `Auth:Admins` settings still work. An OIDC address in `Auth:Admins` only matches a verified email now, or the username with `TrustUsername`.

#### Sessions

- The session cookie is HttpOnly, SameSite=Strict, and HTTPS-only outside Development.
- A session ends after `Auth:SessionHours` idle (default 8) and `Auth:MaxSessionHours` after sign-in (default 12), however busy.
- Every request is checked against `Auth:Access` as it is now. Settings changes apply without a restart, so taking a rule out ends that person's session on their next request.
- Change `Auth:SessionVersion` to anything new to sign everyone out.
- Sign-ins, sign-outs, ended sessions and access-rule reloads are AUDIT log lines.

### Running

```powershell
dotnet run
```

The default launch profile is `https` (https://localhost:7080, plus http on 5080), using the ASP.NET Core development certificate. Trust it once per machine with `dotnet dev-certs https --trust`. `dotnet run --launch-profile http` runs on HTTP only.

A deployable folder (runs on IIS, App Service or any .NET 10 host):

```powershell
dotnet publish -c Release -o publish
```

Outside Development the portal requires HTTPS: plain HTTP is redirected to HTTPS (or refused with 403 when the HTTPS port isn't known), HSTS is sent, and the sign-in cookie is HTTPS-only. Behind a proxy that terminates TLS (App Service on Linux, nginx, a container host), set `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true` so the portal sees requests as HTTPS. `Portal:UseHttps` turns this on or off explicitly; turn it off only when something in front of the portal makes sure of HTTPS itself.

### Hosting and thumbnails

The Info view's home page thumbnail is a screenshot taken by a headless Edge or Chrome on the portal's server, so it needs a browser there. On IIS or any Windows machine with Edge or Chrome, it works. App Service on Windows doesn't let a browser run, and App Service's built-in Linux stack has none, so there the Info view shows "No preview" and everything else works. Set `Thumbnails:Enabled` to `false` to leave the picture out altogether; no browser is started then.

For thumbnails on Azure, run the portal as a Linux container: the template's `Dockerfile` installs Chromium on the .NET Alpine image (Ubuntu's chromium is a snap and won't run in a container) and sets `Thumbnails__BrowserPath` and `Thumbnails__NoSandbox`. Chromium runs without its sandbox there, because containers don't allow the user namespaces it needs; it runs as the non-root app user and only opens the sites in `sites.json`. The template's README covers the container settings.

## Working on the portal itself

This repo holds the packages, the template, and `server/`, a dev host that uses the portal from source.

| Path | What it is |
| --- | --- |
| `app/` | The front end (TypeScript, Lit, UUI). Vite builds it into `src/uSync.Portal.Client/wwwroot` |
| `src/uSync.Portal.Core` | The host: sites, sign-in, security, the component model |
| `src/uSync.Portal.Client` | The built front end as static web assets, served at `/` |
| `src/uSync.Portal.*` | The built-in components |
| `src/uSync.Portal` | The meta-package a site references |
| `src/uSync.Portal.Agent` | Installed in a managed site, not the portal: build stamping and reading what the site runs |
| `src/uSync.Portal.Umbraco.Agent` | The agent for Umbraco sites: the Management API endpoint |
| `templates/` | `uSync.Portal.Templates`, the `dotnet new usync-portal` template |
| `server/` | The in-repo dev host |

It needs Node.js as well as the .NET 10 SDK. Building `uSync.Portal.Client` (and the IIS, Publisher and uSync components) runs their Vite builds, so `dotnet build`, `run`, `publish` and `pack` need no separate npm step.

For local testing, `server/sites.json` lists the `C:\Source\Testing\v17\UmbDashboard` Source/Target pair (`dotnet run --project Source` and `--project Target`), and `npm run secrets` sets their secrets. For another site:

```powershell
dotnet user-secrets set "SiteSecrets:<id>" "<secret>" --project server
```

```powershell
npm install
```

Front-end work, in two terminals, then open http://localhost:5173 (Vite proxies the API to 5080):

```powershell
npm run server
```

```powershell
npm run app
```

As a single app on http://localhost:5080:

```powershell
npm start
```

The settings schemas are in `src/uSync.Portal/schema`; `server/`'s settings files point straight at them. Add a new setting there too, with a description: the shipped settings files have no comments, so the schema is where people read about it.

The dev host as a deployable folder in `publish/`:

```powershell
npm run publish
```

### Packing locally

`npm run pack:local` packs every package, the template included, into `artifacts/nupkg` with a prerelease version, `0.1.0-local.<timestamp>`. The version is in `Version.props`. Nothing is published.

```powershell
npm run pack:local
```

To try a pack, install the template from that folder:

```powershell
dotnet new install .\artifacts\nupkg\uSync.Portal.Templates.<version>.nupkg
```

Then create the test site in a folder with a `NuGet.Config` that points at the feed. If your NuGet setup uses package source mapping, map `uSync.Portal*` to it as well:

```xml
<configuration>
  <packageSources>
    <add key="portal-local" value="<repo>\artifacts\nupkg" />
  </packageSources>
  <packageSourceMapping>
    <packageSource key="portal-local">
      <package pattern="uSync.Portal" />
      <package pattern="uSync.Portal.*" />
    </packageSource>
  </packageSourceMapping>
</configuration>
```
