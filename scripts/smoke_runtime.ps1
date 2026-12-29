param(
    [string]$Exe = "",
    [int]$TimeoutSeconds = 25,
    [switch]$KeepOpen
)

# Runtime smoke check for the Windows host. Launches VoxClick, verifies the
# startup and notch UI-paint latency traces land in startup-error.log, then
# prints the manual checklist for the workspace/artifact/result-card flow.

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot

if (-not $Exe) {
    $candidates = @(
        "clients\windows-gui\bin\Release\net9.0-windows10.0.22621.0\win-x64\VoxClick.exe",
        "clients\windows-gui\bin\Debug\net9.0-windows10.0.22621.0\win-x64\VoxClick.exe"
    ) | ForEach-Object { Join-Path $root $_ } | Where-Object { Test-Path $_ } |
        Sort-Object { (Get-Item $_).LastWriteTime } -Descending
    $Exe = $candidates | Select-Object -First 1
}
if (-not $Exe -or -not (Test-Path $Exe)) {
    Write-Host "VoxClick.exe not found. Build it first:" -ForegroundColor Red
    Write-Host "  dotnet build clients\windows-gui\VoxClick.Windows.csproj -c Release -r win-x64"
    exit 2
}

$existing = Get-Process -Name VoxClick -ErrorAction SilentlyContinue
if ($existing) {
    $pids = ($existing | ForEach-Object { $_.Id }) -join ", "
    Write-Host "FAIL: VoxClick is already running (PID $pids). Close it before running the smoke check." -ForegroundColor Red
    exit 2
}

$dataDir = if ($env:VOXCLICK_DATA_DIR) { $env:VOXCLICK_DATA_DIR } else { Join-Path $HOME ".voxclick" }
$log = Join-Path $env:LOCALAPPDATA "VoxClick\startup-error.log"
$offset = if (Test-Path $log) { (Get-Item $log).Length } else { 0 }

function Read-NewLog([string]$path, [long]$from) {
    if (-not (Test-Path $path)) { return "" }
    $stream = [System.IO.File]::Open($path, [System.IO.FileMode]::Open, [System.IO.FileAccess]::Read, [System.IO.FileShare]::ReadWrite)
    try {
        if ($from -gt $stream.Length) { $from = 0 }
        [void]$stream.Seek($from, [System.IO.SeekOrigin]::Begin)
        $reader = New-Object System.IO.StreamReader($stream)
        return $reader.ReadToEnd()
    } finally {
        $stream.Dispose()
    }
}

$env:VOXCLICK_SKIP = "onboarding"
Write-Host "Launching $Exe ..."
$proc = Start-Process -FilePath $Exe -PassThru

$sawStartup = $false
$sawPaint = $false
$deadline = (Get-Date).AddSeconds($TimeoutSeconds)
try {
    while ((Get-Date) -lt $deadline -and -not $proc.HasExited) {
        $fresh = Read-NewLog $log $offset
        if ($fresh -match "(?s)latency startup\r?\n[^\r\n]*total\s+[0-9.]+\s*ms") { $sawStartup = $true }
        if ($fresh -match "(?s)latency notch-paint\r?\n[^\r\n]*total\s+[0-9.]+\s*ms") { $sawPaint = $true }
        if ($sawStartup -and $sawPaint) { break }
        Start-Sleep -Milliseconds 300
    }

    if ($proc.HasExited) {
        Write-Host "FAIL: VoxClick exited early with code $($proc.ExitCode). See $log" -ForegroundColor Red
        exit 1
    }
    if (-not $sawStartup) { Write-Host "FAIL: no startup latency trace in $log" -ForegroundColor Red; exit 1 }
    if (-not $sawPaint) { Write-Host "FAIL: no notch UI-paint latency trace in $log" -ForegroundColor Red; exit 1 }

    Write-Host "PASS: app is running, startup and notch-paint traces recorded." -ForegroundColor Green
    Write-Host "Data dir: $dataDir"
    Write-Host ""
    Write-Host "Manual checklist (use the notch):"
    Write-Host "  1. Type 'open workspace' and press Enter. The Workspace window opens."
    Write-Host "  2. Ask it to create a markdown note and an .xlsx sheet (e.g. 'create a sales.xlsx with 3 rows')."
    Write-Host "  3. Confirm the result card and artifact buttons appear, and each artifact opens in the Workspace viewer."
    Write-Host "  4. Run 'VoxClick perf' to confirm the turns/tools/job completion budgets stay green."
} finally {
    if (-not $KeepOpen) {
        try { if (-not $proc.HasExited) { Stop-Process -Id $proc.Id -Force } } catch { }
    } else {
        Write-Host "Leaving VoxClick running (PID $($proc.Id))."
    }
}
