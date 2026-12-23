<#
.SYNOPSIS
  后台静音自动截图（开发用）：经 Steam 启动冰与火之舞，RhythmHint 按脚本打开界面、截图，做完游戏自己退出。

.DESCRIPTION
  用法和限制见 docs/自动截图测试.md。这个脚本只做启动和收尾，截图、静音、交还焦点、还原设置都在 Mod 里（src/RhythmHint.Mod/AutoShot*.cs）：
    1. 游戏已经在运行（可能是用户在玩）就直接退出，绝不启动第二个、绝不结束它；Steam 没在运行也退出（直接启动会弹出 Steam 窗口）。
    2. 记下现在的前台窗口，通过 -rhythmhint-refocus 交给 Mod：游戏窗口拿到前台时 Mod 把焦点还给它。
    3. 在 文档\RhythmHint\AutoShots\<时间>\ 建这次的文件夹：复制一份脚本（填上状态文件、输出文件夹和启动前的屏幕设置 screenPrefs）、
       备份 UMM 日志和 Player.log（游戏启动会覆盖它们）。屏幕设置用 WMI 读真实的注册表（Unity 一启动就会改其中几项，Mod 结束前照这份写回）。
    4. 默认用窗口模式启动（-screen-fullscreen 0 和指定的宽高），游戏窗口一出现就挪到屏幕外、放到最底层（不激活），Mod 载入后接着看住。
    5. 等状态文件写 done / failed，或者超时；核对脚本路径并保留本次的进程句柄，收尾时等它真正退出。
    6. 游戏退出后再用 WMI 读屏幕设置，和启动前不一样就写回；列出截图，对比运行前后 Mod 设置文件的哈希和引导动画、设置向导的版本号。
  退出码：0 做完；1 失败或超时；2 没有启动（游戏已在运行、Steam 没运行、找不到文件）。

.PARAMETER Script
  自动截图脚本（json），格式见 docs/自动截图测试.md，例子 tools/autoshot/sample.json。

.PARAMETER ForegroundFullscreen
  仅手动全屏验收时指定。保持游戏前台，按 Width、Height 启动全屏，仍然静音、拦截保存和还原屏幕。

.PARAMETER Timeout
  最多等多少秒（从启动 Steam 算起）。脚本自己的 timeout 字段管游戏里的总时长，这里再多给一些启动时间。

.EXAMPLE
  powershell -NoProfile -ExecutionPolicy Bypass -File tools\autoshot.ps1 tools\autoshot\sample.json
#>
param(
    [Parameter(Mandatory = $true, Position = 0)][string]$Script,
    [int]$Timeout = 420,
    [int]$Width = 1920,
    [int]$Height = 1080,
    [switch]$ForegroundFullscreen
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2

$AppId = 977950
$ProcessName = 'A Dance of Fire and Ice'
$RepoRoot = Split-Path -Parent $PSScriptRoot

function Say([string]$Text) { Write-Host ('[autoshot ' + (Get-Date -Format 'HH:mm:ss') + '] ' + $Text) }

Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class AutoShotUser32 {
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] public static extern int GetSystemMetrics(int index);
}
'@

# ---------- 1. 游戏已在运行就不动 ----------
# tasklist 列出同名进程：有就说明用户可能在玩，不启动、不结束，直接退出
$listed = & tasklist /FI "IMAGENAME eq $ProcessName.exe" /FO CSV /NH 2>$null | Out-String
if ($listed -match [regex]::Escape("$ProcessName.exe")) {
    Say "游戏已在运行（可能是用户在玩），不启动、不结束它。"
    Write-Host $listed.Trim()
    exit 2
}

$steamProcess = Get-Process -Name 'steam' -ErrorAction SilentlyContinue | Select-Object -First 1
if ($null -eq $steamProcess) {
    Say "Steam 没有在运行：这时启动会弹出 Steam 窗口，停止。"
    exit 2
}

# ---------- 2. 找 Steam、游戏目录、脚本 ----------
function Find-Steam {
    try {
        $fromRegistry = (Get-ItemProperty -Path 'HKCU:\Software\Valve\Steam' -Name 'SteamExe' -ErrorAction Stop).SteamExe
        if ($fromRegistry -and (Test-Path -LiteralPath $fromRegistry)) { return (Resolve-Path -LiteralPath $fromRegistry).Path }
    } catch [System.Management.Automation.ItemNotFoundException] {
        # 注册表里没有：往下试正在运行的 Steam 和常见路径
    } catch [System.Management.Automation.PSArgumentException] {
        # 键在、值不在：同上
    }
    try {
        if ($steamProcess.Path -and (Test-Path -LiteralPath $steamProcess.Path)) { return $steamProcess.Path }
    } catch [System.ComponentModel.Win32Exception] {
        # 读不了别的进程的路径：往下试常见路径
    }
    foreach ($candidate in @("${env:ProgramFiles(x86)}\Steam\steam.exe", "$env:ProgramFiles\Steam\steam.exe", 'C:\Steam\steam.exe', 'D:\Steam\steam.exe', 'E:\Program Files\Steam\steam.exe')) {
        if (Test-Path -LiteralPath $candidate) { return $candidate }
    }
    return $null
}

$steam = Find-Steam
if (-not $steam) { Say "找不到 steam.exe。"; exit 2 }

$localProps = Join-Path $RepoRoot 'local.props'
$gameDir = $env:ADOFAI_DIR
if (Test-Path -LiteralPath $localProps) {
    $match = [regex]::Match((Get-Content -LiteralPath $localProps -Raw -Encoding UTF8), '<GameDir>\s*([^<]+?)\s*</GameDir>')
    if ($match.Success) { $gameDir = $match.Groups[1].Value }
}
if (-not $gameDir -or -not (Test-Path -LiteralPath $gameDir)) { Say "找不到游戏目录（local.props 的 GameDir 或环境变量 ADOFAI_DIR）。"; exit 2 }

$scriptPath = (Resolve-Path -LiteralPath $Script).Path
$plan = Get-Content -LiteralPath $scriptPath -Raw -Encoding UTF8 | ConvertFrom-Json

# ---------- 3. 这次运行的文件夹 ----------
$documents = [Environment]::GetFolderPath('MyDocuments')
$runDir = Join-Path $documents ('RhythmHint\AutoShots\' + (Get-Date -Format 'yyyyMMdd-HHmmss'))
if (Test-Path -LiteralPath $runDir) { $runDir += '-' + [guid]::NewGuid().ToString('N').Substring(0, 8) }
New-Item -ItemType Directory -Path $runDir | Out-Null
if ($runDir -match '[^\x21-\x7E\\:]') {
    Say "注意：运行文件夹路径里有空格或非 ASCII 字符，经 Steam 传给游戏时可能出问题：$runDir"
}

$statusPath = Join-Path $runDir 'status.json'
$runScript = Join-Path $runDir 'script.json'
$plan | Add-Member -NotePropertyName 'status' -NotePropertyValue $statusPath -Force
$hasOutput = ($plan.PSObject.Properties.Name -contains 'output') -and -not [string]::IsNullOrWhiteSpace([string]$plan.output)
if (-not $hasOutput) { $plan | Add-Member -NotePropertyName 'output' -NotePropertyValue $runDir -Force }

# Unity 存在注册表里的屏幕设置（窗口大小、全屏模式、窗口位置）：带 -screen-* 参数启动时，Unity 在 Mod 载入前就把其中几项改成了这次的值，
# 所以原值要在启动前读，交给 Mod（脚本的 screenPrefs），它结束前写回；游戏退出后这里再读一遍核对，不一样就写回。
# 用 WMI（StdRegProv，由系统服务读写 HKEY_USERS\<SID>）而不是 Get-Item / reg：Claude 桌面版对 HKCU 有私有副本，
# 从这个 shell 直接读到的是旧值（2026-12-14 实测：游戏里的注册表已经是 1920×1080 窗口模式，这里读到的还是 2560×1600 全屏）
$HKU = [uint32]2147483651
$prefsSub = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value + '\Software\7th Beat Games\A Dance of Fire and Ice'
function Read-ScreenPrefs {
    $values = [ordered]@{}
    $listed = Invoke-CimMethod -Namespace root/default -ClassName StdRegProv -MethodName EnumValues -Arguments @{ hDefKey = $HKU; sSubKeyName = $prefsSub }
    if ($listed.ReturnValue -ne 0 -or -not $listed.sNames) { return $values }
    $pairs = for ($i = 0; $i -lt $listed.sNames.Count; $i++) { [pscustomobject]@{ Name = $listed.sNames[$i]; Type = $listed.Types[$i] } }
    foreach ($pair in ($pairs | Sort-Object Name)) {
        if ($pair.Type -ne 4 -or -not ($pair.Name.StartsWith('Screenmanager ') -or $pair.Name.StartsWith('UnitySelectMonitor'))) { continue }  # 4 = REG_DWORD
        $read = Invoke-CimMethod -Namespace root/default -ClassName StdRegProv -MethodName GetDWORDValue -Arguments @{ hDefKey = $HKU; sSubKeyName = $prefsSub; sValueName = $pair.Name }
        if ($read.ReturnValue -eq 0) { $values[$pair.Name] = [BitConverter]::ToInt32([BitConverter]::GetBytes([uint32]$read.uValue), 0) }
    }
    return $values
}
function Compare-ScreenPrefs($from, $to) {
    $diffs = @()
    foreach ($name in (@($from.Keys) + @($to.Keys) | Sort-Object -Unique)) {
        $a = if ($from.Contains($name)) { $from[$name] } else { '(none)' }
        $b = if ($to.Contains($name)) { $to[$name] } else { '(none)' }
        if ("$a" -ne "$b") { $diffs += ($name -replace '_h\d+$', '') + " $a -> $b" }
    }
    return ,$diffs
}
function Show-ScreenPrefs($values) {
    $get = { param($n) $k = @($values.Keys | Where-Object { ($_ -replace '_h\d+$', '') -eq $n }); if ($k.Count) { $values[$k[0]] } else { '(none)' } }
    return ('{0}x{1}，全屏模式 {2}，窗口 {3}x{4}，位置 {5},{6}' -f (& $get 'Screenmanager Resolution Width'), (& $get 'Screenmanager Resolution Height'), (& $get 'Screenmanager Fullscreen mode'),
        (& $get 'Screenmanager Resolution Window Width'), (& $get 'Screenmanager Resolution Window Height'), (& $get 'Screenmanager Window Position X'), (& $get 'Screenmanager Window Position Y'))
}
$screenBefore = Read-ScreenPrefs
Say ("屏幕设置（启动前，WMI 读真实注册表）：" + (Show-ScreenPrefs $screenBefore) + "（$($screenBefore.Count) 项）")
if ($plan.PSObject.Properties.Name -contains 'screenPrefs') {
    Say "脚本里自带 screenPrefs（还原目标），Mod 照它写回。"
} elseif ($screenBefore.Count -gt 0) {
    $plan | Add-Member -NotePropertyName 'screenPrefs' -NotePropertyValue ([pscustomobject]$screenBefore) -Force
}

[IO.File]::WriteAllText($runScript, ($plan | ConvertTo-Json -Depth 32), (New-Object Text.UTF8Encoding $false))

# 游戏启动会覆盖 UMM 日志、把 Player.log 挪成 Player-prev.log：先备份一份
$before = Join-Path $runDir 'before'
New-Item -ItemType Directory -Force -Path $before | Out-Null
$ummLog = Join-Path $gameDir 'A Dance of Fire and Ice_Data\Managed\UnityModManager\Log.txt'
$playerDir = Join-Path $env:USERPROFILE 'AppData\LocalLow\7th Beat Games\A Dance of Fire and Ice'
foreach ($pair in @(@($ummLog, 'UMM-Log.txt'), @((Join-Path $playerDir 'Player.log'), 'Player.log'), @((Join-Path $playerDir 'Player-prev.log'), 'Player-prev.log'))) {
    if (Test-Path -LiteralPath $pair[0]) { Copy-Item -LiteralPath $pair[0] -Destination (Join-Path $before $pair[1]) -Force }
}

# Mod 设置文件运行前的哈希和两个「看过」版本号（运行后对比，确认没被改）
$settingsFile = Join-Path $gameDir 'Mods\RhythmHint\Settings.xml'
function Get-SettingsFacts {
    if (-not (Test-Path -LiteralPath $settingsFile)) { return @{ Hash = '(none)'; Intro = '(none)'; Guide = '(none)' } }
    $text = Get-Content -LiteralPath $settingsFile -Raw -Encoding UTF8
    $intro = [regex]::Match($text, '<IntroVersion>(\d+)</IntroVersion>')
    $guide = [regex]::Match($text, '<GuideVersion>(\d+)</GuideVersion>')
    return @{
        Hash  = (Get-FileHash -LiteralPath $settingsFile -Algorithm SHA256).Hash
        Intro = $(if ($intro.Success) { $intro.Groups[1].Value } else { '(none)' })
        Guide = $(if ($guide.Success) { $guide.Groups[1].Value } else { '(none)' })
    }
}
$settingsBefore = Get-SettingsFacts

# ---------- 4. 记下前台窗口，启动 ----------
$foreground = [AutoShotUser32]::GetForegroundWindow().ToInt64()
Say "前台窗口 $foreground；运行文件夹 $runDir"

# Start-Process 在 PowerShell 5.1 里不会给含空格的参数加引号：自己拼一整串，路径加引号
$displayMode = if ($ForegroundFullscreen) { '-screen-fullscreen 1 -window-mode borderless -rhythmhint-fullscreen' } else { '-screen-fullscreen 0' }
$arguments = "-applaunch $AppId $displayMode -screen-width $Width -screen-height $Height -rhythmhint-autoshot `"$runScript`" -rhythmhint-refocus $foreground"
Say "启动：$steam $arguments"
$launchedAt = Get-Date
if ($ForegroundFullscreen) {
    Start-Process -FilePath $steam -ArgumentList $arguments | Out-Null
} else {
    Start-Process -FilePath $steam -ArgumentList $arguments -WindowStyle Hidden | Out-Null
}

# 启动检查和 Steam 真正拉起游戏之间，玩家也可能自己打开了游戏。只碰命令行里带本轮脚本的进程。
$game = $null
$runPattern = '(?:^|\s)-rhythmhint-autoshot\s+"?' + [regex]::Escape($runScript) + '"?(?:\s|$)'
while (-not $game -and ((Get-Date) - $launchedAt).TotalSeconds -lt 90) {
    foreach ($candidate in (Get-Process -Name $ProcessName -ErrorAction SilentlyContinue)) {
        try {
            [void]$candidate.Handle
            $record = Get-CimInstance -ClassName Win32_Process -Filter "ProcessId=$($candidate.Id)" -Property CommandLine
            if ($record -and $record.CommandLine -match $runPattern -and -not $candidate.HasExited) {
                $game = $candidate
                break
            }
        } catch [System.InvalidOperationException] {
            # 查询时已退出，等 Steam 实际启动的进程。
        }
    }
    if (-not $game) { Start-Sleep -Milliseconds 200 }  # 轮询进程出现（带 90 秒上限），不是靠固定等待
}
if (-not $game) { Say "90 秒内没有找到带本次脚本的游戏进程，未移动或结束其他窗口。"; exit 1 }
$gamePid = $game.Id
Say "游戏进程 PID $gamePid"

# 窗口一出现就挪到所有屏幕右边外面、放到最底层，不激活（Mod 载入后接着看住）
$SWP = 0x0001 -bor 0x0010 -bor 0x0200   # NOSIZE | NOACTIVATE | NOOWNERZORDER
$right = [AutoShotUser32]::GetSystemMetrics(76) + [AutoShotUser32]::GetSystemMetrics(78)
$top = [AutoShotUser32]::GetSystemMetrics(77)
$moved = $false
$movedAt = $null

# ---------- 5. 等状态文件 ----------
function Read-Status {
    try {
        # 读取期间允许 Mod 用 File.Replace 原子替换；这一轮始终拿到同一个文件的完整内容。
        $share = [System.IO.FileShare]::ReadWrite -bor [System.IO.FileShare]::Delete
        $stream = [System.IO.File]::Open($statusPath, [System.IO.FileMode]::Open, [System.IO.FileAccess]::Read, $share)
        try {
            $reader = [System.IO.StreamReader]::new($stream, [System.Text.Encoding]::UTF8)
            try { $json = $reader.ReadToEnd() } finally { $reader.Dispose() }
        } finally { $stream.Dispose() }
        return $json | ConvertFrom-Json
    }
    catch [System.UnauthorizedAccessException] { return $null } # 兼容旧测试版先删再改名的极短空档
    catch [System.IO.IOException] { return $null }        # 正在被换上新版本：下一轮再读
    catch [System.ArgumentException] { return $null }     # 读到半份（不该发生，Mod 先写临时文件再换上）：下一轮再读
}

$lastLine = ''
$checkedDuring = $false
$state = 'starting'
$status = $null
$missingSince = $null
$lastStep = -1
while ($true) {
    $elapsed = ((Get-Date) - $launchedAt).TotalSeconds
    $alive = -not $game.HasExited
    if (-not $ForegroundFullscreen -and -not $moved -and $alive) {
        $game.Refresh()
        $hwnd = $game.MainWindowHandle
        if ($hwnd -ne [IntPtr]::Zero) {
            $ok = [AutoShotUser32]::SetWindowPos($hwnd, [IntPtr]1, $right + 400, $top + 40, 0, 0, $SWP)
            $fgPid = [uint32]0
            [void][AutoShotUser32]::GetWindowThreadProcessId([AutoShotUser32]::GetForegroundWindow(), [ref]$fgPid)
            Say ("游戏窗口出现（启动后 {0:0.0} 秒），已挪到屏幕外：{1}；此刻前台{2}是游戏" -f $elapsed, $ok, $(if ($fgPid -eq $gamePid) { '' } else { '不' }))
            $moved = $true
            $movedAt = $elapsed
        }
    }

    $status = Read-Status
    if ($status) {
        $state = [string]$status.state
        if (-not $checkedDuring -and $state -eq 'running') {
            # 运行中读一次：应该已经是这次启动参数的值（说明 WMI 读到的确实是游戏用的那份注册表，启动前那一份可信）
            $checkedDuring = $true
            $screenDuring = Read-ScreenPrefs
            Say ("屏幕设置（运行中，WMI）：" + (Show-ScreenPrefs $screenDuring) + "；和启动前不同的：" + ((Compare-ScreenPrefs $screenBefore $screenDuring) -join '; '))
        }
        $line = "第 $($status.step)/$($status.steps) 步：$($status.message)"
        if ($line -ne $lastLine) { Say $line; $lastLine = $line }
        if ($state -eq 'done' -or $state -eq 'failed') { break }
    }
    # 状态文件可能在进程退出后才读到，给最后一次写入留出时间。
    if ($alive -or ($status -and [int]$status.step -gt $lastStep)) {
        $missingSince = $null
    } elseif ($null -eq $missingSince) {
        $missingSince = Get-Date
    } elseif (((Get-Date) - $missingSince).TotalSeconds -ge 10) {
        Say "连续 10 秒未找到游戏进程，状态文件也没有进展（state=$state）。"
        $state = 'exited'
        break
    }
    if ($status) { $lastStep = [int]$status.step }
    if ($elapsed -gt $Timeout) { Say "超时（$Timeout 秒），状态 $state。"; $state = 'timeout'; break }
    # 轮询状态文件（带上面的超时），不是靠固定等待；窗口还没挪走时 0.1 秒看一次，尽快把它挪出屏幕
    if ($moved -or $ForegroundFullscreen) { Start-Sleep -Milliseconds 500 } else { Start-Sleep -Milliseconds 100 }
}

# ---------- 6. 收尾：只结束自己启动的那个进程 ----------
if (-not $game.WaitForExit(20000)) {
    Say "游戏进程 $gamePid 没有自己退出，结束它（只结束这次启动的这一个）。"
    try { Stop-Process -InputObject $game -Force }
    catch { if (-not $game.HasExited) { throw } }
    # Stop-Process 返回时 Windows 可能还在回收进程。确认退出后才核对设置并允许启动下一轮。
    if (-not $game.WaitForExit(30000)) {
        Say "本次游戏进程仍在退出中，无法核对退出后的屏幕设置。"
        exit 1
    }
}
$game.Dispose()

# 屏幕设置：游戏退出后再用 WMI 读一遍，和启动前比；Mod 没写回（超时被结束、出错）时在这里写回启动前的值
$screenAfter = Read-ScreenPrefs
$screenDiff = Compare-ScreenPrefs $screenBefore $screenAfter
if ($screenDiff.Count -eq 0) {
    Say ("屏幕设置（退出后，WMI）和启动前一致：" + (Show-ScreenPrefs $screenAfter))
} elseif ($screenBefore.Count -gt 0) {
    Say ("屏幕设置（退出后，WMI）和启动前不一样，写回启动前的值：" + ($screenDiff -join '; '))
    foreach ($name in $screenBefore.Keys) {
        if (-not $screenAfter.Contains($name) -or $screenAfter[$name] -ne $screenBefore[$name]) {
            $u = [BitConverter]::ToUInt32([BitConverter]::GetBytes([int]$screenBefore[$name]), 0)
            [void](Invoke-CimMethod -Namespace root/default -ClassName StdRegProv -MethodName SetDWORDValue -Arguments @{ hDefKey = $HKU; sSubKeyName = $prefsSub; sValueName = $name; uValue = $u })
        }
    }
    foreach ($name in $screenAfter.Keys) {
        if (-not $screenBefore.Contains($name)) {
            [void](Invoke-CimMethod -Namespace root/default -ClassName StdRegProv -MethodName DeleteValue -Arguments @{ hDefKey = $HKU; sSubKeyName = $prefsSub; sValueName = $name })
        }
    }
    $left = Compare-ScreenPrefs $screenBefore (Read-ScreenPrefs)
    if ($left.Count -eq 0) { Say "屏幕设置已写回，核对一致。" } else { Say ("屏幕设置写回后仍不一致，要人工处理：" + ($left -join '; ')); $state = 'failed' }
}

$settingsAfter = Get-SettingsFacts
Say ("Mod 设置文件哈希：运行前 {0}，运行后 {1}（{2}）" -f $settingsBefore.Hash, $settingsAfter.Hash, $(if ($settingsBefore.Hash -eq $settingsAfter.Hash) { '没变' } else { '变了！' }))
Say ("引导动画版本 IntroVersion：{0} → {1}；设置向导版本 GuideVersion：{2} → {3}" -f $settingsBefore.Intro, $settingsAfter.Intro, $settingsBefore.Guide, $settingsAfter.Guide)

$status = Read-Status
if ($status) {
    $checks = $status.checks
    $names = @('muted', 'volumeResets', 'settingsSaveBlocked', 'gameSavesBlocked', 'focusTakenFrames', 'focusReturned', 'focusReturnFailed', 'windowOffscreen', 'fullscreenFixes', 'screenPrefsRestored', 'screenPrefsChangedDuringRun', 'screenPrefsSameAsLastRestore')
    foreach ($name in $names) {
        if ($checks.PSObject.Properties.Name -contains $name) { Say ("  {0} = {1}" -f $name, (@($checks.$name) -join '; ')) }
    }
    foreach ($err in @($status.errors)) { if ($err) { Say "  错误：$err" } }
    Say "截图（$(@($status.shots).Count) 张）："
    foreach ($shot in @($status.shots)) { if ($shot) { Write-Host ("  {0}  {1}x{2}  亮度 {3}" -f $shot.file, $shot.width, $shot.height, $shot.meanLuma) } }
}
Say "运行文件夹：$runDir（status.json、run.log、截图）"

if ($state -eq 'done') { exit 0 }
exit 1
