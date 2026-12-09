# Security policy

## Supported versions

uSync.Portal is in alpha. Security fixes go into the latest release only, so upgrade to get them.

| Version | Gets security fixes |
| --- | --- |
| Latest 0.x pre-release | Yes |
| Older 0.x pre-releases | No |

## Reporting a vulnerability

Please report security problems privately, not in a public issue.

Email **security@jumoo.co.uk** with:

- the package and version affected (for example `uSync.Portal.Core 0.1.0-prerelease.12`)
- what the problem is and what an attacker could do with it
- steps to reproduce it, or a proof of concept

The portal holds API secrets for every site it manages and can change those sites, so we especially want to hear about:

- getting into the portal without a matching `Auth:Access` rule, or keeping a session after a rule is removed
- making the portal call a path, host or site it shouldn't, or send a site's secret anywhere but that site
- reading a site secret, deploy token or sign-in client secret from the browser
- starting a deploy, promote, import or IIS action the person signed in shouldn't be able to, or one with values taken from the browser
- anything in the site agents (`uSync.Portal.Agent`, `uSync.Portal.Umbraco.Agent`) that exposes more of an Umbraco site than the commit it runs

## What happens next

1. We acknowledge your report within a few working days.
2. We confirm the problem, work on a fix, and keep you updated.
3. We agree a disclosure date with you, release the fix, and publish a GitHub security advisory. We credit you unless you'd rather we didn't.

The [security model](docs/security-model.md) explains what the portal protects and how.
