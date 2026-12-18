[CmdletBinding(SupportsShouldProcess)]
param(
    [string]$RevitInstallDir = 'C:\Program Files\Autodesk\Revit 2024',
    [switch]$BuildOnly
)
$ErrorActionPreference = 'Stop'
if (-not (Test-Path -LiteralPath (Join-Path $RevitInstallDir 'RevitAPI.dll'))) {
    throw 'Revit 2024 API DLL not found. Specify -RevitInstallDir.'
}
$project = Join-Path $PSScriptRoot 'Bcfier.OpenBim.Revit2024.csproj'
if (-not $PSCmdlet.ShouldProcess($project, 'Build Revit 2024 connector')) { return }
& dotnet build $project -c Release "-p:RevitInstallDir=$RevitInstallDir"
if ($LASTEXITCODE -ne 0) { throw 'Build failed; nothing installed.' }
if ($BuildOnly) { return }
$built = Join-Path $PSScriptRoot 'bin\Release\net48\Bcfier.OpenBim.Revit2024.dll'
if (-not (Test-Path -LiteralPath $built)) { throw 'Compiled DLL missing.' }
if (Get-Process Revit -ErrorAction SilentlyContinue) { throw 'Close Revit before installing/updating the connector.' }
$installDir = Join-Path $env:LOCALAPPDATA 'BCFier\OpenBimSuite\Revit2024'
$addinDir = Join-Path $env:APPDATA 'Autodesk\Revit\Addins\2024'
if (-not $PSCmdlet.ShouldProcess($addinDir, 'Install connector for current user only')) { return }
New-Item -ItemType Directory -Force -Path $installDir, $addinDir | Out-Null
$destination = Join-Path $installDir 'Bcfier.OpenBim.Revit2024.dll'
Copy-Item -LiteralPath $built -Destination $destination -Force
$escaped = [System.Security.SecurityElement]::Escape($destination)
$manifest = @"
<?xml version="1.0" encoding="utf-8"?>
<RevitAddIns>
  <AddIn Type="Application">
    <Name>BCFier Open BIM Suite Connector (Preview)</Name>
    <Assembly>$escaped</Assembly>
    <AddInId>8EDE7546-11EA-4669-819B-BE843D3A6132</AddInId>
    <FullClassName>Bcfier.OpenBim.Revit2024.App</FullClassName>
    <VendorId>BCFR</VendorId>
    <VendorDescription>BCFier Open BIM Suite integration</VendorDescription>
  </AddIn>
</RevitAddIns>
"@
$path = Join-Path $addinDir 'Bcfier.OpenBim.Revit2024.addin'
$manifest | Set-Content -LiteralPath $path -Encoding UTF8
Write-Host "Installed $path"
Write-Host "Start Revit 2024; see Add-Ins > Open BIM Suite."
