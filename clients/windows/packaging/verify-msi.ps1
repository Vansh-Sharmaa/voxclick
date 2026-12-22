#Requires -Version 5.1
<#
.SYNOPSIS
  Verify a VoxClick MSI's SHA-256 and, when required, its Authenticode signature.

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File clients\windows\packaging\verify-msi.ps1 -Path out\VoxClick-0.2.0-x64.msi -Sha256 <hex>
#>
param(
  [Parameter(Mandatory = $true)] [string] $Path,
  [string] $Sha256 = "",
  [switch] $RequireSigned
)

$ErrorActionPreference = "Stop"
Set-StrictMode -Version Latest

if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) {
  throw "MSI not found: $Path"
}
$Msi = (Resolve-Path -LiteralPath $Path).Path

if (-not [string]::IsNullOrWhiteSpace($Sha256)) {
  $Expected = $Sha256.Trim()
  if ($Expected -notmatch '^[0-9a-fA-F]{64}$') {
    throw "-Sha256 must be 64 hex characters"
  }
  $Actual = (Get-FileHash -Algorithm SHA256 -LiteralPath $Msi).Hash
  if ($Actual -ne $Expected.ToUpperInvariant()) {
    throw "checksum mismatch: got $Actual, expected $($Expected.ToUpperInvariant())"
  }
  Write-Host "sha256 OK: $Actual"
} else {
  Write-Host "sha256 not supplied; skipping checksum check"
}

$Signature = Get-AuthenticodeSignature -LiteralPath $Msi
if ($Signature.Status -ne "Valid") {
  if ($RequireSigned) {
    throw "MSI is not validly signed: $($Signature.Status) $($Signature.StatusMessage)"
  }
  Write-Warning "MSI signature is $($Signature.Status) (use -RequireSigned to fail on this)"
} else {
  Write-Host "signature Valid: $($Signature.SignerCertificate.Subject)"
}
