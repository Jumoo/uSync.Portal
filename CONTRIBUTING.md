# Contributing

Thanks for helping with uSync.Portal. Bug reports, ideas and pull requests are all welcome.

- **Bugs and ideas.** Open an issue. Say which portal version you run, how it's hosted, and the Umbraco version of the sites involved.
- **Security problems.** Don't open an issue. See [SECURITY.md](SECURITY.md).
- **Pull requests.** For anything bigger than a small fix, open an issue first so we can agree the approach. Branch from `main` (`feature/...`, `fix/...`), keep a pull request to one change, and add or update tests and docs with it.

## What's in the repo

| Path | What it is |
| --- | --- |
| `app/` | The front end (TypeScript, Lit, UUI). Vite builds it into `src/uSync.Portal.Client/wwwroot` |
| `src/uSync.Portal.Core` | The host: sites, sign-in, security, the component model |
| `src/uSync.Portal.Client` | The built front end as static web assets, served at `/` |
| `src/uSync.Portal.*` | The built-in components (Umbraco, uSync, Publisher, Deploy, IIS) |
| `src/uSync.Portal` | The meta-package a portal site references, with the settings schemas |
| `src/uSync.Portal.Agent` | Installed in a managed site, not the portal: build stamping and reading what the site runs |
| `src/uSync.Portal.Umbraco.Agent` | The agent for Umbraco sites: the Management API endpoint |
| `templates/` | `uSync.Portal.Templates`, the `dotnet new usync-portal` template |
| `server/` | A dev host that uses the portal from source |
| `tests/` | Unit tests |
| `docs/` | These docs |

## Building

You need the .NET 10 SDK and Node.js. Building `uSync.Portal.Client` and the components with a front end runs their Vite builds, so `dotnet build`, `run`, `publish` and `pack` need no separate npm step.

```powershell
npm install
```

```powershell
dotnet build uSync.Portal.slnx
```

```powershell
dotnet test uSync.Portal.slnx
```

`npm run typecheck` checks the front end's types.

## Running the dev host

`server/` is a portal site that references the projects directly. Its `sites.json` is an example. For your own test sites, copy it to `server/sites.local.json`, which git ignores and the dev host reads in place of `sites.json`, and set each site's secret:

```powershell
Copy-Item server/sites.json server/sites.local.json
```

```powershell
dotnet user-secrets set "SiteSecrets:<id>" "<secret>" --project server
```

If your test sites keep their client secret in a `.env` file (`UMBRACO_CLIENT_SECRET=...`), list each site's file in `server/local-secrets.json` (also git-ignored), as `{ "<id>": "C:/path/to/site/.env" }`, and `npm run secrets` copies them all into user secrets.

To run it as one app on http://localhost:5080:

```powershell
npm start
```

For front-end work, run the server and Vite in two terminals, then open http://localhost:5173. Vite proxies the API to port 5080 and reloads the page when you change a file.

```powershell
npm run server
```

```powershell
npm run app
```

## Settings

A new setting goes in the schemas in `src/uSync.Portal/schema` too, with a description. The shipped settings files have no comments, so the schema is where people read about a setting. Add it to [docs/settings.md](docs/settings.md) or [docs/sites.md](docs/sites.md) as well.

## Nightly builds

The Prerelease workflow builds `main` and pushes every package to the Jumoo nightly feed. Nightlies are versioned `{VersionPrefix}-prerelease.{run}`, where `VersionPrefix` comes from `Version.props`. After each release, bump `Version.props` past the version just released, so nightlies sort above it.

To try one, add the feed:

```powershell
dotnet nuget add source https://nightly.jumoo.uk/index.json -n "Jumoo Nightly"
```

Then install the template at a nightly version:

```powershell
dotnet new install uSync.Portal.Templates::0.1.1-prerelease.<run>
```

While the feed is configured, NuGet picks the highest version across all your sources, so an unpinned install or `dotnet add package --prerelease` may pick a nightly over the latest release. Remove the source when you're done:

```powershell
dotnet nuget remove source "Jumoo Nightly"
```

## Packing locally

`npm run pack:local` packs every package, the template included, into `artifacts/nupkg` with a version like `0.1.0-local.<timestamp>`. Nothing is published.

```powershell
npm run pack:local
```

Install the template from that folder:

```powershell
dotnet new install .\artifacts\nupkg\uSync.Portal.Templates.<version>.nupkg
```

Then create a test portal in a folder with a `NuGet.Config` that points at the folder. If your NuGet setup uses package source mapping, map `uSync.Portal*` to it as well:

```xml
<configuration>
  <packageSources>
    <add key="portal-local" value="<repo>\artifacts\nupkg" />
  </packageSources>
  <packageSourceMapping>
    <packageSource key="portal-local">
      <package pattern="uSync.Portal" />
      <package pattern="uSync.Portal.*" />
    </packageSource>
  </packageSourceMapping>
</configuration>
```

## Docs

The docs in `docs/` are Markdown pages built into a site with [VitePress](https://vitepress.dev/), and published to GitHub Pages by `.github/workflows/docs.yml` when they change on `main`. Preview them with live reload:

```powershell
npm run docs:dev
```

- One topic per page. A new page goes in the sidebar in `docs/.vitepress/config.mts`.
- Use concrete examples (a `sites.json` block, a command) over description, and link to Umbraco's or Microsoft's docs rather than repeating them.
- Link to other pages by their file (`sites.md#credentials`). Link to files outside `docs/`, such as this one, by their GitHub URL. `npm run docs:build` fails on a dead link.
- The look follows the Jumoo brand guidelines (`Jumoo/brand`, `guidelines/design.md`), in `docs/.vitepress/theme/brand.css`. The fonts and the uSync badge in `docs/public` are copied from that repo.
