# Getting started

Create a portal, add one Umbraco site to it, and run it on your machine.

## What you need

- The .NET 10 SDK.
- One or more Umbraco v17+ sites the portal can reach over HTTPS.

## 1. Install the template

The packages are on [nuget.org](https://www.nuget.org/packages/uSync.Portal). With no stable release yet, this installs the latest pre-release:

```powershell
dotnet new install uSync.Portal.Templates
```

The [releases page](https://github.com/Jumoo/uSync.Portal/releases) lists what's in each one. The project the template creates references the same version of `uSync.Portal`.

To try a build from `main` before it's released, add the Jumoo nightly feed and install from it:

```powershell
dotnet nuget add source https://nightly.jumoo.uk/index.json -n "Jumoo Nightly"
```

Or build the packages yourself: see [Packing locally](https://github.com/Jumoo/uSync.Portal/blob/main/CONTRIBUTING.md#packing-locally).

## 2. Create the portal

```powershell
dotnet new usync-portal -n MyPortal
```

The template's options:

| Option | Default | What it sets |
| --- | --- | --- |
| `--https-port` | `7080` | The local HTTPS port in `launchSettings.json`. |
| `--port` | `5080` | The local HTTP port. |
| `--portal-version` | the template's own | The `uSync.Portal` version the project references. |

You get:

| File | What it's for |
| --- | --- |
| `Program.cs` | Three lines: `AddUSyncPortal()`, `UseUSyncPortal()`, `Run()`. |
| `sites.json` | The sites the portal shows. See [Sites](sites.md). |
| `appsettings.json` | Sign-in, branding, deploys and the other [settings](settings.md). |
| `Set-Secret.ps1` | Puts a secret in user secrets, prompting for the value so it stays out of your shell history. |
| `Dockerfile` | For running the portal as a Linux container. See [Hosting](hosting.md#containers). |

Each new project gets its own `UserSecretsId`, so two portals on one machine don't share secrets.

## 3. Set up the Umbraco site

The portal signs in to each Umbraco site as an API User. In the site's backoffice:

1. Create a user group with only the sections the portal needs. Settings covers indexes, health checks and uSync.
2. Add an API User to that group.
3. Give the API User a client credential whose id starts `umbraco-back-office-`, such as `umbraco-back-office-portal`. Copy the secret.

[Setting up an Umbraco site](umbraco-sites.md) covers this in more detail, along with the agent package the Deploy view uses.

## 4. Add the site

Add it to `sites.json`:

```json
{
  "$schema": "./sites-schema.json",
  "sites": [
    {
      "id": "acme-live",
      "name": "Acme (live)",
      "group": "Acme",
      "url": "https://www.acme.example",
      "clientId": "umbraco-back-office-portal",
      "secretRef": "SiteSecrets:acme-live",
      "features": ["indexes", "cache", "health", "logs", "usync"]
    }
  ]
}
```

Then store the client secret under the name in `secretRef`:

```powershell
./Set-Secret.ps1 SiteSecrets:acme-live
```

`sites.json` never holds a secret. Changes to it apply without a restart.

## 5. Run it

```powershell
dotnet run
```

Open https://localhost:7080. The portal uses the ASP.NET Core development certificate; if the browser doesn't trust it, trust it once on this machine:

```powershell
dotnet dev-certs https --trust
```

In Development, with no sign-in provider set up, the portal offers a "Local developer" sign-in to requests from this machine only. Before you host the portal anywhere else, set up a provider and access rules: see [Sign-in](sign-in.md). Outside Development the portal won't start without one.

## Next

- Turn on more [features](features.md) for the site, such as Publisher or Deploy.
- List sites that aren't Umbraco: see [Site types](sites.md#site-types).
- [Host the portal](hosting.md) somewhere your team can reach it.
