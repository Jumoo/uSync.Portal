---
title: uSync.Portal
---

# uSync.Portal

uSync.Portal is one dashboard for several sites. You list the sites in a config file, and the portal shows each one's health and lets you work on it without opening its backoffice: rebuild indexes and caches, run health checks, read logs, run uSync reports, imports and exports, push and pull with uSync.Complete Publisher, start deploys, and start, stop or recycle sites in IIS.

It's built for Umbraco v17+ sites, which it calls through the Management API as an API User. Any other web site can be listed too, with a smaller set of views.

![The uSync.Portal dashboard](images/portal.png)

A portal is a small ASP.NET Core site you create from a `dotnet new` template and host yourself, on IIS, App Service, a container or any .NET 10 host. The sites' API secrets are kept on the portal's server and never reach the browser.

> **Experimental.** uSync.Portal has no release yet. Settings and packages may change before the first one.

## Contents

### Get started

- [Getting started](getting-started.md): create a portal, add a site, run it.
- [Setting up an Umbraco site](umbraco-sites.md): the API User the portal signs in as, and the site agent.

### Configure

- [Sites](sites.md): `sites.json`, site types, credentials and endpoints.
- [Features](features.md): the views each site can have, and what they need.
- [Deploys](deploys.md): GitHub Actions and Azure DevOps deploys, promoting branches, showing what a site runs.
- [Sign-in](sign-in.md): sign-in providers, access rules and sessions.
- [Settings](settings.md): every `appsettings.json` setting, branding and the settings schemas.

### Run

- [Hosting](hosting.md): publishing, IIS, App Service, containers, HTTPS and thumbnails.
- [Security model](security-model.md): what the portal protects, and how.

### Extend

- [Writing components](extending.md): add your own views, endpoints, site types and deploy providers.

## Packages

| Package | What it's for |
| --- | --- |
| `uSync.Portal.Templates` | The `dotnet new usync-portal` template. |
| `uSync.Portal` | The package a portal site references. Brings in everything below except the agents. |
| `uSync.Portal.Core` | The host: sites, sign-in, security and the component model. Reference it to write a component. |
| `uSync.Portal.Client` | The front end. |
| `uSync.Portal.Umbraco` | The Umbraco site type, and the Logs, Checks, Indexes and Cache views. |
| `uSync.Portal.USync` | The uSync view. |
| `uSync.Portal.Publisher` | The Publisher view, for uSync.Complete. |
| `uSync.Portal.Deploy`, `.Deploy.GitHub`, `.Deploy.AzureDevOps` | The Deploy view and its providers. |
| `uSync.Portal.Iis` | The IIS view. |
| `uSync.Portal.Umbraco.Agent` | Installed in an Umbraco site, not the portal: tells the portal which commit the site runs. |
| `uSync.Portal.Agent` | The part of the agent that works on any ASP.NET Core site. |

## Help

- Something not working, or an idea: [open an issue](https://github.com/Jumoo/uSync.Portal/issues).
- A security problem: see [SECURITY.md](../SECURITY.md). Please don't open an issue.
- Working on the portal itself: see [CONTRIBUTING.md](../CONTRIBUTING.md).
