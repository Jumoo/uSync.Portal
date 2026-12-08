# Puts the client secrets of the local test sites into the dashboard's user secrets
# (SiteSecrets:<site id>), read from each site's git-ignored .env file. Sites that don't
# exist yet are skipped. Secrets go through stdin, never the command line, and are never
# printed. Dev only.
param(
    [string]$TestingRoot = 'C:\Source\Testing\v17'
)

$sites = [ordered]@{
    'source'           = 'UmbDashboard\Source\.env'
    'target'           = 'UmbDashboard\Target\.env'
    'deploytest-dev'   = 'DeployTest\.env'
    'deploytest-stage' = 'DeployTestServers\stage\.env'
    'deploytest-live'  = 'DeployTestServers\live\.env'
}

$secrets = [ordered]@{}
foreach ($site in $sites.Keys) {
    $path = Join-Path $TestingRoot $sites[$site]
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

$project = Join-Path $PSScriptRoot '..\server'
$secrets | ConvertTo-Json | dotnet user-secrets set --project $project | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'dotnet user-secrets set failed' }
Write-Host "Saved $($secrets.Count) site secrets to the dashboard's user secrets (not shown)"
