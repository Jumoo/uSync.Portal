# Security audit, December 2026

**Question:** can anyone who isn't signed in, or who is signed in but not admitted by the access rules, get information out of the portal?

**Answer:** no, not through the portal's API. Every endpoint that returns site data, settings or history needs `PortalAuth.AdminPolicy`, which only an access rule grants. The anonymous endpoints return the sign-in providers, the brand and the front end's own static files, and none of them contain site names, URLs or settings. The audit found two ways a secret could leak *beside* the API, both fixed in this branch:

| # | Severity | Finding | Status |
|---|---|---|---|
| 1 | Medium | The alert webhook URL (for Slack and Teams, the URL is the secret) was written to the log on every alert | Fixed |
| 2 | Low | `Portal:ConfigPath`, `Portal:KeysPath` or `Portal:DataPath` inside `wwwroot` would have served `sites.json`, `appsettings.json` or the sign-in keys to anyone | Fixed (start-up error) |
| 3 | Low | The alert webhook followed redirects | Fixed |
| 4–9 | Info | Notes, no change needed | — |

Audited from `main` at `fa206f8`, by reading the code and probing a local portal (Development, DevLogin on) with no cookie.

## How it was checked

- Every `Map*` call under `src/` (listed below), and the order of the middleware in `UseUSyncPortal`.
- A local portal on port 5091, probed with `curl` and no cookie: all of `/api/*`, the static files, `sites.json`, `appsettings*.json`, `App_Data/activity.jsonl`, the sign-in callbacks, and `/auth/login` with hostile `returnUrl`s.
- The error paths in `SiteClient`, `SiteActions.Forward`, `PortalResults`, the deploy providers and the alert channels, for what reaches a response, a log line, `activity.jsonl` or an alert.

## Endpoints

`/api/sites` is a route group with `.RequireAuthorization(PortalAuth.AdminPolicy)` (`src/uSync.Portal.Core/Hosting/PortalHostExtensions.cs:135`). Components only get that group (`PortalEndpoints.Sites`); no component maps on the app itself. So every component endpoint inherits the admin policy.

| Endpoint | Auth | Notes |
|---|---|---|
| `GET /api/sites`, `GET /api/sites/{id}/status`, `/thumbnail` | admin | core |
| `GET /api/sites/{id}/details`, `indexes`, `cache/status`, `health`, `health/{group}`, `logs`, `logs/levels`, `logs/searches` | admin | Umbraco |
| `POST /api/sites/{id}/indexes/{name}/rebuild`, `cache/rebuild`, `health/{group}/check` | admin + X-Dashboard | Umbraco, audited |
| `GET /api/sites/{id}/usync/sets`, `actions`, `running`, `status`; `POST perform` | admin (+ X-Dashboard on POST) | uSync |
| `GET /api/sites/{id}/publisher/servers`, `status`; `POST link`, `sync` | admin (+ X-Dashboard on POST) | Publisher |
| `GET /api/sites/{id}/deploy/state`, `runs`; `POST deploy`, `promote`, `runs/{runId}/cancel` | admin (+ X-Dashboard on POST) | Deploy, GitHub and Azure DevOps |
| `GET /api/sites/{id}/iis`, `certificates`; `POST {action}`, `bindings`, `bindings/remove` | admin (+ X-Dashboard on POST) | IIS |
| `GET /api/activity` | admin | `ActivityEndpoints.cs:11` |
| `GET /api/extensions` | admin | `PortalHostExtensions.cs:148` |
| `GET /api/portal` | admin | machine name, content root, versions (`PortalInfo.cs:49`) |
| `GET /api/me` | **anonymous** | signed-in flag, own name, provider, isAdmin, and the list of sign-in providers (id and display name). Needed by the sign-in page. |
| `GET /api/brand`, `/api/brand/icon` | **anonymous** | the header name and icon from `Portal:Brand`. Needed before sign-in. The icon must be an image type under `wwwroot`. |
| `GET /auth/login` | **anonymous** | starts sign-in; see below |
| `POST /auth/logout` | anonymous + X-Dashboard | |
| `/api/{**rest}` | anonymous | 404 |
| everything else | anonymous | `index.html` |

Unauthenticated probe results: every admin endpoint answered **401 with an empty body**. A signed-in user no rule admits gets 403 (the cookie handler's `OnRedirectToAccessDenied`) and can read only their own `/api/me`.

Every POST, PUT, PATCH and DELETE under `/api` and `/auth` without `X-Dashboard: 1` is refused with 400 before routing (`PortalHostExtensions.cs:210`), including the anonymous `/auth/logout`.

## Findings

### 1. Medium: the alert webhook URL was logged (fixed)

- **Where:** `src/uSync.Portal.Core/Hosting/PortalHostExtensions.cs:79` (before), the `alerts` named `HttpClient`.
- **What leaked:** `IHttpClientFactory` logs `Start processing HTTP request POST {url}` and `Sending HTTP request POST {url}` at Information for every named client. .NET redacts the query string, but not the path. A Slack (`https://hooks.slack.com/services/T…/B…/<secret>`) or Teams incoming-webhook URL carries its secret in the path, so it went to the log on every alert. The default `Logging:LogLevel:Default` is `Information` in `server/appsettings.json` and the template.
- **To whom:** anyone who can read the portal's logs: App Service log stream, Application Insights, container logs, a log shipper. With the URL they can post messages into the channel as the portal.
- **Fix:** `WebhookAlertChannel.AddClient` (`src/uSync.Portal.Core/Alerts/AlertChannels.cs`) registers the client with `.RemoveAllLoggers()`. Failures are still logged by `AlertMonitor` with the site and channel name, and the exception messages it logs (`HttpRequestException`, status-code failures) carry the host at most, not the path. Test: `AlertTests.The_webhook_url_is_never_logged` (fails without the fix).

### 2. Low: a config, keys or data folder in `wwwroot` would be public (fixed)

- **Where:** `src/uSync.Portal.Core/Hosting/PortalStorage.cs`, `PortalHostExtensions.AddUSyncPortal`.
- **What could leak:** `UseStaticFiles` serves `wwwroot` without sign-in. Nothing stopped `Portal:ConfigPath` (holds `sites.json` and an optional `appsettings.json`, which may hold secrets), `Portal:KeysPath` (the data protection keys: whoever has them can forge an admin session cookie) or `Portal:DataPath` from pointing inside it. `.json` and `.xml` are known content types, so they would have been served. (`activity.jsonl` would not: `.jsonl` is not a known type and unknown types aren't served.) It takes a misconfiguration, so this is Low.
- **To whom:** anyone who can reach the portal.
- **Fix:** `PortalStorage.CheckNotServed` refuses to start when any of the three resolves to the web root or below it, naming the setting. Tests: `PortalStorageTests.A_folder_inside_the_web_root_stops_the_portal_starting`, `Folders_outside_the_web_root_are_fine`.

### 3. Low: the alert webhook followed redirects (fixed)

- **Where:** same `alerts` client.
- **What could leak:** the alert body (site name, url, condition) and its HMAC signature, sent on to wherever a 307/308 from the webhook host pointed. The signature is not the secret, so this is Low.
- **Fix:** the client's handler has `AllowAutoRedirect = false`, as the `sites` and Azure DevOps clients already do. A redirect is now a failed send, logged by `AlertMonitor`.

### 4. Info: anonymous endpoints reveal the sign-in providers and that it's a uSync.Portal

- `/api/me` lists every sign-in provider's id and display name; `/api/brand` the brand name; `/sdk/portal.js`, `/assets/*` and `/_content/uSync.Portal.*/portal-manifest.json` show the portal and which components are installed. No site names, URLs, settings or versions. This is what the sign-in page needs; no change.
- The component manifests and built JS were checked: they hold extension aliases, labels and element names only.

### 5. Info: the sign-in flow holds up

- **Access rules:** only `AddRoles` grants the admin role, after stripping any role claims the provider sent (`PortalAuth.cs:243`). Admins are rechecked against the live rules on every request (`PortalSessions.Problem`), so removing a rule ends access at once. Rules a stranger could meet (GitHub `Anyone`, multi-tenant Entra without `Tenant`, unverified `User`) stop the portal starting (`AuthSettings.cs:241-281`).
- **DevLogin:** registered only when the environment is Development, `Auth:DevLogin` is true and no provider is set up (`PortalAuth.cs:93`). It also needs a loopback request with no `X-Forwarded-For`, `X-Original-For` or `Forwarded` header and not `Sec-Fetch-Site: cross-site` (`PortalAuth.cs:286`). A dev session cookie stops working once DevLogin is off (`PortalSessions.cs:115`).
- **Cookie:** `uds.auth`, HttpOnly, `SameSite=Strict`, `Secure` whenever HTTPS is required (the default outside Development).
- **Return URLs:** `IsLocalUrl` rejects `//host`, `/\host`, absolute URLs and any whitespace or control character; the redirect is `Results.LocalRedirect` or the auth handler's `RedirectUri`. Probed `returnUrl=//evil.example` and `/%5Cevil.example`: both went to `/`.
- **CORS:** none configured, so no cross-origin reads. **CSP:** `default-src 'self'`, `script-src 'self'`, `frame-ancestors 'none'`, plus `X-Frame-Options: DENY`, `nosniff`, `no-referrer`, COOP `same-origin`, and HSTS outside Development when HTTPS is required.

### 6. Info: error responses don't pass on upstream detail

- A site's failed answer is cut to `{ title, detail, status }`, each clipped to 300 characters (`PortalResults.Problem`), and a site's 401/403 becomes 502. `PortalResults.Part` uses the same. A successful site answer is passed through as is, to admins only.
- `SiteClient` returns `Site unreachable: {ex.Message}` (host and port at most) and fixed messages for refused credentials; the secret and token are never in a message. The client credentials token request logs the site id and status only.
- GitHub and Azure DevOps errors return the provider's `message` field or a fixed hint; tokens are sent only as headers and never logged.
- There is no exception handler, so outside Development an unhandled exception is an empty 500. In Development, ASP.NET Core's developer exception page shows stack traces to anyone who can reach the dev server; that's expected for Development.

### 7. Info: secrets stay out of responses, logs, the activity history and alerts

- `/api/sites` returns id, name, group, url, type, features, links and the deploy repo/workflow/ref/promoteFrom; not `secretRef`, credentials, endpoints or deploy inputs.
- Activity entries (`activity.jsonl`) and `AUDIT` lines hold the user, provider, site id and an action string built from sites.json names (repo, workflow, ref, IIS site and binding, index or health group name). Deploy `inputs` are not included.
- Alert payloads carry the site id, name and url, the condition title and detail (status label, probe error, certificate expiry, deploy run title and URL, error count), and the portal link. No secrets. The webhook secret is used only for the HMAC; the SMTP password only for `NetworkCredential`.
- The `Not calling {site}` warning logs `secretRef` (the setting's *name*, not its value).

### 8. Info: outbound requests can't be pointed elsewhere by a request

- `SiteClient` only calls the site's own `Url` from sites.json, on paths the site type allows (`SiteTypes.IsAllowedPath`): `IsLocalPath` rejects `//`, `\`, `://`, `.`/`..` segments and `%2e`. Path parameters from the browser (index name, health group) are `Uri.EscapeDataString`ed, and a `..` from one fails the path check. The `sites` client follows no redirects, and a `Location` from a site is only used when it maps back to an allowed path on the same site (`PortalResults.ToSitePath`).
- `CertificateStatus` opens TLS only to the host and port of the site's own URL from sites.json, with a 5 second timeout; nothing in the request chooses the host.
- The webhook URL and SMTP host come only from configuration.
- The GitHub deploy client follows redirects, but only ever calls `api.github.com`, and .NET drops the `Authorization` header on a redirect. No change.

### 9. Info: `docs/security-model.md`

It matched the code. It didn't mention what's reachable without sign-in, the Activity history, or the alert secrets; those are added in this branch.

## Not covered

- The front end's own handling of data once an admin has it (XSS in rendered site content): Lit escapes text bindings, and the CSP blocks inline script, but the components weren't reviewed one by one.
- The `uSync.Portal.Agent` and `uSync.Portal.Umbraco.Agent` packages that run inside the sites.
- Dependency vulnerabilities (`dotnet list package --vulnerable`, `npm audit`).
