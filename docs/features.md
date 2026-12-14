# Features

Each site gets a set of views, shown as tabs on its page. Info is always there; the rest are turned on with the site's `features` in `sites.json`:

```json
"features": ["indexes", "cache", "health", "logs", "usync", "publisher", "deploy", "iis"]
```

| Feature | View | Site types | Needs |
| --- | --- | --- | --- |
| (always) | [Info](#info) | all | |
| `logs` | [Logs](#logs) | umbraco | |
| `health` | [Checks](#checks) | umbraco | |
| `indexes` | [Indexes](#indexes) | umbraco | |
| `cache` | [Cache](#cache) | umbraco | |
| `usync` | [uSync](#usync) | umbraco | uSync in the site |
| `publisher` | [Publisher](#publisher) | umbraco | uSync.Complete in the site |
| `deploy` | [Deploy](#deploy) | all | A `deploy` block, provider credentials, and the site agent |
| `iis` | [IIS](#iis) | all | An `iis` block; the portal on the same Windows server |

The landing page shows every site as a card, or, with the **Table** switch, as one row each: status, version, response time, deploy state and certificate side by side, sortable by any of them. Umbraco sites add the last 24 hours' errors and warnings and their packages with versions, so you can see which sites still need an upgrade. The choice is remembered in the browser. While the page is open and visible, it re-checks every site's status each minute (and deploy state every five), so a site going down or coming back shows without a refresh.

A view only shows for the site types it supports, so listing `usync` on an `http` site does nothing. Component packages can add more features: see [Writing components](extending.md).

Everything that changes a site (a rebuild, an import, a deploy, an IIS action) is written to the portal's log as an `AUDIT` line, with who did it, and shows on the [Activity](#activity) page.

## Activity

**Activity** in the header lists what people have done to every site from the portal, newest first: who, when, which site and what. Each site has an Activity tab with its own history.

The history is kept in `activity.jsonl` in the portal's data folder (`Portal:DataPath`, or `App_Data` in the app's folder; `/data` in the container image), so it survives restarts and upgrades without a database. The file starts again at 5 MB, keeping the previous one as `activity.1.jsonl`, and the pages show the newest 1,000 entries. If the portal can't write the folder, it logs a warning and keeps the history in memory until it restarts.

## Info

The site's status, response time and version, a thumbnail of its home page, and facts other features add (such as how uSync's import at startup went).

For an `https` site, the facts include its **certificate**: when it expires, amber from 30 days before and red from 7 days before or once it has. It's also amber when the portal's server doesn't trust the certificate or it doesn't match the host. The portal reads the certificate itself, with a TLS handshake from its own server, at most once an hour per host. The [IIS](#iis) view marks binding certificates the same way. Umbraco sites also get an Umbraco box with the server's details.

The thumbnail is a screenshot taken by a headless browser on the portal's server. Where that can't run, the view shows "No preview": see [Hosting](hosting.md#thumbnails).

## Logs

Umbraco's log viewer: log entries by level, with search, and the saved searches from the site.

## Checks

Umbraco's health checks, by group. Run a group's checks and see each result.

## Indexes

The site's Examine indexes, with their document counts and health. Rebuild any one of them.

## Cache

Rebuild the published content cache from the database, and follow the rebuild.

## uSync

Run uSync reports, imports and exports on one of the site's handler groups, and follow them as they run. It works with uSync's normal mode and its background processing mode.

Zip download and upload aren't here: uSync keeps them for backoffice admins.

## Publisher

uSync.Complete Publisher between sites in the portal:

- See the site's Publisher servers.
- Add another portal site as a Publisher server.
- Push or pull content, media or settings, and follow the run.

The sites need matching Publisher `AppId` and `AppKey` settings, as they would to push from the backoffice.

## Deploy

What the site runs, whether it's in step with its branch, and its recent deploy runs. Start a deploy, or promote one branch to another. See [Deploys](deploys.md).

## IIS

For sites hosted in IIS on the same Windows server as the portal:

- See the site's state, physical path, app pool and bindings.
- Start or stop the site (and its app pool, unless other sites share it), or recycle the app pool.
- Add, change and remove bindings, picking a certificate from the server's store for HTTPS.

```json
"features": ["iis"],
"iis": { "site": "Acme", "appPool": "Acme" }
```

| Setting | What it is |
| --- | --- |
| `iis.site` | The site's name in IIS Manager. |
| `iis.appPool` | The app pool. Defaults to the pool of the site's root application. |

The IIS names come from `sites.json`, never from the browser. The portal must run on Windows, as an administrator or an identity given rights to manage IIS.
