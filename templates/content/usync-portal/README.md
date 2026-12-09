# PortalSite

A [uSync.Portal](https://github.com/Jumoo/uSync.Portal) site: one dashboard for several Umbraco v17+ sites. The portal, its front end and its components come from the `uSync.Portal` package, so there's nothing to build here but this project.

## Each Umbraco site

1. Create a user group with only the sections the portal needs (Settings covers indexes, health checks and uSync).
2. Add an API User to that group, with a client credential whose id starts `umbraco-back-office-` (for example `umbraco-back-office-portal`).
3. For Publisher pushes, the sites need matching Publisher `AppId`/`AppKey` settings.

## Configure

### Settings help

`appsettings.json` and `sites.json` point at `appsettings-schema.json` and `sites-schema.json`, which describe every setting. Visual Studio, VS Code and Rider use them for completion, descriptions on hover, and warnings on a wrong name or value. The `uSync.Portal` package copies them into this folder on each build, so build once after creating the site; they're overwritten each time, and not published. Set the `USyncPortalCopySchemas` property to `false` to stop the copy.


1. List the sites in `sites.json`. Its schema describes each setting (see [Settings help](#settings-help)).
2. Put each site's client secret in user secrets, under the name its `secretRef` gives. `Set-Secret.ps1` prompts for the value, so it stays out of your shell history:

   ```powershell
   ./Set-Secret.ps1 SiteSecrets:my-site
   ```

   Use `https` site URLs: when the portal requires HTTPS (everywhere but Development) it won't send a secret to a plain-HTTP site that isn't on the same machine.

   On a server, use the `SiteSecrets__my-site` environment variable or a Key Vault secret `SiteSecrets--my-site`.

3. Sign-in: with no provider set up, Development offers a "Local developer" login for requests made directly from this machine. Anywhere else, add a provider and access rules under `Auth` in `appsettings.json`, with the client secret in user secrets:

   ```powershell
   ./Set-Secret.ps1 Auth:Providers:github:ClientSecret
   ```

   Prefer rules that can't be met by someone else: a GitHub `Org` or `Subject` (the numeric user id), an Entra ID `Tenant`, a verified `Email`. Rules a stranger could meet stop the portal starting; weaker ones are logged as warnings at start-up. Access rules apply without a restart, and changing `Auth:SessionVersion` signs everyone out.

4. Name and icon (optional): `Portal:Brand` in `appsettings.json` sets the name and icon in the header's top left. Put the icon in a `wwwroot` folder in this project and give its path, for example `"Icon": "/acme-logo.svg"`.

5. Deploys (optional): `Deploy:GitHub:Token`, or `Deploy:AzureDevOps:Token` and `Deploy:AzureDevOps:Organization`, in user secrets (`./Set-Secret.ps1 Deploy:GitHub:Token`).

## Run

```powershell
dotnet run
```

Then open https://localhost:PORTAL_HTTPS_PORT. The first profile, `https`, is the default; it uses the ASP.NET Core development certificate, so trust it once on each machine:

```powershell
dotnet dev-certs https --trust
```

`dotnet run --launch-profile http` runs on http://localhost:PORTAL_HTTP_PORT only. Outside Development the portal requires HTTPS (`Portal:UseHttps` in `appsettings.json`).

## Publish

```powershell
dotnet publish -c Release -o publish
```

The `publish` folder is the whole portal, front end included. It runs on IIS, App Service or any .NET 10 host. Production refuses to start without a sign-in provider.

## Hosting and the home page thumbnail

The Info view shows a screenshot of each site's home page, taken by a headless Edge or Chrome on the portal's own server. Where the portal runs decides whether there's a browser to take it:

- **IIS, or a Windows machine:** works when Edge or Chrome is installed.
- **App Service on Windows:** no thumbnails. The App Service sandbox doesn't let a browser run, so the Info view shows "No preview". Everything else works.
- **App Service on Linux, built-in .NET stack:** no browser in the image, so no thumbnails.
- **A Linux container (Web App for Containers, Container Apps, any Docker host):** use the `Dockerfile` here. It installs Chromium and sets the portal up for it.

Where thumbnails can't work, or you don't want them, turn them off in `appsettings.json` and the Info view leaves the picture out instead of showing "No preview":

```json
"Thumbnails": { "Enabled": false }
```

```powershell
docker build -t portalsite .
```

```powershell
docker run -p 8080:8080 portalsite
```

In the container:

- The portal listens on HTTP port 8080 and expects TLS to end in front of it (`ASPNETCORE_FORWARDEDHEADERS_ENABLED=true`, which App Service and Container Apps need).
- There are no user secrets. Give the site secrets and sign-in settings as environment variables (`SiteSecrets__my-site`, `Auth__Providers__github__ClientSecret`) or from Key Vault.
- The sign-in cookie's data protection keys live in the container, so a restart or redeploy signs everyone out, and a second instance can't read the first one's cookies. For more than a quick test, keep the keys somewhere shared (Azure Blob Storage with Key Vault, through `AddDataProtection()`).
- `sites.json` is copied into the image, so rebuild after changing it, or mount your own over `/app/sites.json`.
- Chromium runs without its sandbox (`Thumbnails__NoSandbox=true`), because containers don't allow the user namespaces it needs. It runs as the image's non-root user and only opens the sites in `sites.json`. Don't set this outside a container.
- Each screenshot starts a browser that needs about 200–300 MB while it runs. Pictures are kept for 10 minutes, so an App Service B1 plan or above is enough.
- The restore reads packages from nuget.org. To build from a nightly or local feed, add a `NuGet.Config` next to the `Dockerfile` that points at it.
