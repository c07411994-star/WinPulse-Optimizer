# 實際執行 WinPulse，驗證背景自動更新。只供拋棄式 CI 環境使用：會下載目前的正式版並結束所有 WinPulse 程序。
param([Parameter(Mandatory)][string]$OldBuild, [Parameter(Mandatory)][string]$NewBuild)
$ErrorActionPreference = 'Stop'
$script:failed = 0
$root = Join-Path $env:RUNNER_TEMP 'wp-e2e'

function Procs { @(Get-CimInstance Win32_Process -Filter "Name='WinPulseOptimizer.exe'") }
function VersionOf($exe) { (Get-Item $exe).VersionInfo.FileVersion }
function StopAll { Get-Process WinPulseOptimizer -ErrorAction SilentlyContinue | Stop-Process -Force; Start-Sleep 1 }
function WaitFor($seconds, [scriptblock]$condition) {
    for ($i = 0; $i -lt $seconds; $i++) { if (& $condition) { return $true }; Start-Sleep 1 }
    return $false
}
function Check($name, $ok) {
    if ($ok) { "PASS  $name" }
    else {
        "FAIL  $name"; $script:failed++
        Procs | ForEach-Object { "      process: $($_.CommandLine)" }
        Get-ChildItem $root -Recurse -File | ForEach-Object { "      file: $($_.FullName)" }
    }
}
function NewInstall($name, $build, $settings) {
    StopAll
    $dir = Join-Path $root $name
    New-Item -ItemType Directory -Force (Join-Path $dir 'Data') | Out-Null
    Copy-Item $build (Join-Path $dir 'WinPulseOptimizer.exe')
    Set-Content (Join-Path $dir 'portable.mode') ''
    if ($settings) { Set-Content (Join-Path $dir 'Data\settings.json') $settings }
    Join-Path $dir 'WinPulseOptimizer.exe'
}
function Stage($exe, $build) {
    $staging = Join-Path (Split-Path $exe) '_update_staging'
    New-Item -ItemType Directory -Force $staging | Out-Null
    Copy-Item $build (Join-Path $staging 'WinPulseOptimizer.exe')
    Join-Path $staging 'WinPulseOptimizer.exe'
}

$old = VersionOf $OldBuild
$new = VersionOf $NewBuild

# 1. 常駐系統匣：不需任何操作就更新到目前的正式版並重啟
$exe = NewInstall 'tray' $OldBuild
Start-Process $exe -ArgumentList '--minimized'
Check 'tray: updates itself to the published release' (WaitFor 120 { (Test-Path $exe) -and (VersionOf $exe) -ne $old })
Check 'tray: restarts after updating' (WaitFor 15 { Procs | Where-Object { $_.CommandLine -match 'post-update-cleanup' } })
Check 'tray: cleans up temporary files' (WaitFor 20 { -not (Test-Path "$exe.old") -and -not (Test-Path (Join-Path (Split-Path $exe) '_update_staging')) })

# 2. 視窗開著：不打斷使用，關閉後才套用
$exe = NewInstall 'window' $OldBuild '{"MinimizeToTrayOnClose":false,"AutoCheckUpdates":true}'
$app = Start-Process $exe -PassThru
$staged = Join-Path (Split-Path $exe) '_update_staging\WinPulseOptimizer.exe'
Check 'window: downloads in background' (WaitFor 90 { Test-Path $staged })
Start-Sleep 40
Check 'window: keeps running the old version while open' (-not $app.HasExited -and (VersionOf $exe) -eq $old)
$app.Refresh(); $null = $app.CloseMainWindow()
Check 'window: updates after closing' (WaitFor 30 { (Test-Path $exe) -and (VersionOf $exe) -ne $old })

# 3. 關閉自動更新時不得下載
$exe = NewInstall 'disabled' $OldBuild '{"AutoCheckUpdates":false}'
Start-Process $exe -ArgumentList '--minimized'
Start-Sleep 25
Check 'disabled: does nothing' ((VersionOf $exe) -eq $old -and -not (Test-Path (Join-Path (Split-Path $exe) '_update_staging')))

# 4. 這一版的替換程序：重啟後仍常駐系統匣
$exe = NewInstall 'handoff' $OldBuild '{"AutoCheckUpdates":false}'
$stagedExe = Stage $exe $NewBuild
Start-Process $stagedExe -ArgumentList '--apply-update', '999999', "`"$exe`"", '--minimized'
Check 'handoff: replaces the program' (WaitFor 30 { (Test-Path $exe) -and (VersionOf $exe) -eq $new })
Check 'handoff: restarts minimized' (WaitFor 15 { Procs | Where-Object { $_.CommandLine -match 'post-update-cleanup.*--minimized' } })

# 使用者自行結束程式時只替換，不重新開啟
$exe = NewInstall 'exit' $OldBuild
$stagedExe = Stage $exe $NewBuild
Start-Process $stagedExe -ArgumentList '--apply-update', '999999', "`"$exe`"", '--no-restart'
Check 'exit: replaces the program' (WaitFor 30 { (Test-Path $exe) -and (VersionOf $exe) -eq $new })
Start-Sleep 5
Check 'exit: stays closed' ((Procs).Count -eq 0)

# 5. 程式檔被鎖定：保留並重啟原版，且不再反覆背景更新
$exe = NewInstall 'locked' $OldBuild
$stagedExe = Stage $exe $NewBuild
$lock = [IO.File]::Open($exe, 'Open', 'Read', 'Read')
Start-Process $stagedExe -ArgumentList '--apply-update', '999999', "`"$exe`"", '--minimized'
Check 'locked: restarts the old version' (WaitFor 40 { Procs | Where-Object { $_.CommandLine -match 'update-failed' } })
$lock.Dispose()
$failedPid = (Procs | Where-Object { $_.CommandLine -match 'update-failed' }).ProcessId
Start-Sleep 50
Check 'locked: does not retry in a loop' ((VersionOf $exe) -eq $old -and (Procs).ProcessId -eq $failedPid)

StopAll
if ($script:failed) { "$script:failed check(s) failed"; exit 1 }
'All update checks passed'
