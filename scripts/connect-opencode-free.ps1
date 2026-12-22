$ErrorActionPreference = "Stop"
$regPath = "HKCU:\Software\VoxClick"
if (!(Test-Path $regPath)) { New-Item -Path $regPath -Force | Out-Null }
$provider = "OpenCode Zen"
$model = "mimo-v2.6-flash-free"
$baseUrl = "https://opencode.ai/inference/openai/v1"
Set-ItemProperty -Path $regPath -Name "provider" -Value $provider
Set-ItemProperty -Path $regPath -Name "model" -Value $model
Set-ItemProperty -Path $regPath -Name "baseUrl" -Value $baseUrl
Write-Host "Saved OpenCode Zen settings (provider=$provider, model=$model, baseUrl=$baseUrl)."
Write-Host "External clients need an OPENCODE_API_KEY; free-tier chat models only work inside the OpenCode app."
Write-Host "Save your Go/paid API key in VoxClick Settings > Connection, then use Test API there."

# Try to switch the running brain live (no restart needed).
$controlDir = Join-Path $env:USERPROFILE ".voxclick"
$switched = $false
if (Test-Path $controlDir) {
  Get-ChildItem $controlDir -Filter "control-*.json" -ErrorAction SilentlyContinue | ForEach-Object {
    if ($switched) { return }
    try {
      $c = Get-Content $_.FullName -Raw | ConvertFrom-Json
      $req = @{ token = $c.token; op = "set_provider"; provider = "opencode:$model"; base_url = $baseUrl } | ConvertTo-Json -Compress
      $client = New-Object System.Net.Sockets.TcpClient("127.0.0.1", [int]$c.port)
      try {
        $stream = $client.GetStream()
        $bytes = [System.Text.Encoding]::UTF8.GetBytes($req + "`n")
        $stream.Write($bytes, 0, $bytes.Length)
        $stream.Flush()
        $reader = New-Object System.IO.StreamReader($stream)
        $reply = $reader.ReadLine()
        Write-Host "Running brain response: $reply"
        $switched = $true
      } finally { $client.Close() }
    } catch {
      # stale control file; try next
    }
  }
}
if (-not $switched) {
  Write-Host "Brain not running/live-switched. Restart VoxClick to apply, or use Test API in Settings > Connection."
}
Write-Host "Done. OpenCode Zen configured (endpoint $baseUrl, model $model). A working OPENCODE_API_KEY is required."
