# Sites

The portal's sites are listed in `sites.json`, next to `appsettings.json`. This page covers every setting a site can have.

`sites.json` holds no secrets. Edits apply without a restart. It starts with `"$schema": "./sites-schema.json"`, so your editor shows each setting's description and warns about a wrong name or value (see [Settings schemas](settings.md#settings-schemas)).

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
      "secretRef": "SiteSecrets:acmeLive",
      "features": ["indexes", "cache", "health", "logs", "usync", "publisher", "deploy"],
      "deploy": { "type": "github", "repo": "acme/website", "workflow": "deploy.yml", "ref": "main" }
    }
  ]
}
```

## Settings

| Setting | Required | What it is |
| --- | --- | --- |
| `id` | yes | The site's id, used in the portal's URLs (`#/site/acme-live`). Letters, digits, dashes and underscores; unique. |
| `name` | yes | The name shown in the portal. |
| `url` | yes | The site's address, which the portal calls. Use `https`, unless the site is on the portal's own machine. |
| `type` | | `umbraco` (the default) or `http`. See [Site types](#site-types). |
| `group` | | Sites with the same group are listed together. |
| `clientId` | Umbraco | The client id the portal signs in as. |
| `secretRef` | Umbraco | The settings key that holds the site's secret, such as `SiteSecrets:acmeLive`. Never the secret itself. |
| `features` | | The views the site gets. See [Features](features.md). |
| `backofficeUrl` | | Umbraco: where the Backoffice link goes, when it isn't `<url>/umbraco`. |
| `links` | | More links in the site's header: `[{ "label": "App Insights", "url": "https://..." }]`. |
| `credentials` | | How to sign in to the site, when it isn't the site type's own way. See [Credentials](#credentials). |
| `endpoints` | | Paths on the site the portal asks about. See [Endpoints](#endpoints). |
| `deploy` | | For the `deploy` feature. See [Deploys](deploys.md). |
| `iis` | | For the `iis` feature: `{ "site": "Acme", "appPool": "Acme" }`. See [Features](features.md#iis). |

## Secrets

Each site's secret (a client secret, bearer token or API key) lives in the portal's configuration under the name in `secretRef`. Where you put it depends on where the portal runs:

| Where | How |
| --- | --- |
| Your machine | User secrets: `./Set-Secret.ps1 SiteSecrets:acmeLive` |
| A server or App Service | The environment variable `SiteSecrets__acmeLive` |
| Azure Key Vault | The secret `SiteSecrets--acmeLive` |

`Set-Secret.ps1` prompts for the value, so it doesn't end up in your shell history.

Use only letters and digits in the name after `SiteSecrets:`, even when the site's `id` has a hyphen. App Service on Linux refuses an app setting named `SiteSecrets__acme-live`, and Key Vault refuses a secret named `SiteSecrets--acme_live`. `SiteSecrets:acmeLive` works everywhere.

The portal only sends a site's secret to that site's own address. When the portal requires HTTPS (everywhere but Development), it won't send a secret to a plain-HTTP site that isn't on the same machine.

## Site types

A site's `type` decides how the portal signs in to it, which paths it may call there, how it reads the site's status, and which views it can have. Leave `type` out and the site is `umbraco`.

### `umbraco`

An Umbraco v17+ site.

- Signs in as the site's API User, with `clientId` and the secret under `secretRef`, at the backoffice token endpoint.
- Only paths under `/umbraco/` can be called.
- Status comes from the Management API's server status and information.
- Gets every view: Info (with an Umbraco box), Logs, Checks, Indexes, Cache, uSync, Publisher, Deploy and IIS, and a Backoffice link in the header.

### `http`

Any other web site: an ASP.NET Core app, a static site, a WordPress site, anything with a URL.

- No sign-in unless you give `credentials`.
- Only the paths in its `endpoints` can be called.
- Status is a request for its `status` endpoint, or for its `url` when it has none.
- Gets Info (thumbnail, status, version, facts), Deploy and IIS.

```json
{
  "id": "shop",
  "name": "Shop",
  "url": "https://shop.example",
  "type": "http",
  "endpoints": { "status": "/health", "version": "/version", "deploymentInfo": "/deployment-info" },
  "credentials": { "type": "header", "headerName": "X-Api-Key" },
  "secretRef": "SiteSecrets:shop",
  "links": [ { "label": "App Insights", "url": "https://portal.azure.com/" } ],
  "features": ["deploy", "iis"],
  "deploy": { "type": "github", "repo": "acme/shop", "workflow": "deploy.yml" }
}
```

A component package can add more site types: see [Writing components](extending.md#site-types).

## Endpoints

`endpoints` names paths on the site the portal asks about. They add to, or replace, the site type's own. These are the only paths, along with the type's own prefixes, the portal will call on the site.

| Name | What the portal expects |
| --- | --- |
| `status` | Whether the site is up. An [ASP.NET Core health check](https://learn.microsoft.com/aspnet/core/host-and-deploy/health-checks) works: `Healthy`, `Degraded` and `Unhealthy` are read. Without one, the portal requests the site's `url`. |
| `version` | The site's version: JSON with a `version` property, or plain text. |
| `deploymentInfo` | The commit the site runs, for the Deploy view: JSON with `commit`, and optionally `branch` and `source`. `uSync.Portal.Agent` can produce it. |

Every endpoint is a path on the site (`/health`), never a full URL.

## Credentials

`credentials` says how the portal signs in to the site. Leave it out to use the site type's own way. The secret is always the one under `secretRef`.

| `type` | How it signs in | Other settings |
| --- | --- | --- |
| `none` | Doesn't. The default for `http` sites. | |
| `bearer` | Sends the secret as a bearer token. | |
| `header` | Sends the secret in a header: an API key. | `headerName` |
| `basic` | HTTP Basic, with the secret as the password. WordPress application passwords work this way. | `username` (or the site's `clientId`) |
| `clientCredentials` | Gets an OAuth token with the client credentials flow, as `clientId`. Umbraco sites use this. | `tokenPath` (a path on the site itself), `scope` |

```json
"credentials": { "type": "clientCredentials", "tokenPath": "/connect/token", "scope": "portal" }
```

`tokenPath` is always a path on the site, so the secret never goes to another host. A component's own credentials type can take more settings in `credentials.options`; never put a secret there.

## Groups and order

The site list shows sites grouped by `group`, in the order they appear in `sites.json`. Sites without a group are listed under "Sites".
