# Hosting

Where the portal can run, and what to set up there. The portal is an ASP.NET Core app on .NET 10, so it runs anywhere .NET 10 does: IIS, Azure App Service, a container, or a plain Windows or Linux server.

Before you host it anywhere but your own machine:

- Set up a sign-in provider and access rules ([Sign-in](sign-in.md)). Outside Development the portal won't start without one.
- Put the site secrets, sign-in client secrets and deploy tokens in environment variables or Key Vault.
- Make sure the portal can reach each site over HTTPS.

## What it keeps

There's no database. Everything the portal knows comes from a few files, and everything it shows about a site it asks that site for when you look:

| What | Where |
| --- | --- |
| The sites | `sites.json` |
| Settings and secrets | `appsettings.json`, environment variables, user secrets or Key Vault |
| The sign-in keys | A folder ASP.NET Core picks, or `Portal:KeysPath` (see [Data protection keys](#data-protection-keys)) |
| Who did what | The log's `AUDIT` lines, wherever your logs go (see [Logs](#logs)), and `activity.jsonl` in `Portal:DataPath` (`App_Data` by default) for the [Activity](features.md#activity) page |

To back up a portal, keep its `sites.json` and settings. Losing the keys only signs everyone out. To move a portal, deploy it somewhere new with the same files. Home page thumbnails are kept in memory for 10 minutes and taken again after that.

## Publishing

```powershell
dotnet publish -c Release -o publish
```

The `publish` folder is the whole portal, front end included. Copy it to the server, or deploy it from your pipeline as you would any ASP.NET Core app.

`sites.json` is published with the app. Changes to it apply without a restart.

## HTTPS

Outside Development the portal requires HTTPS:

- Plain HTTP is redirected to HTTPS, or refused with 403 when the portal doesn't know its HTTPS port.
- It sends HSTS.
- The sign-in cookie is HTTPS-only.
- It won't send a site's secret to a plain-HTTP site that isn't on the same machine.

Behind a proxy that ends TLS in front of the portal (App Service on Linux, Container Apps, nginx), set this environment variable so the portal sees requests as HTTPS:

```
ASPNETCORE_FORWARDEDHEADERS_ENABLED=true
```

`Portal:UseHttps` turns all of this on or off. Only turn it off when something in front of the portal makes sure of HTTPS and can't pass the scheme on.

On your machine, `dotnet run` uses the `https` profile and the ASP.NET Core development certificate. `dotnet run --launch-profile http` runs on HTTP only.

## Where it can run

| Host | Works | Thumbnails |
| --- | --- | --- |
| IIS, or a Windows server | Yes | Yes, with Edge or Chrome installed |
| App Service on Windows | Yes | No: the sandbox doesn't let a browser run |
| App Service on Linux (built-in .NET stack) | Yes | No: there's no browser in the image |
| A Linux container (Web App for Containers, Container Apps, any Docker host) | Yes | Yes, with the ready-made image or the template's `Dockerfile` |

The [IIS feature](features.md#iis) needs the portal on the same Windows server as the sites it manages, running as an identity that can manage IIS.

For a step-by-step setup on App Service on Linux, from creating the web app to signing in, see [Azure App Service](azure.md).

## Thumbnails

The Info view shows a screenshot of each site's home page, taken by a headless Edge or Chrome on the portal's server. Where no browser can run, the view shows "No preview" and everything else works.

To leave the picture out altogether, and never start a browser:

```json
"Thumbnails": { "Enabled": false }
```

`Thumbnails:BrowserPath` points at a browser that isn't in the usual place. Screenshots are kept for 10 minutes.

## IIS

1. Install the [ASP.NET Core Hosting Bundle](https://learn.microsoft.com/aspnet/core/host-and-deploy/iis/hosting-bundle) for .NET 10.
2. Create a site pointing at the `publish` folder, with an HTTPS binding.
3. Set the secrets as environment variables on the app pool, or in the site's `web.config` `<environmentVariables>`, or use Key Vault.

For the IIS feature, run the app pool as an identity that can manage IIS.

## Containers

To run the portal without building anything, use the ready-made image: see [Docker](docker.md). The rest of this section is about building your own image from a portal made from the template.

The template's `Dockerfile` builds the portal on the .NET Alpine image and installs Chromium for thumbnails.

```powershell
docker build -t myportal .
```

```powershell
docker run -p 8080:8080 myportal
```

In the container:

- The portal listens on HTTP port 8080 and expects TLS to end in front of it, with `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true`.
- There are no user secrets. Pass the secrets as environment variables (`SiteSecrets__acmeLive`, `Auth__Providers__github__ClientSecret`) or from Key Vault.
- `sites.json` is copied into the image. Rebuild after changing it, or mount your own over `/app/sites.json`.
- Chromium runs without its sandbox (`Thumbnails__NoSandbox=true`), because containers don't allow the user namespaces it needs. It runs as the image's non-root user and only opens the sites in `sites.json`. Don't set this outside a container.
- Each screenshot starts a browser that needs about 200 to 300 MB while it runs. It works on an App Service Free (F1) plan, but each one counts against F1's 60 CPU minutes a day (see [Azure App Service](azure.md#run-it-as-a-container)).
- The restore reads packages from nuget.org. To build from a nightly or local feed, add a `NuGet.Config` next to the `Dockerfile` that points at it.

### Data protection keys

The sign-in cookie is protected by ASP.NET Core's data protection keys. In a container they live in the container's own filesystem. `docker restart` keeps them, but removing the container, or deploying a new image, loses them and signs everyone out, and a second instance can't read the first one's cookies.

On Docker, mount a volume over the key folder, `/home/app/.aspnet/DataProtection-Keys`. On App Service, set `WEBSITES_ENABLE_APP_SERVICE_STORAGE=true` and the keys go to the app's `/home` storage (see [Azure App Service](azure.md#run-it-as-a-container)). For several instances elsewhere, keep the keys somewhere shared, such as Azure Blob Storage protected with Key Vault. See [Configure ASP.NET Core Data Protection](https://learn.microsoft.com/aspnet/core/security/data-protection/configuration/overview).

The same applies to a web farm. App Service's built-in stacks are the exception: there ASP.NET Core keeps the keys in the app's `/home` storage, which survives restarts and deploys and is shared between instances, so there's nothing to set up (see [Azure App Service](azure.md#restarts-and-sign-ins)).

## Logs

The portal logs through ASP.NET Core's logging, so it goes wherever you send your app's logs. Lines that start `AUDIT` record who signed in and out, and who changed what on which site: keep them.
