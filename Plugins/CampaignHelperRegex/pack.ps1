# Builds a ready-to-copy plugin folder in dist\.
# Usage: powershell -ExecutionPolicy Bypass -File pack.ps1

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$dist = Join-Path $root 'dist\CampaignHelperRegex'

Write-Host 'building...'
dotnet build (Join-Path $root 'CampaignHelperRegex.csproj') -c Release -v q | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'build failed' }

$out = Join-Path $root '..\..\GameHelper\bin\Release\net10.0-windows\win-x64\Plugins\CampaignHelperRegex'
if (-not (Test-Path $out)) { throw "build output not found: $out" }

if (Test-Path $dist) { Remove-Item $dist -Recurse -Force }
New-Item -ItemType Directory -Path $dist | Out-Null
Copy-Item (Join-Path $out 'CampaignHelperRegex.dll') $dist
Copy-Item (Join-Path $root 'README.md') $dist

Write-Host "ready: $dist"
Get-ChildItem $dist | Select-Object Name, Length | Format-Table -AutoSize
