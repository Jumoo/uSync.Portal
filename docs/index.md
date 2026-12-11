---
layout: home
title: uSync.Portal

hero:
  name: uSync.Portal
  text: One dashboard for all your Umbraco sites
  tagline: Check every site's health, and rebuild indexes, run health checks, read logs, run uSync and Publisher, and start deploys, without opening each backoffice.
  image:
    src: /usync-badge.svg
    alt: ''
  actions:
    - theme: brand
      text: Get started
      link: /getting-started
    - theme: alt
      text: Set up a site
      link: /umbraco-sites
    - theme: alt
      text: GitHub
      link: https://github.com/Jumoo/uSync.Portal

features:
  - title: Every site in one place
    details: List your sites in sites.json and see their status, version and home page at a glance. Umbraco v17+ sites get the most views, but any web site can be listed.
    link: /sites
    linkText: Sites
  - title: Umbraco and uSync tools
    details: Rebuild Examine indexes and the published cache, run health checks, read logs, and run uSync reports, imports, exports and Publisher pushes.
    link: /features
    linkText: Features
  - title: Deploys you can trust
    details: See which commit each site runs, start GitHub Actions or Azure DevOps deploys, and promote branches by fast-forward only.
    link: /deploys
    linkText: Deploys
  - title: Secrets stay on the server
    details: The portal signs in to each site as an API User. The browser never sees a secret, and every change is written to the log with who made it.
    link: /security-model
    linkText: Security model
---

<div class="jumoo-banner">
  <span class="jumoo-tag">Beta</span>
  <p><strong>uSync.Portal is in beta.</strong> The packages are on nuget.org as pre-releases. Settings and packages may change between releases, so try it on test sites first.</p>
</div>

![The uSync.Portal dashboard](/images/portal.png)

A portal is a small ASP.NET Core site you create from a `dotnet new` template and host yourself, on IIS, App Service, a container or any .NET 10 host. It calls each Umbraco site's Management API as an API User, so it can only do what you let that user do.

There's no database to set up or look after. The portal is your `sites.json` and a few settings: it asks each site for its state when you look, and keeps nothing else (see [What it keeps](hosting.md#what-it-keeps)).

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
- A security problem: see the [security policy](https://github.com/Jumoo/uSync.Portal/blob/main/SECURITY.md). Please don't open an issue.
- Working on the portal itself: see [CONTRIBUTING.md](https://github.com/Jumoo/uSync.Portal/blob/main/CONTRIBUTING.md).

uSync.Portal is open source under the [Mozilla Public License 2.0](https://github.com/Jumoo/uSync.Portal/blob/main/LICENSE).
