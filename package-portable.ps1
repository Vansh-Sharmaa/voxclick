# Builds VoxClick (Release, win-x64) and packages dist\VoxClick-Windows-Portable.zip
$ErrorActionPreference = "Stop"

$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$env:DOTNET_ROOT = "$env:USERPROFILE\.dotnet"
$env:PATH = "$env:USERPROFILE\.dotnet;$env:PATH"

$proj = Join-Path $root "clients\windows-gui\VoxClick.Windows.csproj"
$outDir = Join-Path $root "clients\windows-gui\bin\Release\net9.0-windows10.0.22621.0\win-x64"
$distDir = Join-Path $root "dist"
$zipPath = Join-Path $distDir "VoxClick-Windows-Portable.zip"

Write-Host "Building VoxClick (Release, win-x64)..." -ForegroundColor Cyan
dotnet build $proj -c Release -r win-x64 --no-restore
if ($LASTEXITCODE -ne 0) { throw "Build failed with exit code $LASTEXITCODE" }

if (-not (Test-Path $distDir)) { New-Item -ItemType Directory -Path $distDir | Out-Null }
if (Test-Path $zipPath) { Remove-Item $zipPath -Force }

Write-Host "Packaging $zipPath ..." -ForegroundColor Cyan
Compress-Archive -Path "$outDir\*" -DestinationPath $zipPath -CompressionLevel Optimal
Write-Host "Done! Portable package created at: $zipPath" -ForegroundColor Green
