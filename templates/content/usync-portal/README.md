# PortalSite

A [uSync.Portal](https://github.com/Jumoo/uSync.Portal) site: one dashboard for several Umbraco v17+ sites. The portal, its front end and its components come from the `uSync.Portal` package, so there's nothing to build here but this project.

## Each Umbraco site

1. Create a user group with only the sections the portal needs (Settings covers indexes, health checks and uSync).
2. Add an API User to that group, with a client credential whose id starts `umbraco-back-office-` (for example `umbraco-back-office-portal`).
3. For Publisher pushes, the sites need matching Publisher `AppId`/`AppKey` settings.

## Configure

1. List the sites in `sites.json`. The comments at the top of the file describe each setting.
2. Put each site's client secret in user secrets, under the name its `secretRef` gives. `Set-Secret.ps1` prompts for the value, so it stays out of your shell history:

   ```powershell
   ./Set-Secret.ps1 SiteSecrets:my-site
   ```

   Use `https` site URLs: when the portal requires HTTPS (everywhere but Development) it won't send a secret to a plain-HTTP site that isn't on the same machine.

   On a server, use the `SiteSecrets__my-site` environment variable or a Key Vault secret `SiteSecrets--my-site`.

3. Sign-in: with no provider set up, Development offers a "Local developer" login for requests made directly from this machine. Anywhere else, add a provider and access rules under `Auth` in `appsettings.json` (the comments there describe every setting), with the client secret in user secrets:

   ```powershell
   ./Set-Secret.ps1 Auth:Providers:github:ClientSecret
   ```

   Prefer rules that can't be met by someone else: a GitHub `Org` or `Subject` (the numeric user id), an Entra ID `Tenant`, a verified `Email`. Rules a stranger could meet stop the portal starting; weaker ones are logged as warnings at start-up. Access rules apply without a restart, and changing `Auth:SessionVersion` signs everyone out.

4. Deploys (optional): `Deploy:GitHub:Token`, or `Deploy:AzureDevOps:Token` and `Deploy:AzureDevOps:Organization`, in user secrets (`./Set-Secret.ps1 Deploy:GitHub:Token`).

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
