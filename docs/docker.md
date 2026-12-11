# Docker

The portal comes as a ready-made container image, `ghcr.io/jumoo/usync-portal`. You don't need the .NET SDK or a project: you write your `sites.json`, put the sign-in settings and site secrets in an env file, and start it with Docker Compose. The image has every built-in feature, and Chromium for the home page thumbnails, for amd64 and arm64.

::: info
The first image comes with the release after 0.1.0-beta. Until then, build one from the template (see [Hosting](hosting.md#containers)).
:::

Use the [template](getting-started.md) instead if you want to add your own components or change the portal's code. The image can't take extra components.

## What you need

- Docker with Compose, on a machine the internet can reach on ports 80 and 443
- a DNS name for the portal pointing at that machine, such as `portal.example.com`
- a sign-in app for the portal at Microsoft Entra ID, GitHub or any OpenID Connect provider (see [Sign-in](sign-in.md))
- Umbraco sites the portal can reach over HTTPS, each with an API user for the portal (see [Setting up an Umbraco site](umbraco-sites.md))

## Set it up

Download the example files into a new folder:

```sh
mkdir usync-portal && cd usync-portal
base=https://raw.githubusercontent.com/Jumoo/uSync.Portal/main/docker/example
curl -fsSO $base/compose.yaml
curl -fsS -o .env $base/example.env
mkdir config && curl -fsS -o config/sites.json $base/config/sites.json
```

Then:

1. In `.env`, set `PORTAL_HOST` to the portal's DNS name, fill in the sign-in app's client ID and secret, and set who gets in.
2. In `config/sites.json`, list your sites (see [Sites](sites.md)).
3. For each site's `secretRef`, add its secret to `.env`: `"secretRef": "SiteSecrets:acmeLive"` needs `SiteSecrets__acmeLive=...`.
4. Start it:

```sh
docker compose up -d
docker compose logs portal
```

Open `https://<PORTAL_HOST>` and sign in. The sign-in app's callback URL is `https://<PORTAL_HOST>/signin-<provider key>`, such as `/signin-github`.

The compose file runs two containers: the portal, and [Caddy](https://caddyserver.com) in front of it. Caddy gets a Let's Encrypt certificate for `PORTAL_HOST`, redirects HTTP to HTTPS, and tells the portal the request came in over HTTPS.

Keep `.env` out of source control and readable only by you: it holds the secrets.

## Sign-in settings

Put the sign-in settings in `.env`, as environment variables: the providers, their secrets and the access rules. The example file has GitHub. For Entra ID, or both, see [As environment variables](sign-in.md#as-environment-variables). Every other setting on the [Sign-in](sign-in.md) page works the same way.

After changing `.env`, apply it with:

```sh
docker compose up -d
```

That recreates the portal container with the new settings. `docker compose restart` doesn't: it restarts the container with the settings it already had.

## The config folder

The portal reads its config from `/config`, which the compose file mounts from `./config`, read-only:

| File | |
| --- | --- |
| `sites.json` | Required. The sites. Edits apply without a restart. |
| `appsettings.json` | Optional. Any of the [settings](settings.md), in the same layout as a portal's own `appsettings.json`. |

Settings in `.env` win over `appsettings.json`. Keep secrets in `.env`. `appsettings.json` suits longer settings such as the [brand](settings.md#name-and-icon), and access rules you want to change without recreating the container: rules in `/config/appsettings.json` apply as soon as you save the file.

Setting names in `.env` use `__` for each level: `Auth:Providers:github:ClientId` is `Auth__Providers__github__ClientId`, and the first access rule's provider is `Auth__Access__0__Provider`.

## Sign-in keys

The sign-in cookie is protected by keys the portal keeps in `/data/keys`, on the `portal-data` volume. Keep the volume: if it goes, everyone is signed out, and nothing else is lost. `docker compose down` keeps it, `docker compose down -v` deletes it.

Run one portal container per volume. Two portals that sign people in need to share their keys, as in [Hosting](hosting.md#data-protection-keys).

## Upgrade

The example uses the `preview` tag, the newest pre-release. To upgrade:

```sh
docker compose pull
docker compose up -d
```

To choose when you upgrade, pin a version in `compose.yaml` instead, such as `ghcr.io/jumoo/usync-portal:0.1.1`, and change it when you're ready. The [releases page](https://github.com/Jumoo/uSync.Portal/releases) says what's in each one.

| Tag | Moves with |
| --- | --- |
| `<version>`, such as `0.1.1` | nothing: it's that release |
| `preview` | every pre-release |
| `<major>.<minor>`, such as `1.0` | every stable release in that line |
| `latest` | every stable release |

## Behind your own proxy

If the machine already has a proxy, such as nginx, Traefik or IIS, delete the `caddy` service and its volume from `compose.yaml`, and publish the portal's port to the proxy only:

```yaml
  portal:
    ports:
      - "127.0.0.1:8080:8080"
```

The proxy has to end TLS and send `X-Forwarded-Proto: https`. The portal trusts that header from any address, so make sure only the proxy can reach port 8080.

## Try it on your own machine

To look at the portal without a DNS name, run the image on its own over plain HTTP:

```sh
docker run --rm -p 8080:8080 --env-file .env -e Portal__UseHttps=false \
  -v ./config:/config:ro -v portal-data:/data ghcr.io/jumoo/usync-portal:preview
```

Then open `http://localhost:8080`, with `http://localhost:8080/signin-<provider key>` as the sign-in app's callback. The portal logs a warning that it's serving plain HTTP: don't run it like this anywhere else, because the sign-in cookie and the site secrets need HTTPS.

## What's in the image

- The portal and every built-in feature, at the version in the tag. The [IIS feature](features.md#iis) loads but has no IIS to manage.
- Chromium for thumbnails, running without its sandbox as the image's non-root user (see [Hosting](hosting.md#containers)).
- These settings, set in the image:

| Setting | Value |
| --- | --- |
| `Portal__ConfigPath` | `/config` |
| `Portal__KeysPath` | `/data/keys` |
| `ASPNETCORE_FORWARDEDHEADERS_ENABLED` | `true` |
| `ASPNETCORE_HTTP_PORTS` | `8080` |
| `Thumbnails__BrowserPath`, `Thumbnails__NoSandbox` | Chromium, `true` |

Each image has an SBOM and a signed build provenance attestation. To check an image was built by this repository's release workflow:

```sh
gh attestation verify oci://ghcr.io/jumoo/usync-portal:<version> --owner Jumoo
```
