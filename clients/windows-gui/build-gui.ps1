<#
.SYNOPSIS
  Build the Freefall Windows GUI application.

.DESCRIPTION
  Builds the WinUI 3 desktop application for Windows x64.
  Requires .NET 9 SDK and Windows App SDK 1.7+.

.EXAMPLE
  pwsh clients/windows-gui/build-gui.ps1 -Configuration Release
#>
param(
  [string] $Configuration = "Release",
  [string] $OutputPath = "bin",
  [switch] $SelfContained = $false,
  [switch] $PublishSingleFile = $false
)

$ErrorActionPreference = "Stop"
Set-StrictMode -Version Latest

$Here = $PSScriptRoot
$ProjectFile = Join-Path $Here "Freefall.Windows.csproj"
$OutDir = Join-Path $Here $OutputPath

Write-Host "Building Freefall Windows GUI ($Configuration)..." -ForegroundColor Cyan

if (-not (Test-Path $ProjectFile)) {
    throw "Project file not found: $ProjectFile"
}

# Check for .NET 9 SDK
$dotnetVersion = dotnet --version 2>$null
if (-not $dotnetVersion -or !$dotnetVersion.StartsWith("9.")) {
    Write-Warning "This project requires .NET 9 SDK. Found: $dotnetVersion"
}

# Restore
Write-Host "Restoring packages..." -ForegroundColor Yellow
dotnet restore $ProjectFile
if ($LASTEXITCODE -ne 0) { throw "dotnet restore failed" }

# Build
Write-Host "Building..." -ForegroundColor Yellow
$buildArgs = @(
    "build",
    $ProjectFile,
    "-c", $Configuration,
    "-o", $OutDir,
    "--no-restore"
)
if ($SelfContained) {
    $buildArgs += "-r", "win-x64", "--self-contained", "true"
}
if ($PublishSingleFile) {
    $buildArgs += "-p:PublishSingleFile=true"
}

dotnet @buildArgs
if ($LASTEXITCODE -ne 0) { throw "dotnet build failed" }

Write-Host "Build successful!" -ForegroundColor Green
Write-Host "Output: $OutDir" -ForegroundColor Cyan

# List output files
Get-ChildItem -Path $OutDir -Recurse -File | Select-Object Name, FullName, Length | Format-Table -AutoSize