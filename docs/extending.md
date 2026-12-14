# Writing components

Every feature in the portal is a component: the Umbraco views, uSync, Publisher, Deploy and IIS are all built the same way you'd build your own. A component can add API endpoints, views in the browser, site types, ways of signing in to sites, status facts and deploy providers.

> The component model is new and may change before the first release.

## The shape of a component

A component is a .NET class library (a Razor class library if it has views) that references `uSync.Portal.Core`. It has:

- a class that implements `IPortalComponent`, for its services and endpoints
- optionally, a `portal-manifest.json` and the JavaScript modules for its views, in `wwwroot`

Add the package to a portal project and it's found at start-up: `AddUSyncPortal()` loads every component in the app and the libraries it references. There's nothing to register in `Program.cs`.

## The server side

```csharp
using uSync.Portal.Components;
using uSync.Portal.Endpoints;

namespace Acme.Portal.Backups;

public class BackupsComponent : IPortalComponent
{
    public const string Feature = "backups";

    public void ConfigureServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddPortalClientManifest<BackupsComponent>();
    }

    public void MapEndpoints(PortalEndpoints endpoints)
    {
        // GET /api/sites/{id}/backups
        endpoints.Sites.MapGet("{id}/backups", (SiteActions c, string id)
            => c.Forward(id, Feature, s => c.Client.GetAsync(s, "/umbraco/acme/api/v1/backups")));

        // POST /api/sites/{id}/backups: changes the site, so it's audited
        endpoints.Sites.MapPost("{id}/backups", (SiteActions c, string id)
            => c.Forward(id, Feature, s => c.Client.PostAsync(s, "/umbraco/acme/api/v1/backups"), "start backup"));
    }
}
```

- The class needs a public parameterless constructor.
- `endpoints.Sites` is the `/api/sites` route group, already limited to signed-in people an access rule lets in. Put per-site endpoints under `{id}/...`. `endpoints.App` is the app itself, for anything else.
- `SiteActions.Forward` checks the site exists and lists the feature, calls the site, and passes its answer back. Give it an audit message for anything that changes the site.
- `SiteClient` signs in to the site the way its type says, and only calls paths its type allows. Use fixed paths: never build one from what the browser sends without checking it.

### Choosing components in code

To leave out a component the portal would find, or add one it doesn't:

```csharp
builder.AddUSyncPortal(portal =>
{
    portal.RemoveComponent<IisComponent>();
    portal.AddComponent<BackupsComponent>();
});
```

Set `portal.Discover = false` to load only the components you add.

## The browser side

### The manifest

`wwwroot/portal-manifest.json` lists what the component adds to the front end. `AddPortalClientManifest<T>()` registers it, served at `/_content/<assembly name>/portal-manifest.json`.

```json
{
  "name": "Acme.Portal.Backups",
  "extensions": [
    {
      "type": "siteView",
      "alias": "acme.siteView.backups",
      "name": "Backups",
      "weight": 650,
      "js": "backups-panel.js",
      "elementName": "acme-backups-panel",
      "meta": { "label": "Backups", "icon": "box" },
      "conditions": { "feature": "backups", "siteType": "umbraco" }
    }
  ]
}
```

| Property | What it is |
| --- | --- |
| `type` | `siteView`: a tab on a site's page. `infoSection`: a box in the Info view. `overviewColumn`: a column in the landing page's table of sites; its element gets `site` and `state` for each row and should render something short. |
| `alias` | Unique. Registering the same alias again replaces it, so a component can replace a built-in view. |
| `weight` | Higher comes first. |
| `js` | The module that defines the element, next to the manifest. Loaded the first time the view opens. |
| `elementName` | The custom element the module defines. |
| `meta.label`, `meta.icon` | The tab's label (the column heading, for `overviewColumn`), and a [UUI icon](https://uui.umbraco.com/) name. |
| `meta.ownBox` | `siteView`: the view lays out its own `uui-box`es. Otherwise it goes in one box headed with the label. |
| `meta.wide` | `infoSection`: the box runs the full width of the Info view. |
| `conditions` | Which sites get it: `feature` (the site lists it in `sites.json`) and `siteType`. Every condition given must match. |

### The view

A view is a [Lit](https://lit.dev/) element. Import Lit and the portal's helpers from `@usync/portal`, the portal's SDK, rather than bundling your own:

```ts
import { LitElement, api, describeError, html, panelStyles, type Site } from '@usync/portal';

class BackupsPanel extends LitElement {
  static properties = { site: { attribute: false }, _backups: { state: true } };
  static styles = [panelStyles];

  declare site: Site;
  declare _backups?: { name: string; date: string }[];

  async connectedCallback() {
    super.connectedCallback();
    const result = await api<{ name: string; date: string }[]>(`sites/${this.site.id}/backups`);
    this._backups = result.ok ? result.body : [];
  }

  render() {
    return html`<ul>${this._backups?.map((b) => html`<li>${b.name} (${b.date})</li>`)}</ul>`;
  }
}

customElements.define('acme-backups-panel', BackupsPanel);
```

- The element gets `site` (the site from `sites.json`), plus `state` (its shared status and deploy state), `allSites` and `fresh` (true after the Refresh button).
- `api()` calls the portal's API with the headers it needs. `notify()` and `confirmAction()` show toasts and confirmation dialogs.
- UUI elements (`uui-button`, `uui-box` and the rest) are already registered: use the tags.

The portal serves the SDK at `/sdk/portal.js`. Build your view as one ES module, with `@usync/portal` left external and mapped to that URL. With Vite:

```ts
import { defineConfig } from 'vite';

export default defineConfig({
  build: {
    lib: { entry: 'client/backups-panel.ts', formats: ['es'], fileName: () => 'backups-panel.js' },
    outDir: 'wwwroot',
    emptyOutDir: false, // wwwroot also holds the manifest
    rollupOptions: {
      external: ['@usync/portal'],
      output: { paths: { '@usync/portal': '/sdk/portal.js' } },
    },
  },
});
```

The built-in components (`src/uSync.Portal.Iis` is a small one) show the whole setup, including running the Vite build from the `.csproj`.

## Site types

A component can add a site type, for a CMS or app the portal doesn't know:

```csharp
services.AddSiteType(new SiteType
{
    Type = "wordpress",
    DisplayName = "WordPress",
    PathPrefixes = ["/wp-json/"],
    Credentials = new SiteCredentials { Type = SiteCredentials.Basic },
    Endpoints = new Dictionary<string, string> { ["status"] = "/wp-json/" },
    Links = site => [new SiteLink { Label = "Admin", Url = $"{site.Url.TrimEnd('/')}/wp-admin" }],
});
```

| Property | What it is |
| --- | --- |
| `Type` | What sites put in `"type"`. |
| `PathPrefixes` | Paths the portal may call on these sites, besides their `endpoints`. |
| `Credentials` | How to sign in when a site gives no `credentials`. |
| `Endpoints` | The type's own named endpoints (`status`, `version`, `deploymentInfo`). |
| `Links` | Links for the site's header. |

Then, as needed:

- **Status.** Implement `ISiteStatusProvider` (its `Type` matches the site type) and register it with `services.AddSingleton<ISiteStatusProvider, MyStatusProvider>()`. Without one, the portal uses the site's `status` endpoint or its URL.
- **Facts in the Info view.** Implement `ISiteStatusContributor` and register it the same way. It's asked about every site, so check the site's type or features first.
- **Views.** Add `"siteType": "wordpress"` to a view's `conditions`.

## Signing in to sites

A new `credentials.type` is an `ISiteAuthenticator`, registered with `services.AddSiteAuthenticator<T>()`. Its `AuthorizeAsync` adds the sign-in to each request the portal sends the site, using the secret under the site's `secretRef`. Any settings it needs go in the site's `credentials.options`; never a secret.

Send tokens and secrets only to the site's own address. `SiteAuthContext.SiteUrl(path)` builds a URL on it.

## Deploy providers

A deploy provider is an `IDeployProvider`, registered with `services.AddSingleton<IDeployProvider, MyProvider>()` from a component that references `uSync.Portal.Deploy`. Its `Type` matches `deploy.type` in `sites.json`. It answers questions about branches and runs (the head of a branch, a comparison, recent runs) and starts deploys and fast-forwards. The Deploy view, promotes and auditing come from the deploy component.

A provider takes everything from the site's `DeployConfig`, never from the browser, and `FastForwardAsync` must never merge or force.
