[CmdletBinding(SupportsShouldProcess)]
param(
    [string]$RevitInstallDir = 'C:\Program Files\Autodesk\Revit 2024'
)
$ErrorActionPreference = 'Stop'
$dll = Join-Path $PSScriptRoot 'Bcfier.OpenBim.Revit2024.dll'
$checksum = Join-Path $PSScriptRoot 'Bcfier.OpenBim.Revit2024.dll.sha256'
if (-not (Test-Path -LiteralPath $dll -PathType Leaf) -or -not (Test-Path -LiteralPath $checksum -PathType Leaf)) {
    throw 'Extract the complete GitHub Actions preview artifact before running this script.'
}
$expected = (Get-Content -LiteralPath $checksum -Raw).Trim()
if ($expected -notmatch '^[0-9A-Fa-f]{64}$' -or (Get-FileHash -LiteralPath $dll -Algorithm SHA256).Hash -ne $expected) {
    throw 'Preview DLL checksum does not match; download the original artifact again.'
}
foreach ($name in @('RevitAPI.dll', 'RevitAPIUI.dll', 'RevitAPIIFC.dll')) {
    if (-not (Test-Path -LiteralPath (Join-Path $RevitInstallDir $name) -PathType Leaf)) {
        throw 'Revit 2024 API DLLs not found. Specify -RevitInstallDir.'
    }
}
if (Get-Process Revit -ErrorAction SilentlyContinue) { throw 'Close Revit before installing/updating the connector.' }
$installDir = Join-Path $env:LOCALAPPDATA 'BCFier\OpenBimSuite\Revit2024'
$addinDir = Join-Path $env:APPDATA 'Autodesk\Revit\Addins\2024'
if (-not $PSCmdlet.ShouldProcess($addinDir, 'Install the downloaded BCFier Open BIM Suite preview for the current user only')) { return }
New-Item -ItemType Directory -Force -Path $installDir, $addinDir | Out-Null
$destination = Join-Path $installDir 'Bcfier.OpenBim.Revit2024.dll'
Copy-Item -LiteralPath $dll -Destination $destination -Force
# Only unblock this explicitly selected, checksum-verified preview DLL, not the download folder.
Unblock-File -LiteralPath $destination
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
$addin = Join-Path $addinDir 'Bcfier.OpenBim.Revit2024.addin'
$manifest | Set-Content -LiteralPath $addin -Encoding UTF8
Write-Host "Installed $addin"
Write-Host "Start Revit 2024; see Add-Ins > Open BIM Suite."
