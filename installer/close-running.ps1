# ShuneLikhi installer helper (v2.5.2): close the running app and ONLY
# its own WebView2 child processes so runtime DLLs (ffmpeg.dll,
# dxcompiler.dll, ...) are unlocked before the installer writes files.
# The user's Edge browser and other apps' WebView2 processes are never
# touched: msedgewebview2.exe is matched strictly by executable path
# under "<InstallDir>\WebView2Runtime".
# Exit 0 = files unlocked, exit 2 = still locked.
param([Parameter(Mandatory = $true)][string]$InstallDir)

$ErrorActionPreference = 'SilentlyContinue'
$installRoot = $InstallDir.TrimEnd('\')
$runtimeRoot = Join-Path $installRoot 'WebView2Runtime'

function Test-UnderPath([string]$path, [string]$root) {
    if (-not $path) { return $false }
    return $path.StartsWith($root + '\', [StringComparison]::OrdinalIgnoreCase)
}

function Get-TargetProcesses {
    Get-Process -Name 'ShuneLikhi', 'msedgewebview2' -ErrorAction SilentlyContinue |
        Where-Object {
            $_.ProcessName -eq 'ShuneLikhi' -or
            (Test-UnderPath $_.Path $runtimeRoot)
        }
}

# 1) Graceful close first: ask ShuneLikhi windows to close, wait a bit.
foreach ($p in Get-TargetProcesses) {
    if ($p.ProcessName -eq 'ShuneLikhi') { [void]$p.CloseMainWindow() }
}
for ($i = 0; $i -lt 10; $i++) {
    if (-not (Get-TargetProcesses)) { break }
    Start-Sleep -Milliseconds 300
}

# 2) Force-stop whatever matching processes remain (tray app has no
#    main window to close; WebView2 children can outlive the parent).
foreach ($p in Get-TargetProcesses) {
    Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue
}

# 3) Wait/retry until the files the installer must overwrite are
#    actually unlocked (process exit can lag DLL release).
$checkFiles = @(
    (Join-Path $installRoot 'ShuneLikhi.exe'),
    (Join-Path $runtimeRoot 'ffmpeg.dll'),
    (Join-Path $runtimeRoot 'dxcompiler.dll'),
    (Join-Path $runtimeRoot 'msedgewebview2.exe')
)
for ($attempt = 0; $attempt -lt 20; $attempt++) {
    $locked = $false
    foreach ($file in $checkFiles) {
        if (Test-Path -LiteralPath $file) {
            try {
                $stream = [IO.File]::Open($file, 'Open', 'ReadWrite', 'None')
                $stream.Dispose()
            } catch {
                $locked = $true
            }
        }
    }
    if (-not $locked -and -not (Get-TargetProcesses)) { exit 0 }
    # A matching process may have respawned; stop it and retry.
    foreach ($p in Get-TargetProcesses) {
        Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue
    }
    Start-Sleep -Milliseconds 500
}
exit 2
