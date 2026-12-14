# Security model

The portal holds API secrets for every site it lists, and can change those sites. This page explains what it does to keep that safe, and what's left to you. To report a problem, see [SECURITY.md](https://github.com/Jumoo/uSync.Portal/blob/main/SECURITY.md).

## Secrets stay on the server

- Site secrets, sign-in client secrets and deploy tokens are read from configuration (user secrets, environment variables, Key Vault). `sites.json` only names them, with `secretRef`.
- The browser never sees a secret. It calls the portal's own API, and the portal calls the site.
- A site's secret only goes to that site's own address. A `clientCredentials` token endpoint is always a path on the site itself.
- When the portal requires HTTPS, it won't send a secret to a plain-HTTP site that isn't on the same machine.
- The Azure DevOps token only goes to `dev.azure.com`, `*.visualstudio.com`, and hosts you list in `Deploy:AzureDevOps:AllowedHosts`.
- Secrets aren't written to the log, the Activity history or alerts. The alert webhook's url isn't logged either, since for Slack and Teams the url is the secret.
- The portal won't start if `Portal:ConfigPath`, `Portal:KeysPath` or `Portal:DataPath` is inside `wwwroot`, which is served to anyone.

## The browser can't choose what the portal calls

- The portal only calls fixed endpoints on a site, and only paths its site type allows: `/umbraco/` on Umbraco sites, the configured `endpoints` on others.
- It never follows a redirect from a site.
- A site's feature must be listed in `sites.json` before its endpoints answer.
- A deploy's repo, branch, workflow and inputs, and a site's IIS names, come from `sites.json`, never from the request.
- A promote only fast-forwards, to the commit the person was shown.

## Who gets in

- Sign-in goes through a provider you set up. Outside Development the portal won't start without one.
- An access rule must match before anyone can use the portal. Rules a stranger could meet, such as `Anyone` on GitHub, stop the portal starting.
- Each request is checked against the rules as they are now, so removing a rule ends access straight away.
- Without the admin role from a rule, every API call but `/api/me` is refused. Before sign-in the portal only answers with its sign-in providers (`/api/me`), its brand (`/api/brand`) and the front end's own files, which hold no site names, urls or settings.
- Sessions end after 8 hours idle and 12 hours in total by default. The page re-checks site status every minute by itself; those requests carry `X-Portal-Background` and don't count as activity, so a tab left open still signs out when idle. Changing `Auth:SessionVersion` signs everyone out.

See [Sign-in](sign-in.md).

## The browser side

- The session cookie is HttpOnly, `SameSite=Strict`, and HTTPS-only outside Development.
- Requests that change anything must carry a header a cross-site form can't send.
- A strict Content-Security-Policy: only the portal's own scripts, styles and images. The portal can't be framed.
- HSTS, `nosniff` and `no-referrer` headers.

## Audit

Sign-ins, sign-outs, ended sessions, access rule reloads, and every action that changes a site (rebuilds, imports, Publisher runs, deploys, promotes, IIS actions) are written to the log as `AUDIT` lines with who did it. Keep them. The actions on sites also go in the Activity history (`activity.jsonl` in `Portal:DataPath`), which only admins can read.

## What's up to you

- **Give each site's API User only what it needs.** The portal can do whatever the API User can. Put it in a user group with only the sections the portal's features use.
- **Keep secrets out of `appsettings.json` and source control.**
- **Use rules that can't be met by someone else.** A GitHub `Org` or `Subject`, an Entra ID `Tenant`, a verified `Email`. Fix the warnings the portal logs at start-up.
- **Scope deploy credentials.** Prefer a GitHub App installed only on the site repos to a personal token.
- **Host it over HTTPS,** and keep data protection keys somewhere shared and protected (see [Hosting](hosting.md#data-protection-keys)).
- **Everyone let in can do everything.** There are no roles yet, so only let in people who should be able to change every listed site.
