$ErrorActionPreference = 'Stop'
$fake = Join-Path $PSScriptRoot 'OpenBimConnector.FakeMcp\OpenBimConnector.FakeMcp.csproj'
$test = Join-Path $PSScriptRoot 'OpenBimConnector.ProtocolSmoke\OpenBimConnector.ProtocolSmoke.csproj'
& dotnet build $fake -c Release
if ($LASTEXITCODE -ne 0) { throw 'Fake MCP build failed.' }
& dotnet build $test -c Release
if ($LASTEXITCODE -ne 0) { throw 'Protocol test build failed.' }
$fakeExe = Join-Path $PSScriptRoot 'OpenBimConnector.FakeMcp\bin\Release\net48\open-3d-viewer-mcp.exe'
$testExe = Join-Path $PSScriptRoot 'OpenBimConnector.ProtocolSmoke\bin\Release\net48\OpenBimConnector.ProtocolSmoke.exe'
& $testExe $fakeExe
if ($LASTEXITCODE -ne 0) { throw 'Protocol smoke test failed.' }
