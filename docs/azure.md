# Azure App Service

This page puts the portal on Azure App Service on Linux, using the built-in .NET 10 stack, with Entra ID and GitHub sign-in. We followed these steps on the Free (F1) plan, so the whole setup costs nothing to try.

You need:

- an Azure subscription, and the [Azure CLI](https://learn.microsoft.com/cli/azure/install-azure-cli) signed in to it (`az login`)
- a portal project made from the template (see [Getting started](getting-started.md))
- an Entra ID tenant you can register apps in, a GitHub organisation, or both

The commands are PowerShell. Set these first, and use your own app name: it becomes `<name>.azurewebsites.net`, so it has to be unique across Azure.

```powershell
$rg = 'usync-portal'
$plan = 'usync-portal-plan'
$app = 'acme-portal'
$hostName = "$app.azurewebsites.net"
```

## Choose a plan

| Plan | Cost | What you give up |
| --- | --- | --- |
| Free (F1) | Nothing | 60 CPU minutes a day, 1 GB of memory, no Always On (the app sleeps when idle, so the first request after a while is slow), and no custom domain |
| Basic (B1) | Paid | Nothing the portal needs. Add a custom domain and a free managed certificate |

F1 is enough to try the portal and to manage a few sites. Move to B1 when people rely on it: `az appservice plan update -g $rg -n $plan --sku B1`.

On the built-in stack there's no browser, so the Info view shows "No preview" instead of a thumbnail. To get thumbnails, run the portal as a container instead (see [Run it as a container](#run-it-as-a-container)).

## Create the web app

```powershell
az group create -n $rg -l uksouth
az appservice plan create -g $rg -n $plan --is-linux --sku F1
az webapp create -g $rg -p $plan -n $app --runtime "DOTNETCORE:10.0" --https-only true
```

`--https-only` makes App Service redirect plain HTTP to HTTPS before the request reaches the portal.

## Register the sign-in apps

Register a separate app with each provider for each portal you run: one for your machine (`https://localhost:7080`), one for this host. Each gets its own secret, and a leaked development secret can't sign anyone in to the live portal.

### Entra ID

Create the app in the tenant your people sign in with. If your Azure subscription is in a different tenant, switch with `az login --tenant <tenant id>` first.

```powershell
$tenant = az account show --query tenantId -o tsv
$appId = az ad app create --display-name "uSync Portal" --sign-in-audience AzureADMyOrg `
  --web-redirect-uris "https://$hostName/signin-microsoft" --query appId -o tsv
az ad sp create --id $appId
$secret = az ad app credential reset --id $appId --display-name portal --years 1 --query password -o tsv
```

The secret stays in `$secret`, so it isn't printed. Set a reminder to renew it before it runs out in a year.

To let in only some people in your tenant, choose one of the ways in [Sign-in](sign-in.md#entra-id): Assignment required, or an app role and a `Role` rule. The steps below use the app role. In the Entra admin centre, open **App registrations**, then your app, then **App roles**, and add a role with the value `Portal.Admin` for users and groups. Then open **Enterprise applications**, then your app, then **Users and groups**, and assign the role to each person who should get in.

The first time each person signs in, Entra ID asks them to consent to the app reading their basic profile. An admin can consent for everyone under **API permissions**.

### GitHub

Create an OAuth app under your organisation's **Settings**, then **Developer settings**, then **OAuth Apps**:

- Homepage URL: `https://<host name>`
- Authorization callback URL: `https://<host name>/signin-github`

A GitHub OAuth app has one callback URL, so the portal on your machine needs an app of its own. Generate a client secret, and keep the client ID for the next step.

## Set the app settings

App settings reach the portal as environment variables, so `Auth:Providers:github:ClientId` is `Auth__Providers__github__ClientId`. A list item takes its index: `Auth__Access__0__Provider`.

```powershell
az webapp config appsettings set -g $rg -n $app --settings `
  "ASPNETCORE_FORWARDEDHEADERS_ENABLED=true" `
  "Thumbnails__Enabled=false" `
  "Auth__Providers__microsoft__Authority=https://login.microsoftonline.com/$tenant/v2.0" `
  "Auth__Providers__microsoft__ClientId=$appId" `
  "Auth__Providers__microsoft__ClientSecret=$secret" `
  "Auth__Access__0__Provider=microsoft" `
  "Auth__Access__0__Tenant=$tenant" `
  "Auth__Access__0__Role=Portal.Admin"
```

For GitHub, add the provider and a rule. `Read-Host` keeps the secret off the screen:

```powershell
$github = Read-Host 'GitHub client secret' -AsSecureString
az webapp config appsettings set -g $rg -n $app --settings `
  "Auth__Providers__github__ClientId=<client id>" `
  "Auth__Providers__github__ClientSecret=$([System.Net.NetworkCredential]::new('', $github).Password)" `
  "Auth__Access__1__Provider=github" `
  "Auth__Access__1__Team=acme/portal-admins"
```

Each site's API secret goes in the same way, under its `secretRef` from `sites.json`: `"secretRef": "SiteSecrets:acmeLive"` is the app setting `SiteSecrets__acmeLive`. App Service on Linux refuses setting names with a hyphen, so keep the name to letters and digits (see [Sites](sites.md#secrets)).

| Setting | Why |
| --- | --- |
| `ASPNETCORE_FORWARDEDHEADERS_ENABLED` | App Service ends TLS in front of the app. Without this the portal takes every request for plain HTTP, so it redirects or refuses them, and builds `http://` sign-in callbacks. |
| `Thumbnails__Enabled` | There's no browser on the built-in stack, so don't try to start one. |
| `Auth__…` | The providers and access rules from [Sign-in](sign-in.md). |
| `SiteSecrets__…` | Each site's client secret. |

Every change to the app settings restarts the app, which picks up new access rules and providers.

App Service encrypts app settings at rest, and only people who can manage the web app can read them. To keep the secrets in Key Vault instead, use [Key Vault references](https://learn.microsoft.com/azure/app-service/app-service-key-vault-references) in place of the values.

## Deploy

```powershell
dotnet publish -c Release -o publish
Compress-Archive -Path publish\* -DestinationPath portal.zip -Force
az webapp deploy -g $rg -n $app --src-path portal.zip --type zip
```

`sites.json` is in the package. To change the sites, edit it and deploy again.

## Check it

```powershell
curl.exe -s "https://$hostName/api/me"
```

The answer lists your sign-in providers. Then check that the sign-in callback is HTTPS. If it's `http://`, `ASPNETCORE_FORWARDEDHEADERS_ENABLED` isn't set:

```powershell
curl.exe -s -o NUL -w "%{redirect_url}" "https://$hostName/auth/login?provider=microsoft"
```

Open `https://<host name>` and sign in.

To see the logs, including the `AUDIT` lines for each sign-in, sign-out and change:

```powershell
az webapp log config -g $rg -n $app --application-logging filesystem --level information
az webapp log tail -g $rg -n $app
```

## Restarts and sign-ins

On the built-in stack, ASP.NET Core keeps its data protection keys in the app's `/home` storage, which App Service keeps across restarts and deploys and shares between instances. A restart, a redeploy or a scale-out doesn't sign anyone out, and there's nothing to set up. Deployment slots each have their own keys, so swapping slots signs everyone out. A container keeps its keys in the same place only with `WEBSITES_ENABLE_APP_SERVICE_STORAGE=true` (see [Run it as a container](#run-it-as-a-container)).

## Run it as a container

The template's `Dockerfile` adds Chromium, so a container gives you thumbnails. App Service pulls the image from a registry. These steps use the GitHub Container Registry with a private image, and they also work on the Free plan.

Build the image and push it. Your `gh` sign-in needs the `write:packages` scope (`gh auth refresh -s write:packages`):

```powershell
$image = 'ghcr.io/acme/acme-portal:1'
docker build -t $image .
gh auth token | docker login ghcr.io -u <your GitHub user> --password-stdin
docker push $image
```

Create the web app from the image in place of the `--runtime` one:

```powershell
az webapp create -g $rg -p $plan -n $app --container-image-name $image --container-registry-url https://ghcr.io --https-only true
```

App Service needs a token to pull a private image. Make a classic personal access token with only the `read:packages` scope, and enter it at the prompt, so it doesn't end up in your shell history:

```powershell
$t = Read-Host -AsSecureString "read:packages token"
az webapp config appsettings set -g $rg -n $app --settings DOCKER_REGISTRY_SERVER_USERNAME=<your GitHub user> "DOCKER_REGISTRY_SERVER_PASSWORD=$([Net.NetworkCredential]::new('', $t).Password)" -o none
Remove-Variable t
```

Then set these two, alongside the settings in [Set the app settings](#set-the-app-settings):

| Setting | Value | Why |
| --- | --- | --- |
| `WEBSITES_PORT` | `8080` | The port the portal listens on in the image |
| `WEBSITES_ENABLE_APP_SERVICE_STORAGE` | `true` | Mounts the app's `/home` storage in the container, where the sign-in keys are kept. Without it, every restart signs everyone out |

The image already sets `ASPNETCORE_FORWARDEDHEADERS_ENABLED`, so you don't need to.

To deploy a new version, push the image again and restart the app (`az webapp restart -g $rg -n $app`). `sites.json` is in the image, so rebuild after changing it.

On F1, a thumbnail took about 40 seconds the first time and the next ones were quicker. Each one starts a browser, which counts against the plan's 60 CPU minutes a day, so move to B1 if people look at the Info view a lot.

## Reaching your sites

The portal calls each site's Management API from Azure, so every site in `sites.json` must be reachable from the internet over HTTPS. A site on your own machine or a private network isn't, unless you open a route to it. The portal won't send a site's secret to a plain-HTTP site.

## Remove it

```powershell
az group delete -n $rg
```

This deletes the web app and the plan. Delete the Entra ID app registration and the GitHub OAuth app separately.
