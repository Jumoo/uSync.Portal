# Puts one secret into this portal's user secrets without it touching the command line, so it
# isn't left in your shell history or the process list. You're prompted for the value (typed
# or pasted, not shown), and it goes to `dotnet user-secrets` through stdin.
#
#   ./Set-Secret.ps1 SiteSecrets:my-site
#   ./Set-Secret.ps1 Auth:Providers:github:ClientSecret
#   ./Set-Secret.ps1 Deploy:GitHub:Token
#
# Development only: on a server use environment variables (SiteSecrets__my-site) or Key Vault.
param(
    [Parameter(Mandatory)]
    [string]$Name
)

$secure = Read-Host -AsSecureString -Prompt "Value for $Name"
$value = [System.Net.NetworkCredential]::new('', $secure).Password
if ([string]::IsNullOrEmpty($value)) { throw 'No value given; nothing saved.' }

@{ $Name = $value } | ConvertTo-Json -Compress | dotnet user-secrets set --project $PSScriptRoot | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'dotnet user-secrets set failed' }
Write-Host "Saved $Name to this portal's user secrets (not shown)"
