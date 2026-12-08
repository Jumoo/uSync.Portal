# PortalSite

A [uSync.Portal](https://github.com/Jumoo/uSync.Portal) site: one dashboard for several Umbraco v17+ sites. The portal, its front end and its components come from the `uSync.Portal` package, so there's nothing to build here but this project.

## Each Umbraco site

1. Create a user group with only the sections the portal needs (Settings covers indexes, health checks and uSync).
2. Add an API User to that group, with a client credential whose id starts `umbraco-back-office-` (for example `umbraco-back-office-portal`).
3. For Publisher pushes, the sites need matching Publisher `AppId`/`AppKey` settings.

## Configure

1. List the sites in `sites.json`. The comments at the top of the file describe each setting.
2. Put each site's client secret in user secrets, under the name its `secretRef` gives:

   ```powershell
   dotnet user-secrets set "SiteSecrets:my-site" "<client secret>"
   ```

   On a server, use the `SiteSecrets__my-site` environment variable or a Key Vault secret `SiteSecrets--my-site`.

3. Sign-in: with no provider set up, Development offers a "Local developer" login for requests from this machine. Anywhere else, add a provider and access rules under `Auth` in `appsettings.json` (the comments there describe every setting), with the client secret in user secrets:

   ```powershell
   dotnet user-secrets set "Auth:Providers:github:ClientSecret" "<secret>"
   ```

4. Deploys (optional): `Deploy:GitHub:Token`, or `Deploy:AzureDevOps:Token` and `Deploy:AzureDevOps:Organization`, in user secrets.

## Run

```powershell
dotnet run
```

Then open https://localhost:PORTAL_HTTPS_PORT. The first profile, `https`, is the default; it uses the ASP.NET Core development certificate, so trust it once on each machine:

```powershell
dotnet dev-certs https --trust
```

`dotnet run --launch-profile http` runs on http://localhost:PORTAL_HTTP_PORT only. Run the portal over HTTPS anywhere but your own machine: its sign-in cookies and the site secrets it handles need it.

## Publish

```powershell
dotnet publish -c Release -o publish
```

The `publish` folder is the whole portal, front end included. It runs on IIS, App Service or any .NET 10 host. Production refuses to start without a sign-in provider.
