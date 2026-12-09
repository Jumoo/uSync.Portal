# uSync.Portal

One dashboard for all your Umbraco sites. List your sites in a config file and the portal shows each one's health. From there you can rebuild indexes and caches, run health checks, read logs, run uSync reports, imports and exports, push and pull with uSync.Complete Publisher, and start deploys from GitHub Actions or Azure DevOps. Each site's API secret stays on the portal's server, never in the browser.

It's built for Umbraco v17+ sites, but any web site can be listed too.

![The uSync.Portal dashboard](https://raw.githubusercontent.com/Jumoo/uSync.Portal/main/docs/images/portal.png)

> uSync.Portal is in alpha. Settings and packages may change between releases.

## Get started

Install the template and create a portal:

```
dotnet new install uSync.Portal.Templates@0.1.0-alpha
dotnet new usync-portal -n MyPortal
```

Then follow [Getting started](https://portal.jumoo.co.uk/getting-started) to add your sites.

## The packages

| Package | What it's for |
| --- | --- |
| `uSync.Portal.Templates` | The `dotnet new usync-portal` template. Start here. |
| `uSync.Portal` | What a portal site references: the portal, its front end and every built-in component. |
| `uSync.Portal.Core` | The host. Reference it to write your own component. |
| `uSync.Portal.Client` | The front end. |
| `uSync.Portal.Umbraco`, `.USync`, `.Publisher`, `.Iis` | The built-in views. |
| `uSync.Portal.Deploy`, `.Deploy.GitHub`, `.Deploy.AzureDevOps` | Deploys and their providers. |
| `uSync.Portal.Umbraco.Agent` | Install in an Umbraco site, not the portal: tells the portal which commit the site runs. |
| `uSync.Portal.Agent` | The part of the agent that works on any ASP.NET Core site. |

You only need to reference `uSync.Portal` in a portal, and `uSync.Portal.Umbraco.Agent` in a site. The others come with them.

## Links

- Documentation: https://portal.jumoo.co.uk
- Source and issues: https://github.com/Jumoo/uSync.Portal
- Security problems: see [SECURITY.md](https://github.com/Jumoo/uSync.Portal/blob/main/SECURITY.md)

Made by [Jumoo](https://jumoo.co.uk). Open source under the Mozilla Public License 2.0.
