# Deploys

The `deploy` feature shows which commit a site runs and how that compares with its branch, lists its recent deploy runs, and lets you start a deploy or promote one branch to another. It works with GitHub Actions and Azure DevOps pipelines; a component can add other providers.

## What you need

1. The `deploy` feature and a `deploy` block on the site in `sites.json`.
2. Credentials for the provider, in the portal's settings.
3. A way for the site to report its commit: the [site agent](umbraco-sites.md#the-site-agent) on Umbraco sites, or a `deploymentInfo` [endpoint](sites.md#endpoints) on other sites. Without it the view still lists runs and can deploy, but shows "commit unknown".

## The deploy block

```json
"features": ["deploy"],
"deploy": {
  "type": "github",
  "repo": "acme/website",
  "workflow": "deploy.yml",
  "ref": "live",
  "promoteFrom": "main",
  "inputs": { "environment": "live" }
}
```

| Setting | Default | What it is |
| --- | --- | --- |
| `type` | `github` | The provider: `github`, `azure-devops`, or one a component adds. |
| `repo` | | GitHub: `owner/name`. Azure DevOps: `project/repository`. |
| `workflow` | | GitHub: the workflow file, such as `deploy.yml`. Azure DevOps: the pipeline's name or numeric id. Leave it out for a site that only tracks a branch: the view shows whether it's in step, with no Deploy button. |
| `ref` | `main` | The branch the site tracks and deploys from. |
| `promoteFrom` | | The branch this site's branch is promoted from. See [Promoting](#promoting). |
| `inputs` | | GitHub workflow inputs, or Azure DevOps runtime parameters, passed to every deploy. |
| `options` | | Azure DevOps: `organization` and `baseUrl`. See [Azure DevOps](#azure-devops). |

Everything about a deploy (the repo, branch, workflow and inputs) comes from `sites.json`. The browser can only ask the portal to start the deploy that's configured, never choose what it runs.

A site runs one deploy at a time. While one of its runs is queued or running, wherever it was started, Deploy and Promote are off and the view links to that run; the portal also refuses a new deploy for the site until it finishes.

## A deploy that's queued or running

The view shows the run that's holding Deploy up, with a **Cancel** button. Cancelling a queued run changes nothing on the site. Cancelling one that has started can leave the site half deployed, so check it after and deploy again if needed. Cancels are audited like deploys.

A run still queued after a minute hasn't been picked up, and the view says so. With GitHub Actions it also says why, when it can tell:

- the self-hosted runner with the job's labels is offline, or busy with another job;
- no runner on the repo has those labels;
- or, for GitHub-hosted runners, to check the account's Actions minutes.

Naming the runner needs the token to read the repo's runners (**Administration: read**). Without it, the view names the labels the job waits for. Runners shared from an organisation aren't in the repo's list, so the view can't check those.

## What the view shows

The portal compares the commit the site reports with the head of its branch:

| Label | Meaning |
| --- | --- |
| up to date | The site runs the head of its branch. |
| *n* behind | The branch has *n* commits the site doesn't run yet. |
| *n* ahead | The site runs commits that aren't on the branch. |
| diverged | Both: the site and its branch have gone different ways. |
| not on GitHub / Azure DevOps | The provider doesn't know the site's commit. Usually a local build of unpushed work. |
| commit unknown | The site doesn't report its commit. |

Below that are the site's recent runs, with links to each one on GitHub or Azure DevOps.

## GitHub Actions

The workflow needs a `workflow_dispatch` trigger, with any `inputs` you pass:

```yaml
on:
  workflow_dispatch:
    inputs:
      environment:
        type: string
```

Give the portal a GitHub App (better) or a fine-grained personal access token, in user secrets, environment variables or Key Vault, never in `appsettings.json`:

| Setting | What it is |
| --- | --- |
| `Deploy:GitHub:AppId` | The GitHub App's id. |
| `Deploy:GitHub:InstallationId` | The app's installation id on the organisation that owns the site repos. |
| `Deploy:GitHub:PrivateKey` | The app's private key (PEM). `\n` in the value is read as a line break. |
| `Deploy:GitHub:Token` | Or a fine-grained token. |

The app or token needs **Actions: read and write** on the site repos (to start and cancel runs), and **Contents: read and write** to promote. **Administration: read** is optional: with it, a stuck deploy names the runner it's waiting for. A GitHub App is owned by the organisation, limited to the repos it's installed on, and its tokens last an hour, so prefer it to a personal token. When both are set, the app is used.

With neither, the view can list runs on public repos but can't start one.

## Azure DevOps

```json
"deploy": {
  "type": "azure-devops",
  "repo": "Website/website",
  "workflow": "deploy-live",
  "ref": "main",
  "inputs": { "target": "live" }
}
```

| Setting | What it is |
| --- | --- |
| `Deploy:AzureDevOps:Token` | A personal access token with **Code: read and write** and **Build: read and execute** (to start and cancel runs). Keep it out of `appsettings.json`. |
| `Deploy:AzureDevOps:Organization` | The default organisation, for sites that don't set `deploy.options.organization`. |
| `Deploy:AzureDevOps:AllowedHosts` | Hosts of Azure DevOps Server instances the token may be sent to. |

The token is only sent to `https://dev.azure.com` and `*.visualstudio.com`. For an Azure DevOps Server, set the site's `deploy.options.baseUrl` and add its host to `AllowedHosts`.

## Promoting

A site with `promoteFrom` gets a Promote button: it moves the site's branch (`ref`) to the head of `promoteFrom`, such as `live` to the head of `main`. The view shows what a promote would bring in before you press it.

- A promote is only ever a **fast-forward**. It never merges or forces. If the branches have diverged, it fails and you sort it out in git.
- It moves the branch to the commit you were shown. If `promoteFrom` moved on since you loaded the page, the promote fails rather than take in commits nobody looked at.
- Promoting needs write access to the repo's contents (see the token permissions above).

Promoting doesn't start a deploy by itself. If your workflow runs on a push to the branch, the promote starts it; otherwise, press Deploy after.

## Audit

Every deploy, cancel and promote is written to the portal's log as an `AUDIT` line, with who ran it and what it did.
