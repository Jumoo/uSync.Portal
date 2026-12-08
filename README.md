# uSync Portal

A small dashboard for several Umbraco v17+ sites, listed in one config file. It shows each site's health and calls its Management API: rebuild indexes and caches, run health checks, read logs, push and pull with uSync.Complete Publisher, and trigger deploys (GitHub Actions or Azure DevOps). Per-site API secrets stay on the server.

It's one ASP.NET Core (.NET 10) app with a TypeScript, Lit and UUI front end. Experimental, dev only.

## Setting up

### Prerequisites

- .NET 10 SDK and Node.js
- One or more Umbraco v17+ sites. For local testing, the `C:\Source\Testing\v17\UmbDashboard` Source/Target pair (`dotnet run --project Source` and `--project Target`).

### Each Umbraco site

1. Create a user group with only the sections the dashboard needs (Settings covers indexes, health checks and uSync).
2. Add an API User to that group, with a client credential whose id starts `umbraco-back-office-` (for example `umbraco-back-office-dashboard`).
3. For Publisher pushes, the sites need matching Publisher `AppId`/`AppKey` settings.

### The dashboard

1. Add each site to `server/sites.json` (no secrets; edits apply without a restart):

   ```json
   {
     "id": "acme-live",
     "name": "Acme (live)",
     "url": "https://www.acme.example",
     "group": "Acme",
     "clientId": "umbraco-back-office-dashboard",
     "secretRef": "SiteSecrets:acme-live",
     "features": ["indexes", "healthChecks", "logs", "publisher", "deploy"],
     "deploy": { "type": "github", "repo": "Jumoo/acme-site", "workflow": "deploy.yml", "ref": "main" }
   }
   ```

2. Install packages and set the site secrets:

   ```powershell
   npm install
   ```

   ```powershell
   npm run secrets
   ```

   `npm run secrets` sets the test pair's secrets. For another site:

   ```powershell
   dotnet user-secrets set "SiteSecrets:<id>" "<secret>" --project server
   ```

   On a server, use the `SiteSecrets__<id>` environment variable or a Key Vault secret `SiteSecrets--<id>`.

3. Optional settings (user secrets or environment variables, not `appsettings.json`):
   - **Sign-in:** see [Sign-in](#sign-in) below.
   - **GitHub deploys:** `Deploy:GitHub:Token` (Actions read/write, plus Contents read/write for Promote), or a GitHub App: `Deploy:GitHub:AppId`, `InstallationId`, `PrivateKey`.
   - **Azure DevOps deploys:** `Deploy:AzureDevOps:Token` (Code read/write, Build read/execute) and `Deploy:AzureDevOps:Organization`.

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
- A settings mistake, such as a rule for a provider that isn't set up, stops the app starting.
- The comments in [server/appsettings.json](server/appsettings.json) describe every setting.
- The older `Auth:GitHub`, `Auth:Oidc` and `Auth:Admins` settings still work.

### Running

Front-end work, in two terminals, then open http://localhost:5173:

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

A deployable folder in `publish/` (runs on IIS, App Service or any .NET 10 host):

```powershell
npm run publish
```
