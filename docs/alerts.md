# Alerts

The portal can check every site in the background and tell you when something goes wrong, by webhook, by email, or both. It's off until you set up a channel.

## What's checked

| Alert | When | Comes from |
| --- | --- | --- |
| Down | The site's status is down. Its other alerts are left out while it is. | every site |
| Degraded | Answering, but not all well: Umbraco not in Run, a health check Degraded. | every site |
| Certificate | An https site's certificate expires within 30 days, has expired, or isn't trusted. | https sites |
| Red facts | Anything the Info view marks red, such as uSync's startup import failing. | every site |
| Deploy failed | The site's latest finished deploy run failed. A later run that works resolves it. | sites with `deploy` |
| Error spike | At least `Alerts:ErrorsPerHour` errors in the site's log in the last hour. | Umbraco sites with `logs` |

Every site is checked every `Alerts:Interval` (2 minutes by default). A problem is sent when two checks in a row see it, so one slow answer isn't an alert. When it clears, a **resolved** message follows. What's been sent is kept in memory, so after a restart something still wrong is sent again.

Each alert is also written to the portal's log as an `ALERT` line.

## Webhook

```json
"Alerts": {
  "PortalUrl": "https://portal.example.com",
  "Webhook": { "Url": "https://hooks.example.com/portal" }
}
```

Each alert is POSTed as JSON:

```json
{
  "event": "raised",
  "text": "🔴 Live site: down (503)",
  "at": "2026-12-14T09:30:00+00:00",
  "site": { "id": "live", "name": "Live site", "url": "https://example.com" },
  "key": "down",
  "severity": "danger",
  "title": "down (503)",
  "detail": "Service Unavailable",
  "link": "https://portal.example.com/#/site/live"
}
```

`event` is `raised` or `resolved`, and `severity` is `warning` or `danger`. `text` is one line ready to show, which is what Slack and Teams incoming webhooks display.

With `Alerts:Webhook:Secret` set, each request carries `X-Portal-Signature: sha256=<hex>`: the HMAC-SHA256 of the body with the secret. Check it on the receiving end before trusting the body.

A Slack or Teams webhook url is itself a secret: keep it in user secrets or an environment variable, not `appsettings.json`. The portal doesn't write it to the log, and doesn't follow a redirect from it: a 3xx answer counts as a failed send.

## Email

```json
"Alerts": {
  "Email": {
    "Host": "smtp.example.com",
    "Port": 587,
    "Username": "portal",
    "From": "portal@example.com",
    "To": ["ops@example.com"]
  }
}
```

Put `Alerts:Email:Password` in user secrets or an environment variable (`Alerts__Email__Password`), not in `appsettings.json`. The connection uses STARTTLS (`EnableSsl`, on by default); implicit TLS on port 465 isn't supported. For a local SMTP catcher such as Papercut, use `"Host": "localhost", "Port": 25, "EnableSsl": false`.

## Adding a check

A component can add its own check: implement `IAlertCheck` and register it with `services.AddSingleton<IAlertCheck, MyCheck>()`. It returns what's wrong with a site now, each with a key that stays the same while the problem lasts. See [Writing components](extending.md).
