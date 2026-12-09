# Puts the client secrets of your local test sites into the dev host's user secrets
# (SiteSecrets:<site id>), read from each site's own git-ignored .env file
# (UMBRACO_CLIENT_SECRET=...). Which file belongs to which site comes from
# server/local-secrets.json, which is git-ignored too:
#
#   { "my-site": "C:/path/to/MySite/.env" }
#
# Sites whose file doesn't exist yet are skipped. Secrets go through stdin, never the command
# line, and are never printed. Dev only.
param(
    [string]$Map = (Join-Path $PSScriptRoot '..' 'server' 'local-secrets.json')
)

$ErrorActionPreference = 'Stop'

if (-not (Test-Path -LiteralPath $Map)) {
    throw "No $Map. Create it with each site id and the path to its .env file (see this script's header)."
}

$sites = Get-Content -LiteralPath $Map -Raw | ConvertFrom-Json -AsHashtable

$secrets = [ordered]@{}
foreach ($site in $sites.Keys) {
    $path = $sites[$site]
    if (-not (Test-Path -LiteralPath $path)) {
        Write-Host "  skipped $site (no $path yet)"
        continue
    }
    $line = Get-Content -LiteralPath $path | Where-Object { $_ -like 'UMBRACO_CLIENT_SECRET=*' } | Select-Object -First 1
    if (-not $line) {
        Write-Host "  skipped $site (no UMBRACO_CLIENT_SECRET in $path)"
        continue
    }
    $secrets["SiteSecrets:$site"] = $line.Substring('UMBRACO_CLIENT_SECRET='.Length)
}

if ($secrets.Count -eq 0) { throw 'No site secrets found.' }

$project = Join-Path $PSScriptRoot '..' 'server'
$secrets | ConvertTo-Json | dotnet user-secrets set --project $project | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'dotnet user-secrets set failed' }
Write-Host "Saved $($secrets.Count) site secrets to the dev host's user secrets (not shown)"
