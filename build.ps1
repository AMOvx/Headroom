# Builds dist\HeadroomSetup.exe: one self-contained file that is both the installer and the app.
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
python tools\make_logo.py
dotnet publish src\Headroom\Headroom.csproj -c Release -o build\publish
New-Item -ItemType Directory -Force dist | Out-Null
Copy-Item build\publish\Headroom.exe dist\HeadroomSetup.exe -Force
$mb = [math]::Round((Get-Item dist\HeadroomSetup.exe).Length / 1MB, 1)
Write-Host "dist\HeadroomSetup.exe  ($mb MB)" -ForegroundColor Green
