# Settings

The portal's settings in `appsettings.json`, on top of the usual ASP.NET Core ones. Sites are in `sites.json`: see [Sites](sites.md).

Keep secrets (site secrets, client secrets, tokens, keys) out of `appsettings.json`. Use user secrets on your machine (`./Set-Secret.ps1 <key>`), environment variables on a server (`:` becomes `__`), or Key Vault (`:` becomes `--`).

## Settings schemas

`appsettings.json` and `sites.json` start with a `$schema` that points at `appsettings-schema.json` and `sites-schema.json`. They describe every setting, and Visual Studio, VS Code and Rider use them for completion, hover help and warnings on a wrong name or value.

The `uSync.Portal` package copies the schemas into the project folder on each build, so build once after creating a portal. They're overwritten on every build and left out of the publish. To stop the copy, set this in the portal's project:

```xml
<PropertyGroup>
  <USyncPortalCopySchemas>false</USyncPortalCopySchemas>
</PropertyGroup>
```

## Reference

| Setting | Default | What it does | See |
| --- | --- | --- | --- |
| `Portal:UseHttps` | on outside Development | Redirects plain HTTP to HTTPS, sends HSTS, and makes the sign-in cookie HTTPS-only. | [Hosting](hosting.md#https) |
| `Portal:Brand` | | The name and icon in the header. | [Name and icon](#name-and-icon) |
| `Portal:ConfigPath` | the app's folder | A folder that holds `sites.json` and an optional `appsettings.json`. | [Docker](docker.md#the-config-folder) |
| `Portal:KeysPath` | chosen by ASP.NET Core | A folder for the sign-in keys, so restarts and upgrades don't sign everyone out. | [Docker](docker.md#sign-in-keys) |
| `Portal:DataPath` | `App_Data` in the app's folder | A folder the portal writes its own data to: the activity history. | [Activity](features.md#activity) |
| `Thumbnails:Enabled` | `true` | Takes a screenshot of each site's home page for the Info view. Applies without a restart. | [Hosting](hosting.md#thumbnails) |
| `Thumbnails:BrowserPath` | Edge or Chrome's usual path | The browser that takes the screenshots. | [Hosting](hosting.md#thumbnails) |
| `Thumbnails:NoSandbox` | `false` | Starts the browser without its sandbox. Containers only. | [Hosting](hosting.md#containers) |
| `Auth:Providers` | | Sign-in providers. | [Sign-in](sign-in.md#providers) |
| `Auth:Access` | | Who is let in. | [Sign-in](sign-in.md#access-rules) |
| `Auth:SessionHours` | `8` | Hours idle that end a session. | [Sign-in](sign-in.md#sessions) |
| `Auth:MaxSessionHours` | `12` | Hours after sign-in that end a session. | [Sign-in](sign-in.md#sessions) |
| `Auth:SessionVersion` | | Change it to sign everyone out. | [Sign-in](sign-in.md#sessions) |
| `Auth:DevLogin` | | Development only: the "Local developer" sign-in when no provider is set up. | [Sign-in](sign-in.md#in-development) |
| `Deploy:GitHub:*` | | GitHub App or token for deploys. | [Deploys](deploys.md#github-actions) |
| `Deploy:AzureDevOps:*` | | Azure DevOps token, organisation and allowed hosts. | [Deploys](deploys.md#azure-devops) |
| `Alerts:*` | off | Background checks sent to a webhook or by email. | [Alerts](alerts.md) |
| `SiteSecrets:<id>` | | Each site's secret, under its `secretRef`. Never in this file. | [Sites](sites.md#secrets) |

## Name and icon

The header's top left says uSync.Portal, with the uSync logo. To use your own:

```json
"Portal": {
  "Brand": { "Name": "Acme", "NameSuffix": " sites", "Icon": "/acme-logo.svg" }
}
```

| Setting | What it is |
| --- | --- |
| `Name` | Shown in bold. Up to 60 characters. Setting it drops the default ".Portal" suffix unless `NameSuffix` gives one. |
| `NameSuffix` | Shown lighter, straight after `Name`, exactly as written: keep a leading space if you want one. |
| `Icon` | An image in the portal's `wwwroot` folder, by its path there: svg, png, jpg, gif, webp or ico. Not a URL elsewhere: the portal only shows its own images. |

The browser tab's title is `Name` and `NameSuffix` together. Changes show on the next page load, without a restart.

## Configuring the host in code

`Program.cs` calls `AddUSyncPortal()`, which finds every component the project references. To add or leave out components:

```csharp
builder.AddUSyncPortal(portal =>
{
    portal.RemoveComponent<IisComponent>();
    portal.AddComponent<MyComponent>();
});
```

See [Writing components](extending.md).
