#Requires -Version 7

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path $PSScriptRoot -Parent

& dotnet build (Join-Path $repoRoot 'HopperWire.sln') --configuration Release
if ($LASTEXITCODE -ne 0) { throw "Solution build failed with exit code $LASTEXITCODE." }

& dotnet run --project (Join-Path $repoRoot 'tests/WireLayoutRules.Tests.csproj') --configuration Release --no-build
if ($LASTEXITCODE -ne 0) { throw "Wire checks failed with exit code $LASTEXITCODE." }
