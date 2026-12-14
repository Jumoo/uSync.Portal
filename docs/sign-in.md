# Sign-in

Who can sign in to the portal, and who is let in once they have. The portal can change every site it lists, so set this up before you host it anywhere but your own machine.

## How it works

- **Providers** sign people in: Entra ID, Google, GitHub, or any OpenID Connect provider. You can have several.
- **Access rules** decide who is let in. Anyone a provider knows can sign in, but only people an access rule matches can use the portal. Everyone else sees "No access".

Everyone who is let in can do everything. There are no roles yet.

The examples on this page are `appsettings.json`. Every setting also works as an environment variable, which is usually easier on a server or in a container: see [As environment variables](#as-environment-variables).

## In Development

With no provider set up, Development offers a "Local developer" sign-in, for requests made directly from this machine. It's never offered in any other environment, and outside Development the portal won't start without a provider.

## Providers

Add providers under `Auth:Providers`, each under a key of your choosing. The key is the name access rules use, and the provider's callback URL is `https://<host>/signin-<key>`.

```json
"Auth": {
  "Providers": {
    "microsoft": {
      "Type": "oidc",
      "DisplayName": "Microsoft",
      "Authority": "https://login.microsoftonline.com/<tenant id>/v2.0",
      "ClientId": "..."
    },
    "google": {
      "Type": "oidc",
      "DisplayName": "Google",
      "Authority": "https://accounts.google.com",
      "ClientId": "..."
    },
    "github": { "Type": "github", "ClientId": "..." }
  }
}
```

Put each client secret in user secrets, an environment variable or Key Vault, never in `appsettings.json`:

```powershell
./Set-Secret.ps1 Auth:Providers:github:ClientSecret
```

On a server or in a container: the environment variable `Auth__Providers__github__ClientSecret` (see [As environment variables](#as-environment-variables)).

| Setting | What it is |
| --- | --- |
| `Type` | `oidc` (the default): any OpenID Connect provider. `github`: a GitHub OAuth app. |
| `DisplayName` | The sign-in button's label. Defaults to GitHub for `github`, otherwise the key. |
| `Authority` | `oidc`: the issuer, over HTTPS. It must serve `/.well-known/openid-configuration`. |
| `ClientId` | The app registration's client id. Leave it empty to switch the provider off. |
| `ClientSecret` | The app's secret. Required for `github`. |
| `Scopes` | Extra scopes, on top of `openid profile email` (`oidc`) or `read:user` (`github`). |
| `TrustEmail` | `oidc`: treat the `email` claim as verified without `email_verified`. Only for a provider whose admins set addresses, such as a single-tenant Entra ID. |
| `TrustUsername` | `oidc`: let `User` rules match `preferred_username`. Only for a provider whose admins hand out usernames. |
| `CallbackPath` | Defaults to `/signin-<key>`. |

A new provider needs a restart.

### Entra ID

Register an app in your tenant with the redirect URI `https://<host>/signin-microsoft` (for the key `microsoft`), and use your tenant id in the `Authority`. Don't use `common`, `organizations` or `consumers`: they sign in any Microsoft account, so every rule would then need a `Tenant` or `Subject`.

Match people by `Tenant`, `Subject`, `Role`, or `User` with a `Tenant`. Entra ID doesn't send `email_verified`, so `Email` and `EmailDomain` rules only match with `TrustEmail: true` on the provider.

A `Tenant` rule lets in everyone in your tenant. To let in only some of them, pick one of these. Both are set up in Entra ID, so who's in is managed there:

- **Assignment required.** In the app's Enterprise Application, set *Assignment required* to Yes and add the people who should get in under *Users and groups*. Entra ID then won't sign anyone else in to the portal, and your `Tenant` rule stays as it is.
- **App roles.** Add an app role, say `Portal.Admin`, to the app registration under *App roles*, assign it under the Enterprise Application's *Users and groups*, and add a `Role` rule:

  ```json
  { "Provider": "microsoft", "Tenant": "<tenant id>", "Role": "Portal.Admin" }
  ```

Either works on any Entra ID plan when you assign people one by one. Assigning a group, so that adding someone to the group lets them in, needs Microsoft Entra ID P1 or P2.

Entra ID gives each app registration its own `sub` for the same person, so a `Subject` rule only works with the app it was copied from. If your portal on your machine and your hosted portal have separate app registrations, which they should, give each its own `Subject` rules, or use `Tenant` and `Role`, which are the same everywhere.

A change to someone's assignment counts from their next sign-in. To take access away straight away, take them out of the rule as well, or change `Auth:SessionVersion`.

### Google

Create an OAuth client ID (web application) with the redirect URI `https://<host>/signin-google`, and match people by `Email` or `EmailDomain`.

### GitHub

Create an OAuth app with the callback URL `https://<host>/signin-github`, and match people by `Org`, `Team` or `Subject`. An `Org` rule lets in every member of the organisation; a `Team` rule, such as `"Team": "acme/portal-admins"`, only the members of one team, so who's in is managed in GitHub.

If the organisation restricts OAuth app access, approve the app in the organisation's settings, or its members and teams aren't visible to the portal and `Org` and `Team` rules won't match.

## Access rules

`Auth:Access` lists who is let in. Each rule names one provider, and every condition in the rule must match. Any rule matching lets the person in.

```json
"Auth": {
  "Access": [
    { "Provider": "microsoft", "Tenant": "<tenant id>" },
    { "Provider": "google", "EmailDomain": "acme.example" },
    { "Provider": "microsoft", "Tenant": "<tenant id>", "Role": "Portal.Admin" },
    { "Provider": "github", "Org": "acme" },
    { "Provider": "github", "Team": "acme/portal-admins" },
    { "Provider": "github", "Subject": "1234567" }
  ]
}
```

| Condition | Providers | Matches |
| --- | --- | --- |
| `Anyone` | `oidc` | Everyone the provider signs in. Only for a provider that's already private, such as a single-tenant Entra ID. |
| `Subject` | all | The provider's fixed id for the person: GitHub's numeric user id, OIDC's `sub`. The sign-in log line shows it. |
| `User` | all | GitHub: the login. OIDC: `preferred_username`, which needs `TrustUsername` or a `Tenant` in the same rule. |
| `Email` | `oidc` | A verified email address. |
| `EmailDomain` | `oidc` | The domain of a verified email address, exactly (no subdomains). |
| `Tenant` | `oidc` | The `tid` claim: an Entra ID tenant id. |
| `Role` | `oidc` | A value in the token's `roles` claim, such as an Entra ID app role. |
| `Org` | `github` | An active member of a GitHub organisation. Adds the `read:org` scope. |
| `Team` | `github` | A member of a GitHub team, as `org/team-slug`. Adds the `read:org` scope. |

Rules apply without a restart. Take a rule out and the people it let in lose access on their next request. A new rule lets people in from their next sign-in: someone who already saw "No access" signs out and in again. The same goes for a new GitHub `Org` or `Team` rule, since GitHub only asks for the `read:org` scope from the first sign-in after the rule is added.

### Rules the portal refuses

A mistake stops the portal starting, rather than leaving it open:

- a rule for a provider that isn't set up, or a rule with no condition
- `Anyone` on GitHub (everyone with a GitHub account)
- an OIDC `User` rule without a `Tenant`, unless the provider has `TrustUsername` (most providers let people choose their username)
- an Entra ID `common`, `organizations` or `consumers` authority with a rule that has no `Tenant` or `Subject`, or with `TrustEmail` or `TrustUsername`
- an `http://` authority

Weaker choices are logged as warnings at start-up. For example, a GitHub `User` rule: logins can be renamed and then taken by someone else, so use `Subject`.

## As environment variables

Everything on this page can be set as environment variables instead of in `appsettings.json`. That's the usual way on a server or in a container: on [Docker](docker.md#sign-in-settings) it's the `.env` file, and on [Azure App Service](azure.md#set-the-app-settings) it's the app settings.

Each `:` in a setting's name becomes `__`, and each item in a list gets its number, from 0. This is a GitHub provider and two access rules:

```sh
Auth__Providers__github__Type=github
Auth__Providers__github__ClientId=Ov23li...
Auth__Providers__github__ClientSecret=...

Auth__Access__0__Provider=github
Auth__Access__0__Org=acme
Auth__Access__1__Provider=github
Auth__Access__1__Subject=1234567
```

And Entra ID, letting in one tenant's people who have an app role:

```sh
Auth__Providers__microsoft__Type=oidc
Auth__Providers__microsoft__DisplayName=Microsoft
Auth__Providers__microsoft__Authority=https://login.microsoftonline.com/<tenant id>/v2.0
Auth__Providers__microsoft__ClientId=...
Auth__Providers__microsoft__ClientSecret=...

Auth__Access__0__Provider=microsoft
Auth__Access__0__Tenant=<tenant id>
Auth__Access__0__Role=Portal.Admin
```

Two differences from `appsettings.json`:

- **They're read once, at start-up.** Access rules in `appsettings.json` apply without a restart; rules in environment variables apply when the portal restarts.
- **They win, item by item.** `Auth__Access__0__Provider` replaces the first rule's `Provider` in `appsettings.json` and leaves the rest of that rule, and the other rules, as they are. Keep the access rules in one place or the other, not split between the two.

## Sessions

- The session cookie is HttpOnly, `SameSite=Strict`, and HTTPS-only outside Development.
- Each request is checked against the access rules as they are now, not as they were at sign-in.
- Sign-ins, sign-outs, ended sessions and access rule reloads are written to the log as `AUDIT` lines.

| Setting | Default | What it does |
| --- | --- | --- |
| `Auth:SessionHours` | `8` | Hours idle that end a session. The page's own status polling doesn't count as activity. |
| `Auth:MaxSessionHours` | `12` | Hours after sign-in that end a session, however busy. |
| `Auth:SessionVersion` | | Change it to anything new to sign everyone out. |

When the portal runs on more than one instance, or in a container, keep its data protection keys somewhere shared, or a restart signs everyone out: see [Hosting](hosting.md#containers).

## Older settings

`Auth:GitHub`, `Auth:Oidc` and `Auth:Admins` still work, but `Auth:Providers` and `Auth:Access` replace them. An OIDC address in `Auth:Admins` only matches a verified email, or the username with `TrustUsername`.
