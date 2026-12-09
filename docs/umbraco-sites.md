# Setting up an Umbraco site

What an Umbraco v17+ site needs before the portal can work with it: an API User for the portal to sign in as, and, for the Deploy view, the agent package.

## The API User

The portal calls the site's Management API with the client credentials flow, as an [API User](https://docs.umbraco.com/umbraco-cms/fundamentals/data/users/api-users). It can only do what that user's groups allow, so give it a group of its own.

1. In **Users**, create a user group, such as "Portal". Give it only the sections the portal's features need. The Settings section covers indexes, caches, health checks, logs and uSync.
2. Create an API User and add it to the group.
3. On the API User, add a client credential. The client id must start `umbraco-back-office-`, for example `umbraco-back-office-portal`. Copy the secret: Umbraco shows it once.
4. In the portal, put the client id in the site's `clientId` and the secret under its `secretRef` (see [Sites](sites.md)).

The portal gets its token from the site's own token endpoint (`/umbraco/management/api/v1/security/back-office/token`), and only ever calls paths under `/umbraco/` on an Umbraco site.

## uSync and Publisher

- The `usync` feature runs uSync reports, imports and exports. The site needs uSync installed. Zip download and upload aren't in the portal: uSync keeps them for backoffice admins.
- The `publisher` feature pushes and pulls between sites with uSync.Complete Publisher. Each pair of sites needs matching Publisher `AppId` and `AppKey` settings, as they would to push from the backoffice.

## The site agent

The Deploy view compares the commit a site runs with the head of its branch. An Umbraco site tells the portal its commit through the `uSync.Portal.Umbraco.Agent` package. Install it in the site:

```powershell
dotnet add package uSync.Portal.Umbraco.Agent --prerelease
```

`--prerelease` is needed until there's a stable release. Use the same version as your portal.

It adds one Management API endpoint, `GET /umbraco/management/api/v1/deployment/info`, behind the backoffice's own sign-in, so the portal calls it as its API User. There is no code to write, and no pipeline step:

- **GitHub Actions and Azure Pipelines.** The package's build file stamps the commit, branch, run URL and actor into the site's assembly when the site is built.
- **Other CI.** Pass the values yourself:

  ```powershell
  dotnet publish -p:USyncPortalCommit=<sha> -p:USyncPortalBranch=<branch> -p:USyncPortalRunUrl=<url>
  ```

- **A local build** reports the commit the .NET SDK stamps in (from your git checkout), marked as a local build.
- **Build once, deploy to many servers.** The deploy step can write a `deploy-info.json` next to the app, with `commit`, `branch`, `runUrl` and `deployedAt`. It wins over the build stamp.

To turn it off:

| Setting | Where | Effect |
| --- | --- | --- |
| `uSyncPortal:Agent:DeploymentInfo` = `false` | the site's `appsettings.json` | The endpoint answers 404. |
| `<USyncPortalStampBuild>false</USyncPortalStampBuild>` | the site's `.csproj` | Nothing is stamped at build time. |

The endpoint returns only what was stamped or written in `deploy-info.json` (commit, branch, run URL and so on), not the site's settings or content.

Sites that aren't Umbraco can use `uSync.Portal.Agent`, the part that stamps and reads the build, and serve it from an endpoint of their own: see [Site types](sites.md#site-types).

## Checklist

- [ ] The site is on HTTPS, or on the portal's own machine.
- [ ] An API User in a group with only the sections the portal needs.
- [ ] A client credential whose id starts `umbraco-back-office-`, and its secret in the portal.
- [ ] uSync installed, for the `usync` feature.
- [ ] Matching Publisher `AppId`/`AppKey`, for the `publisher` feature.
- [ ] `uSync.Portal.Umbraco.Agent` installed, for the `deploy` feature.
