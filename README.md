# uSync.Portal

[![uSync.Portal versions](https://releases.jumoo.co.uk/badges/versions/uSync.Portal.svg)](https://releases.jumoo.co.uk/package.html?name=uSync.Portal)
[![uSync.Portal downloads](https://releases.jumoo.co.uk/badges/downloads/uSync.Portal.svg)](https://www.nuget.org/packages/uSync.Portal)

One dashboard for all your Umbraco sites. List your sites in a config file and the portal shows each one's health, and lets you rebuild indexes and caches, run health checks, read logs, run uSync reports, imports and exports, push and pull with uSync.Complete Publisher, and start deploys from GitHub Actions or Azure DevOps. Each site's API secret stays on the portal's server, never in the browser.

It's built for Umbraco v17+ sites, but any web site can be listed too.

There's no database to set up. The portal is your `sites.json` and a few settings: it asks each site for its state when you look, and keeps nothing else. Back up those files and you've backed up the portal.

![The uSync.Portal dashboard](docs/images/portal.png)

> [!NOTE]
> uSync.Portal is in beta. The packages are on [nuget.org](https://www.nuget.org/packages/uSync.Portal) as pre-releases, and settings may change between releases, so try it on test sites first.

## Install

You need the .NET 10 SDK. Install the template, then create a portal:

```powershell
dotnet new install uSync.Portal.Templates@0.1.1-beta
```

With no stable release yet, you need to give the version, because `dotnet new install` doesn't pick a pre-release on its own. The [releases page](https://github.com/Jumoo/uSync.Portal/releases) lists the latest version and what's in each one.

```powershell
dotnet new usync-portal -n MyPortal
```

The new project is a small ASP.NET Core site. The portal, its front end included, comes from the `uSync.Portal` NuGet package, so there's no front-end build.

Or skip the project and run the ready-made Docker image, `ghcr.io/jumoo/usync-portal`, with your own `sites.json`: see [Docker](docs/docker.md).

## Configure

1. In each Umbraco site, add an API User with a client credential whose id starts `umbraco-back-office-`. Put it in a user group with only the sections the portal needs. See [Setting up an Umbraco site](docs/umbraco-sites.md).

2. List the site in the portal's `sites.json`:

   ```json
   {
     "sites": [
       {
         "id": "acme-live",
         "name": "Acme (live)",
         "url": "https://www.acme.example",
         "clientId": "umbraco-back-office-portal",
         "secretRef": "SiteSecrets:acmeLive",
         "features": ["indexes", "cache", "health", "logs", "usync"]
       }
     ]
   }
   ```

3. Store the site's client secret in user secrets. `Set-Secret.ps1` prompts for it, so it stays out of your shell history:

   ```powershell
   ./Set-Secret.ps1 SiteSecrets:acmeLive
   ```

4. Run the portal and open https://localhost:7080:

   ```powershell
   dotnet run
   ```

In Development you sign in as "Local developer". Anywhere else the portal needs a sign-in provider (Entra ID, Google, GitHub or any OpenID Connect provider) and access rules: see [Sign-in](docs/sign-in.md).

## Documentation

The [docs at portal.jumoo.co.uk](https://portal.jumoo.co.uk) cover setting up sites, every setting, sign-in, deploys, hosting and writing your own components.

## Contributing and security

See [CONTRIBUTING.md](CONTRIBUTING.md) to build the portal from source. Report security problems privately, as [SECURITY.md](SECURITY.md) describes, not in a public issue.

## Licence

uSync.Portal is open source under the [Mozilla Public License 2.0](LICENSE).
