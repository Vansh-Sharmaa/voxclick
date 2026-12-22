#Requires -Version 5.1
<#
.SYNOPSIS
  One-click Windows installer for VoxClick: downloads or uses a local MSI,
  verifies its SHA-256 (and optionally its signature), then runs msiexec.

.DESCRIPTION
  The hash is mandatory for a download. Pass -Sha256 (or VOXCLICK_MSI_SHA256),
  or place a sidecar file named <msi>.sha256 next to a local MSI. A bad or
  missing hash stops before anything is installed. Safe to run again: msiexec
  repairs/upgrades the per-machine install in place.

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File install.ps1
  powershell -ExecutionPolicy Bypass -File install.ps1 -Path .\VoxClick-0.2.0-x64.msi -Sha256 <hex>
#>
param(
  [string] $Path = "",
  [string] $Url = $(if ($env:VOXCLICK_MSI_URL) { $env:VOXCLICK_MSI_URL } else { "https://github.com/Vansh-Sharmaa/voxclick/releases/latest/download/VoxClick-windows-x64.msi" }),
  [string] $Sha256 = $env:VOXCLICK_MSI_SHA256,
  [string] $InstallDir = "",
  [switch] $Silent,
  [switch] $RequireSignature,
  [switch] $NoLaunch
)

$ErrorActionPreference = "Stop"
Set-StrictMode -Version Latest

if ($env:OS -ne "Windows_NT") {
  throw "install.ps1 is for Windows. Use install.sh on macOS or Linux."
}

function Read-ExpectedHash {
  param([string] $MsiPath, [string] $Given)
  if (-not [string]::IsNullOrWhiteSpace($Given)) { return $Given.Trim() }
  foreach ($Sidecar in @("$MsiPath.sha256", (Join-Path (Split-Path -Parent $MsiPath) "SHA256SUMS"))) {
    if (-not (Test-Path -LiteralPath $Sidecar -PathType Leaf)) { continue }
    $FileName = Split-Path -Leaf $MsiPath
    foreach ($Line in Get-Content -LiteralPath $Sidecar) {
      $Parts = $Line.Trim() -split '\s+'
      if ($Parts.Count -ge 2 -and $Parts[1].TrimStart('*') -eq $FileName -and $Parts[0] -match '^[0-9a-fA-F]{64}$') {
        return $Parts[0]
      }
      if ($Sidecar -like "*.sha256" -and $Parts.Count -ge 1 -and $Parts[0] -match '^[0-9a-fA-F]{64}$') {
        return $Parts[0]
      }
    }
  }
  return ""
}

$WorkDir = Join-Path ([IO.Path]::GetTempPath()) ("voxclick-install-" + [Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Force -Path $WorkDir | Out-Null
$Downloaded = $false
$MsiPath = $Path
try {
  if ([string]::IsNullOrWhiteSpace($MsiPath)) {
    if ([string]::IsNullOrWhiteSpace($Url)) { throw "no MSI URL and no -Path given" }
    $MsiPath = Join-Path $WorkDir "VoxClick-windows-x64.msi"
    Write-Host "Downloading $Url"
    Invoke-WebRequest -Uri $Url -OutFile $MsiPath -UseBasicParsing
    $Downloaded = $true
  }
  if (-not (Test-Path -LiteralPath $MsiPath -PathType Leaf)) { throw "MSI not found: $MsiPath" }
  $MsiPath = (Resolve-Path -LiteralPath $MsiPath).Path

  $Expected = Read-ExpectedHash -MsiPath $MsiPath -Given $Sha256
  if ([string]::IsNullOrWhiteSpace($Expected)) {
    throw "no SHA-256 available for $MsiPath; pass -Sha256 or set VOXCLICK_MSI_SHA256. Nothing was installed."
  }
  if ($Expected -notmatch '^[0-9a-fA-F]{64}$') {
    throw "SHA-256 must be 64 hex characters. Nothing was installed."
  }
  $Actual = (Get-FileHash -Algorithm SHA256 -LiteralPath $MsiPath).Hash
  if ($Actual -ne $Expected.ToUpperInvariant()) {
    throw "checksum mismatch: got $Actual, expected $($Expected.ToUpperInvariant()). Nothing was installed."
  }
  Write-Host "Checksum OK"

  $Signature = Get-AuthenticodeSignature -LiteralPath $MsiPath
  if ($Signature.Status -ne "Valid") {
    if ($RequireSignature) {
      throw "MSI is not validly signed: $($Signature.Status) $($Signature.StatusMessage). Nothing was installed."
    }
    Write-Warning "MSI signature is $($Signature.Status); continuing (use -RequireSignature to require a valid signature)"
  } else {
    Write-Host "Signed by $($Signature.SignerCertificate.Subject)"
  }

  if ($NoLaunch) {
    Write-Host "Verified $MsiPath (install not launched)"
    return
  }
  $Log = Join-Path ([IO.Path]::GetTempPath()) ("voxclick-install-" + [Guid]::NewGuid().ToString("N") + ".log")
  $MsiArgs = @("/i", "`"$MsiPath`"", "/norestart", "/L*v", "`"$Log`"")
  if ($Silent) { $MsiArgs += "/qn" } else { $MsiArgs += "/passive" }
  if (-not [string]::IsNullOrWhiteSpace($InstallDir)) {
    $MsiArgs += "INSTALLFOLDER=`"$InstallDir`""
  }
  Write-Host "Installing VoxClick..."
  $Proc = Start-Process -FilePath "msiexec.exe" -ArgumentList $MsiArgs -Wait -PassThru
  if ($Proc.ExitCode -notin @(0, 3010)) {
    throw "msiexec failed with exit code $($Proc.ExitCode); see $Log"
  }
  if ($Proc.ExitCode -eq 3010) {
    Write-Host "VoxClick installed. Windows needs a restart to finish." -ForegroundColor Yellow
  } else {
    Write-Host "VoxClick installed." -ForegroundColor Green
  }
  Remove-Item -LiteralPath $Log -Force -ErrorAction SilentlyContinue
} finally {
  if (Test-Path -LiteralPath $WorkDir) { Remove-Item -LiteralPath $WorkDir -Recurse -Force -ErrorAction SilentlyContinue }
}
