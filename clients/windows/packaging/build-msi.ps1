<#
.SYNOPSIS
  Build the VoxClick MSI for Windows x64: the CLI client, the GUI app, and the bundled brain.

.DESCRIPTION
  1. cargo build --locked --release of voxclick-windows.
  2. dotnet build of VoxClick Windows GUI (WinUI 3).
  3. A standalone CPython (python-build-standalone "install_only" archive for
     x86_64-pc-windows-msvc), checked against the SHA-256 you pass.
  4. The brain installed into it from this checkout with its exactly pinned
     dependencies, wheels only (pip --only-binary=:all:).
  5. WiX Toolset 5 (pinned) builds out\VoxClick-<version>-x64.msi.

  It builds a file. It does not upload or publish anything. If a signing
  certificate is supplied it signs the MSI with SHA-256 and verifies the
  Authenticode signature; -RequireSignature fails the build without one.

.EXAMPLE
  pwsh clients/windows/packaging/build-msi.ps1 -PythonUrl <archive URL> -PythonSha256 <hex>

.EXAMPLE
  # Prefer the environment variables so the password is not on the command line.
  $env:VOXCLICK_SIGN_PFX = "C:\secure\voxclick.pfx"
  $env:VOXCLICK_SIGN_PFX_PASSWORD = "from-a-secret-store"
  pwsh clients/windows/packaging/build-msi.ps1 -PythonUrl <url> -PythonSha256 <hex> -RequireSignature
#>
param(
  [Parameter(Mandatory = $true)] [string] $PythonUrl,
  [Parameter(Mandatory = $true)] [ValidatePattern('^[0-9a-fA-F]{64}$')] [string] $PythonSha256,
  [string] $Version = "0.2.0",
  [string] $WixVersion = "5.0.2",
  [string] $DotnetVersion = "9.0",
  [string] $SignPfx = $env:VOXCLICK_SIGN_PFX,
  [string] $SignPfxPassword = $env:VOXCLICK_SIGN_PFX_PASSWORD,
  [string] $SignThumbprint = $env:VOXCLICK_SIGN_THUMBPRINT,
  [string] $TimestampUrl = "http://timestamp.digicert.com",
  [switch] $RequireSignature
)

$ErrorActionPreference = "Stop"
Set-StrictMode -Version Latest

$Here = $PSScriptRoot
$Root = (Resolve-Path -LiteralPath (Join-Path $Here "..\..\..")).Path
$Out = Join-Path $Here "out"
$Stage = Join-Path $Out "stage"

if (Test-Path -LiteralPath $Stage) { Remove-Item -LiteralPath $Stage -Recurse -Force }
New-Item -ItemType Directory -Force -Path (Join-Path $Stage "bin"), (Join-Path $Stage "brain"), (Join-Path $Stage "gui") | Out-Null

Write-Host "1/5 CLI client (release)" -ForegroundColor Cyan
# No build-machine paths in the binary: panic locations name the checkout
# and the cargo registry (which holds the user name); map both to neutral names.
$CargoHome = if ($env:CARGO_HOME) { $env:CARGO_HOME } else { Join-Path $HOME ".cargo" }
$PreviousRustFlags = $env:RUSTFLAGS
try {
  $env:RUSTFLAGS = "--remap-path-prefix=$Root=voxclick --remap-path-prefix=$CargoHome=cargo"
  cargo build --locked --release --manifest-path (Join-Path $Root "clients\Cargo.toml") -p voxclick-windows --bin voxclick-windows
  if ($LASTEXITCODE -ne 0) { throw "cargo build failed" }
} finally {
  $env:RUSTFLAGS = $PreviousRustFlags
}
Copy-Item -LiteralPath (Join-Path $Root "clients\target\release\voxclick-windows.exe") -Destination (Join-Path $Stage "bin")

Write-Host "2/5 GUI app (WinUI 3)" -ForegroundColor Cyan
# Build the GUI app
$GuiProject = Join-Path $Root "clients\windows-gui\VoxClick.Windows.csproj"
$GuiBuildOut = Join-Path $Root "clients\windows-gui\bin\Release\net9.0-windows10.0.22621.0\win-x64"
# -LiteralPath matters: a checkout can legitimately live in a directory whose
# name contains [ ] (for example build[2026]), which Test-Path treats as a
# wildcard character class and would silently skip the GUI build.
if (Test-Path -LiteralPath $GuiProject) {
  dotnet restore $GuiProject
  if ($LASTEXITCODE -ne 0) { throw "dotnet restore failed for GUI" }

  # Build to the project's default output path. The copy below reads that same
  # path; passing -o here would stage a second copy and leave this one empty on
  # a clean checkout.
  dotnet build $GuiProject -c Release -r win-x64 --self-contained false
  if ($LASTEXITCODE -ne 0) { throw "dotnet build failed for GUI" }
  if (-not (Test-Path -LiteralPath $GuiBuildOut)) { throw "GUI build produced no output at $GuiBuildOut" }

  # Copy all GUI files into the MSI staging tree.
  Get-ChildItem -LiteralPath $GuiBuildOut -Recurse -File | ForEach-Object {
    $dest = Join-Path (Join-Path $Stage "gui") $_.FullName.Substring($GuiBuildOut.Length + 1)
    $destDir = Split-Path $dest -Parent
    if (-not (Test-Path -LiteralPath $destDir)) { New-Item -ItemType Directory -Force -Path $destDir | Out-Null }
    Copy-Item -LiteralPath $_.FullName -Destination $dest -Force
  }
} else {
  Write-Warning "GUI project not found at $GuiProject, skipping GUI build"
}

Write-Host "3/5 standalone Python, checked" -ForegroundColor Cyan
$Archive = Join-Path $Out "python.tar.gz"
Invoke-WebRequest -Uri $PythonUrl -OutFile $Archive -UseBasicParsing
$Actual = (Get-FileHash -Algorithm SHA256 -LiteralPath $Archive).Hash
if ($Actual -ne $PythonSha256.ToUpperInvariant()) { throw "Python archive SHA-256 is $Actual, expected $PythonSha256" }
tar -xzf $Archive -C (Join-Path $Stage "brain")
if ($LASTEXITCODE -ne 0) { throw "cannot extract the Python archive" }
$Python = Join-Path $Stage "brain\python\python.exe"
if (-not (Test-Path -LiteralPath $Python)) { throw "the archive has no python\python.exe (use an install_only build)" }

Write-Host "4/5 brain and its pinned dependencies (wheels only)" -ForegroundColor Cyan
$PyDir = Join-Path $Stage "brain\python"
& $Python -I -m pip install --disable-pip-version-check --no-cache-dir --no-compile --no-warn-script-location --only-binary=:all: $Root
if ($LASTEXITCODE -ne 0) { throw "pip install of the brain failed" }
# Strip this machine's paths, as the macOS DMG build does:
# - direct_url.json records the checkout this was installed from (file:///...);
# - console-script launchers in Scripts\ embed the build-time python.exe path
#   (the brain runs as `python.exe -m voxclick.cli`, pip as `python -m pip`);
# - byte-code is compiled once here with the stage folder stripped (-s) and a
#   neutral prefix (-p), and unchecked-hash so it stays valid wherever it lands.
#   -B and -f, as the macOS DMG build does: -I ignores PYTHONDONTWRITEBYTECODE,
#   so the modules compileall and its workers import would be cached with full
#   paths first and then skipped as up to date.
Get-ChildItem -LiteralPath (Join-Path $PyDir "Lib\site-packages") -Recurse -Filter "direct_url.json" | Remove-Item -Force
$Scripts = Join-Path $PyDir "Scripts"
if (Test-Path -LiteralPath $Scripts) { Remove-Item -LiteralPath $Scripts -Recurse -Force }
Get-ChildItem -LiteralPath $PyDir -Recurse -Directory -Filter "__pycache__" | Remove-Item -Recurse -Force
& $Python -I -B -m compileall -f -q -j 0 --invalidation-mode unchecked-hash -s $PyDir -p "brain\python" (Join-Path $PyDir "Lib")
if ($LASTEXITCODE -ne 0) { throw "compileall failed" }
& $Python -I -B -c "import voxclick, sys; print('brain', voxclick.__name__, sys.version)"
if ($LASTEXITCODE -ne 0) { throw "the bundled brain does not import" }
Copy-Item -LiteralPath (Join-Path $Here "voxclick-brain.cmd") -Destination $Stage
Copy-Item -LiteralPath (Join-Path $Root "LICENSE") -Destination (Join-Path $Stage "LICENSE.txt")

# Nothing in the package may name the checkout or the stage folder: fail the
# build if any file does. The cargo home (the build user's profile) is checked
# in the files we build ourselves: the client, the brain's own package, its
# dist-info and the launcher. Not in the prebuilt PyPI wheels: their Rust
# extensions (cryptography, pydantic-core, rpds-py) are built by their
# maintainers on GitHub-hosted runners and carry that runner's
# C:\Users\runneradmin\.cargo paths, the same string as this runner's cargo
# home but not this machine.
$Needles = @($Root, $Stage) | ForEach-Object { $_; $_.Replace('\', '/') } | Select-Object -Unique
$CargoNeedles = @($CargoHome) | ForEach-Object { $_; $_.Replace('\', '/') } | Select-Object -Unique
$SitePackages = Join-Path $PyDir "Lib\site-packages"
$Own = @(Get-ChildItem -LiteralPath (Join-Path $Stage "bin") -Recurse -File) +
  @(Get-ChildItem -LiteralPath (Join-Path $Stage "gui") -Recurse -File) +
  @(Get-ChildItem -LiteralPath $SitePackages -Directory | Where-Object { $_.Name -eq "voxclick" -or $_.Name -like "voxclick-*.dist-info" } |
    Get-ChildItem -Recurse -File) +
  @(Get-Item -LiteralPath (Join-Path $Stage "voxclick-brain.cmd"))
if ($Own.Count -lt 3) { throw "the files to check for the cargo home were not found" }
$Hits = @(Get-ChildItem -LiteralPath $Stage -Recurse -File | Select-String -SimpleMatch -Pattern $Needles -List) +
  @($Own | Select-String -SimpleMatch -Pattern $CargoNeedles -List)
if ($Hits) {
  $Hits | ForEach-Object { Write-Host "build path in: $($_.Path)" }
  throw "build-machine paths left in the package (see above)"
}

Write-Host "5/5 MSI (WiX $WixVersion)" -ForegroundColor Cyan
# Keep each pin in its own directory so changing -WixVersion or building
# another release cannot silently reuse the previous wix.exe.
$Tools = Join-Path $Out ("tools\wix-" + [Uri]::EscapeDataString($WixVersion))
if (-not (Test-Path -LiteralPath (Join-Path $Tools "wix.exe"))) {
  dotnet tool install --tool-path $Tools wix --version $WixVersion
  if ($LASTEXITCODE -ne 0) { throw "cannot install WiX $WixVersion" }
}
$Msi = Join-Path $Out "VoxClick-$Version-x64.msi"
& (Join-Path $Tools "wix.exe") build (Join-Path $Here "VoxClick.wxs") -arch x64 -d "Version=$Version" -d "StageDir=$Stage" -o $Msi
if ($LASTEXITCODE -ne 0) { throw "wix build failed" }

$HasSigning = -not [string]::IsNullOrWhiteSpace($SignPfx) -or -not [string]::IsNullOrWhiteSpace($SignThumbprint)
if ($HasSigning) {
  if (-not [string]::IsNullOrWhiteSpace($SignPfx) -and -not [string]::IsNullOrWhiteSpace($SignThumbprint)) {
    throw "pass either -SignPfx or -SignThumbprint, not both"
  }
  if (-not [string]::IsNullOrWhiteSpace($SignPfx) -and -not (Test-Path -LiteralPath $SignPfx)) {
    throw "signing certificate not found: $SignPfx"
  }
  $SignToolCmd = Get-Command "signtool.exe" -ErrorAction SilentlyContinue
  $SignTool = if ($SignToolCmd) { $SignToolCmd.Source } else { $null }
  if (-not $SignTool) {
    $Kits = Join-Path ${env:ProgramFiles(x86)} "Windows Kits\10\bin"
    if (Test-Path -LiteralPath $Kits) {
      $SignTool = Get-ChildItem -LiteralPath $Kits -Recurse -Filter "signtool.exe" -ErrorAction SilentlyContinue |
        Where-Object { $_.FullName -match '\\x64\\signtool\.exe$' } |
        Sort-Object FullName -Descending | Select-Object -First 1 -ExpandProperty FullName
    }
  }
  if (-not $SignTool) { throw "signtool.exe not found; install the Windows SDK or add signtool to PATH" }

  $SignArgs = @("sign", "/fd", "SHA256", "/tr", $TimestampUrl, "/td", "SHA256")
  if (-not [string]::IsNullOrWhiteSpace($SignPfx)) {
    $SignArgs += @("/f", $SignPfx)
    if (-not [string]::IsNullOrWhiteSpace($SignPfxPassword)) { $SignArgs += @("/p", $SignPfxPassword) }
  } else {
    $SignArgs += @("/sha1", $SignThumbprint)
  }
  $SignArgs += $Msi
  & $SignTool @SignArgs
  if ($LASTEXITCODE -ne 0) { throw "signtool failed with exit code $LASTEXITCODE" }
  $Signature = Get-AuthenticodeSignature -LiteralPath $Msi
  if ($Signature.Status -ne "Valid") {
    throw "MSI signature is not valid: $($Signature.Status) $($Signature.StatusMessage)"
  }
  Write-Host "signed by $($Signature.SignerCertificate.Subject)" -ForegroundColor Green
} elseif ($RequireSignature) {
  throw "-RequireSignature was set but no signing certificate was provided (VOXCLICK_SIGN_PFX or VOXCLICK_SIGN_THUMBPRINT)"
}

$Hash = (Get-FileHash -Algorithm SHA256 -LiteralPath $Msi).Hash
Write-Host "built $Msi" -ForegroundColor Green
Write-Host "sha256 $Hash" -ForegroundColor Green
if ($HasSigning) {
  Write-Host "Signed MSI is ready to publish: $Msi" -ForegroundColor Green
} else {
  Write-Host "Not signed and not published. Install for a test with: msiexec /i `"$Msi`"" -ForegroundColor Yellow
}