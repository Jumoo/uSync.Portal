# Packs every uSync.Portal package, the template included, into artifacts/nupkg: a local folder
# feed for testing. Nothing is published. Each run gets its own prerelease version
# (0.1.0-local.<timestamp>), so a test site never picks up a stale package from the NuGet cache.
#
#   pwsh scripts/Pack-Local.ps1                     # 0.1.0-local.yyyyMMddHHmm
#   pwsh scripts/Pack-Local.ps1 -Suffix local.1     # 0.1.0-local.1
#
# Then: dotnet new install artifacts/nupkg/uSync.Portal.Templates.<version>.nupkg
param(
    [string]$Suffix = "local.$(Get-Date -Format 'yyyyMMddHHmm')",
    [string]$Output = (Join-Path $PSScriptRoot '..' 'artifacts' 'nupkg')
)

$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..')

dotnet pack (Join-Path $root 'uSync.Portal.slnx') -c Release -o $Output --version-suffix $Suffix
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$prefix = ([xml](Get-Content (Join-Path $root 'Version.props'))).Project.PropertyGroup.VersionPrefix
Write-Host ''
Write-Host "Packed $prefix-$Suffix into $(Resolve-Path $Output)"
