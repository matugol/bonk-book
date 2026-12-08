# Hands-free Debug auto-screenshot run (quiet-tests). Installs the Debug DLL + a test cfg, launches the exe directly
# (never steam://), waits for done.txt, then restores everything it touched. Leftovers go to %TEMP%\bonkbook-test-leftovers\<timestamp>.
# Build Debug first: dotnet build -c Debug
# -Showcase needs the hero portraits in tools\showcase-avatars\<Name>.png (git-ignored, not published: Valve art); they are
# copied into the game folder for the run and removed again afterwards.
param([switch]$Showcase, [string]$Game = 'C:\Program Files (x86)\Steam\steamapps\common\Super Battle Golf')
$ErrorActionPreference = 'Stop'
$game = $Game
$bep = Join-Path $game 'BepInEx'
$plugin = Join-Path $bep 'plugins\BonkBook'
$cfg = Join-Path $bep 'config\com.matugol.sbg.bonkbook.cfg'
$log = Join-Path $bep 'LogOutput.log'
$screens = Join-Path $bep 'BonkBook-screens'
$key = 'HKCU:\Software\Brimstone\Super Battle Golf'
$gameConfig = Join-Path $env:USERPROFILE 'AppData\LocalLow\Brimstone\Super Battle Golf\Config.json'
$out = Join-Path $env:TEMP ('bonkbook-test-leftovers\' + (Get-Date -Format 'yyyyMMdd-HHmmss'))
$avatarSource = Join-Path $PSScriptRoot 'showcase-avatars'
$avatars = Join-Path $screens 'avatars'

if (Get-Process -Name 'Super Battle Golf' -ErrorAction SilentlyContinue) { Write-Output 'ABORT: game is running'; exit 1 }
if (Test-Path $plugin) { Write-Output 'ABORT: plugins\BonkBook already exists (user install?)'; exit 1 }
if (Test-Path $cfg) { Write-Output 'ABORT: a bonkbook cfg already exists in the game folder'; exit 1 }
if (Test-Path $screens) { Write-Output 'ABORT: BepInEx\BonkBook-screens already exists in the game folder (left from a manual run?)'; exit 1 }
$avatarFiles = @(Get-ChildItem (Join-Path $avatarSource '*.png') -ErrorAction SilentlyContinue)
if ($Showcase -and $avatarFiles.Count -eq 0) { Write-Output "ABORT: no hero portraits in $avatarSource (needed for -Showcase; see docs\DEVELOPMENT.md)"; exit 1 }

New-Item -ItemType Directory -Force (Join-Path $out 'before-logs') | Out-Null
Copy-Item (Join-Path $bep 'LogOutput.log*') (Join-Path $out 'before-logs')
$saved = (Get-ItemProperty $key).PSObject.Properties | Where-Object Name -match '^(Screenmanager|UnitySelectMonitor)'
$saved | ForEach-Object { "$($_.Name)=$($_.Value)" } | Set-Content (Join-Path $out 'screen-prefs-before.txt')
$configHash = if (Test-Path $gameConfig) { (Get-FileHash $gameConfig).Hash } else { 'none' }

Add-Type -Namespace W -Name U -MemberDefinition '[DllImport("user32.dll")] public static extern System.IntPtr GetForegroundWindow();'
$focus = [W.U]::GetForegroundWindow()
$focusProc = (Get-Process | Where-Object { $_.MainWindowHandle -eq $focus } | Select-Object -First 1).ProcessName
Write-Output "foreground before: 0x$($focus.ToInt64().ToString('X')) ($focusProc)"

if ($avatarFiles.Count -gt 0) {
    New-Item -ItemType Directory -Force $avatars | Out-Null
    Copy-Item $avatarFiles.FullName $avatars
    Write-Output "copied $($avatarFiles.Count) hero portraits to the game folder"
}
New-Item -ItemType Directory -Force $plugin | Out-Null
Copy-Item (Join-Path $PSScriptRoot '..\bin\Debug\netstandard2.1\BonkBook.dll') $plugin
$sc = if ($Showcase) { 'true' } else { 'false' }
[IO.File]::WriteAllText($cfg, "[Debug]`r`n`r`nEnableDebugKeys = true`r`nAutoScreenshots = true`r`nAutoScreenshotsQuit = true`r`nAutoScreenshotsShowcase = $sc`r`n")

$start = Get-Date
$fgSamples = @()
try {
    Start-Process -FilePath (Join-Path $game 'Super Battle Golf.exe') -WorkingDirectory $game -ArgumentList '-screen-fullscreen', '0', '-popupwindow',
        '-screen-width', '1920', '-screen-height', '1080', '-bonkbook-return-focus', $focus.ToInt64(),
        '--doorstop-enabled', 'true', '--doorstop-target-assembly', "`"$bep\core\BepInEx.Preloader.dll`""
    $loaded = $false
    $done = $null
    $deadline = $start.AddMinutes(9)
    while ((Get-Date) -lt $deadline) {
        Start-Sleep -Seconds 2
        $fg = [W.U]::GetForegroundWindow()
        $gp = Get-Process -Name 'Super Battle Golf' -ErrorAction SilentlyContinue
        $fgSamples += "$([int]((Get-Date) - $start).TotalSeconds)s:$(if ($gp -and $fg -eq $gp.MainWindowHandle) { 'GAME' } elseif ($fg -eq $focus) { 'user' } else { 'other' })"
        if (-not $loaded) {
            if ((Get-Item $log).LastWriteTime -gt $start -and (Get-Content $log -Raw) -match 'Bonk Book [0-9.]+ loaded') { $loaded = $true; Write-Output 'Debug Bonk Book loaded from the game folder' }
            elseif ((Get-Date) -gt $start.AddSeconds(75)) { Write-Output 'NOT LOADED from the game folder within 75 s'; break }
        }
        if ($loaded -and (Test-Path $screens)) {
            $dir = Get-ChildItem $screens -Directory -Filter 'auto-*' | Where-Object { $_.CreationTime -gt $start } | Select-Object -Last 1
            if ($dir -and (Test-Path (Join-Path $dir.FullName 'done.txt'))) { $done = $dir.FullName; break }
        }
    }
    if ($done) { Write-Output "DONE $done"; Get-Content (Join-Path $done 'done.txt') } elseif ($loaded) { Write-Output 'TIMEOUT' }
    $quitBy = (Get-Date).AddSeconds(40)
    while ((Get-Process -Name 'Super Battle Golf' -ErrorAction SilentlyContinue) -and (Get-Date) -lt $quitBy) { Start-Sleep -Seconds 2 }
    if (Get-Process -Name 'Super Battle Golf' -ErrorAction SilentlyContinue) { Stop-Process -Name 'Super Battle Golf' -Force; Write-Output 'Killed the game' }
    Start-Sleep -Seconds 2
}
finally {
    Write-Output "foreground samples: $($fgSamples -join ' ')"
    $fgAfter = [W.U]::GetForegroundWindow()
    Write-Output "foreground after: 0x$($fgAfter.ToInt64().ToString('X')) (same as before: $($fgAfter -eq $focus))"
    # Screen prefs: compare, then put back.
    $now = (Get-ItemProperty $key).PSObject.Properties | Where-Object Name -match '^(Screenmanager|UnitySelectMonitor)'
    $now | ForEach-Object { "$($_.Name)=$($_.Value)" } | Set-Content (Join-Path $out 'screen-prefs-after-run.txt')
    foreach ($p in $saved) { Set-ItemProperty $key $p.Name $p.Value -Type DWord }
    $diff = Compare-Object (Get-Content (Join-Path $out 'screen-prefs-before.txt')) (Get-Content (Join-Path $out 'screen-prefs-after-run.txt'))
    Write-Output "screen prefs changed by the run: $(if ($diff) { ($diff | ForEach-Object { $_.InputObject + ' ' + $_.SideIndicator }) -join '; ' } else { 'no' }) (restored)"
    $configHashAfter = if (Test-Path $gameConfig) { (Get-FileHash $gameConfig).Hash } else { 'none' }
    Write-Output "game Config.json unchanged: $($configHash -eq $configHashAfter)"
    # Game folder back as it was.
    if (Test-Path $avatars) { Remove-Item -Recurse -Force $avatars } # copies; the originals stay in tools\showcase-avatars
    if (Test-Path $screens) { Move-Item $screens (Join-Path $out 'BonkBook-screens') -Force }
    Move-Item $cfg (Join-Path $out 'com.matugol.sbg.bonkbook.cfg') -Force
    Remove-Item -Recurse -Force $plugin
    New-Item -ItemType Directory -Force (Join-Path $out 'run-logs') | Out-Null
    Copy-Item (Join-Path $bep 'LogOutput.log*') (Join-Path $out 'run-logs')
    Copy-Item (Join-Path $out 'before-logs\*') $bep -Force
    Write-Output 'GAME FOLDER RESTORED'
}
