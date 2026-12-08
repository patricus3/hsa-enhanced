param([switch]$Force)
# Runs as the signed-in player (the "Hearthstone Access prompt" task, started hidden through
# prompt.vbs every minute). The rebuild task runs as SYSTEM and cannot show anything on the
# desktop: when a game update removed the mod while Hearthstone runs, it leaves prompt\waiting.txt
# and starts this task at once. This asks the player whether to close Hearthstone so the mod goes back in now,
# and offers to start the game again once it is in. "No" is remembered for that update.
$ErrorActionPreference = 'Stop'
$AllowedProtocols = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
[Net.ServicePointManager]::SecurityProtocol = $AllowedProtocols
$Data = if ($env:HSA_DATA_DIR) { $env:HSA_DATA_DIR } else { Join-Path $env:ProgramData 'HearthstoneAccess' }
$waiting = Join-Path $Data 'prompt\waiting.txt'
$installedHash = Join-Path $Data 'installed.sha256'
$Title = 'Hearthstone Access'

Add-Type -Namespace HsaPrompt -Name Native -MemberDefinition @'
[DllImport("user32.dll", CharSet = CharSet.Unicode)]
public static extern int MessageBoxW(System.IntPtr hWnd, string text, string caption, uint type);
'@
# on top of the game, in front, a plain dialog screen readers read
$MB_YESNO = 0x4; $MB_OK = 0x0; $MB_ICONWARNING = 0x30; $MB_ICONINFO = 0x40
$MB_SYSTEMMODAL = 0x1000; $MB_SETFOREGROUND = 0x10000; $MB_TOPMOST = 0x40000
function Ask([string]$text, [uint32]$buttons, [uint32]$icon) {
    return [HsaPrompt.Native]::MessageBoxW([IntPtr]::Zero, $text, $Title, $buttons -bor $icon -bor $MB_SYSTEMMODAL -bor $MB_SETFOREGROUND -bor $MB_TOPMOST)
}
$IDYES = 6
$IDNO = 7

function Log-Update([string]$text) {
    try {
        $dir = Join-Path $env:LOCALAPPDATA 'HearthstoneAccess'
        New-Item -ItemType Directory -Force $dir | Out-Null
        Add-Content -Path (Join-Path $dir 'update.log') -Value "[$(Get-Date -Format 'yyyy-MM-dd HH:mm:ss')] $text"
    } catch { }
}

# A release check runs once a day, and also each time Hearthstone is started (a game process this
# script has not seen before), so a player who only turns the PC on to play still gets the offer.
function Check-ReleaseUpdate {
    $mine = Join-Path $env:LOCALAPPDATA 'HearthstoneAccess'
    New-Item -ItemType Directory -Force $mine | Out-Null
    $checked = Join-Path $mine 'release-check.txt'
    $seenGame = Join-Path $mine 'release-check-game.txt'
    $now = [DateTimeOffset]::UtcNow.ToUnixTimeSeconds()

    # the game started since the last look: its process id and start time, as text
    $game = Get-Process Hearthstone -ErrorAction SilentlyContinue | Select-Object -First 1
    $gameKey = $null
    if ($game) { try { $gameKey = '{0} {1:o}' -f $game.Id, $game.StartTime } catch { $gameKey = [string]$game.Id } }
    $newGame = [bool]$gameKey -and (-not (Test-Path $seenGame) -or (Get-Content $seenGame -Raw).Trim() -ne $gameKey)

    $lastCheck = 0L
    $due = -not ((Test-Path $checked) -and [long]::TryParse((Get-Content $checked -Raw).Trim(), [ref]$lastCheck) -and ($now - $lastCheck) -lt 86400)
    if (-not $Force -and -not $due -and -not $newGame) { return }
    if ($newGame) { Set-Content $seenGame $gameKey }

    try {
        $release = Invoke-RestMethod -UseBasicParsing -Headers @{ 'User-Agent' = 'HearthstoneAccessEnhanced-Updater' } -TimeoutSec 15 `
            -Uri 'https://api.github.com/repos/patricus3/hsa-enhanced/releases/latest'
        # only a check that reached GitHub counts toward the daily one
        Set-Content $checked $now
        $latestTag = [string]$release.tag_name
        if ($latestTag -notmatch '^v?(\d+\.\d+\.\d+)$') { throw "Unexpected release tag: $latestTag" }
        $latestVersion = [version]($latestTag -replace '^v', '')
        $versionFile = Join-Path $Data 'release-version.txt'
        $currentText = if (Test-Path $versionFile) { (Get-Content $versionFile -Raw).Trim() } else { '0.0.0' }
        if ($currentText -notmatch '^v?(\d+\.\d+\.\d+)$') { $currentText = '0.0.0' }
        $currentVersion = [version]($currentText -replace '^v', '')
        $why = if ($Force) { 'in-game F5' } elseif ($newGame) { 'game start' } else { 'daily' }
        if ($latestVersion -le $currentVersion) { Log-Update "release check ($why): $latestTag is the latest, $currentText installed"; return }

        $offered = Join-Path $mine 'release-offered.txt'
        if (-not $Force) {
            # "No" holds for that release only until the next game start, where it is asked again
            if (-not $newGame -and (Test-Path $offered) -and (Get-Content $offered -Raw).Trim() -eq $latestTag) { return }
            Log-Update "release check ($why): offering $latestTag, $currentText installed"
            $answer = Ask "Hearthstone Access Enhanced $latestTag is available (you have $currentText). Install it now? Hearthstone will close if it is running. The official update package will be downloaded from GitHub; Windows may ask you to approve the installer." $MB_YESNO $MB_ICONINFO
            if ($answer -ne $IDYES) { Set-Content $offered $latestTag; return }
        } else {
            Log-Update "release check ($why): installing $latestTag, $currentText installed"
        }

        $asset = $release.assets | Where-Object { $_.name -eq '1.Hearthstone.access.enhanced.for.Windows.zip' } | Select-Object -First 1
        if (-not $asset) { throw "Windows update package is missing from release $latestTag" }
        $digest = [string]$asset.digest
        if ($digest -notmatch '^sha256:[a-fA-F0-9]{64}$') { throw "Release $latestTag has no valid Windows package checksum" }
        $expectedHash = $digest.Substring(7)
        $updates = Join-Path $mine 'updates'
        New-Item -ItemType Directory -Force $updates | Out-Null
        $archive = Join-Path $updates "$latestTag-windows.zip"
        $extract = Join-Path $updates "$latestTag-windows"
        Remove-Item $extract -Recurse -Force -ErrorAction SilentlyContinue
        Invoke-WebRequest -UseBasicParsing -Uri $asset.browser_download_url -OutFile $archive -TimeoutSec 120
        if ((Get-FileHash -Algorithm SHA256 $archive).Hash -ine $expectedHash) { throw 'The downloaded Windows update failed its SHA-256 check.' }
        Expand-Archive -LiteralPath $archive -DestinationPath $extract -Force
        $installer = Get-ChildItem -Path $extract -Recurse -Filter 'install.ps1' | Where-Object { $_.FullName -match '[\\/]Resources[\\/]windows[\\/]install\.ps1$' } | Select-Object -First 1
        if (-not $installer) { throw 'The downloaded Windows update did not contain its installer.' }

        foreach ($p in Get-Process Hearthstone -ErrorAction SilentlyContinue) { [void]$p.CloseMainWindow() }
        $until = (Get-Date).AddSeconds(15)
        while ((Get-Process Hearthstone -ErrorAction SilentlyContinue) -and (Get-Date) -lt $until) { Start-Sleep -Milliseconds 500 }
        foreach ($p in Get-Process Hearthstone -ErrorAction SilentlyContinue) { Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue }

        $arguments = '-NoProfile -ExecutionPolicy Bypass -File "{0}"' -f $installer.FullName
        $process = Start-Process -FilePath 'powershell.exe' -Verb RunAs -ArgumentList $arguments -Wait -PassThru
        if ($process.ExitCode -ne 0) { throw "The installer exited with code $($process.ExitCode)" }
        Set-Content $offered $latestTag
        Remove-Item $extract -Recurse -Force -ErrorAction SilentlyContinue
        Remove-Item $archive -Force -ErrorAction SilentlyContinue
    } catch {
        Log-Update "release update check failed: $($_.Exception.Message)"
    }
}

Check-ReleaseUpdate
if ($Force) { exit 0 }

function GameAssembly {
    $p = Get-Process Hearthstone -ErrorAction SilentlyContinue | Select-Object -First 1
    $candidates = @()
    if ($p -and $p.Path) { $candidates += (Split-Path $p.Path) }
    if ($env:HSA_GAME_DIR) { $candidates += $env:HSA_GAME_DIR }
    foreach ($key in 'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\Hearthstone',
                     'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Hearthstone') {
        $loc = (Get-ItemProperty $key -ErrorAction SilentlyContinue).InstallLocation
        if ($loc) { $candidates += $loc }
    }
    $candidates += (Join-Path ${env:ProgramFiles(x86)} 'Hearthstone'), (Join-Path $env:ProgramFiles 'Hearthstone')
    foreach ($c in $candidates) {
        if (-not $c) { continue }
        $asm = Join-Path $c 'Hearthstone_Data\Managed\Assembly-CSharp.dll'
        if (Test-Path $asm) { return $asm }
    }
    return $null
}

# the mod is in the game again (the rebuild task installed it)
function ModInPlace([string]$asm) {
    if (-not $asm) { $asm = GameAssembly }
    if (-not $asm -or -not (Test-Path $asm) -or -not (Test-Path $installedHash)) { return $false }
    return (Get-FileHash -Algorithm SHA256 $asm).Hash.ToLowerInvariant() -eq (Get-Content $installedHash -Raw).Trim()
}

if (-not (Test-Path $waiting)) { exit 0 }
if (-not (Get-Process Hearthstone -ErrorAction SilentlyContinue)) { exit 0 }
$targetAsm = GameAssembly
if (ModInPlace $targetAsm) { exit 0 }                       # a leftover marker: nothing to do

# asked about this update before and the answer was no
$id = (Get-Content $waiting -Raw).Trim()
$mine = Join-Path $env:LOCALAPPDATA 'HearthstoneAccess'
$asked = Join-Path $mine 'asked.txt'
if ((Test-Path $asked) -and (Get-Content $asked -Raw).Trim() -eq $id) { exit 0 }
New-Item -ItemType Directory -Force $mine | Out-Null
Set-Content $asked $id

$answer = Ask ("Hearthstone was updated, and the update removed Hearthstone Access. The game is running without it now.`n`n" +
               "It is being rebuilt for the new version right now (about a minute). Close Hearthstone and put Hearthstone Access back?`n`n" +
               "Yes: Hearthstone closes; as soon as the mod is back in you can start the game again with it.`n" +
               "No: keep playing; the mod goes back in when you close the game yourself.") $MB_YESNO $MB_ICONWARNING
if ($answer -ne $IDYES) { exit 0 }

# close the game the normal way first, then for good
foreach ($p in Get-Process Hearthstone -ErrorAction SilentlyContinue) { [void]$p.CloseMainWindow() }
$until = (Get-Date).AddSeconds(15)
while ((Get-Process Hearthstone -ErrorAction SilentlyContinue) -and (Get-Date) -lt $until) { Start-Sleep -Milliseconds 500 }
Get-Process Hearthstone -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue

# the rebuild task installs it within seconds of the game closing (once its build is done)
$until = (Get-Date).AddMinutes(5)
while (-not (ModInPlace $targetAsm) -and (Get-Date) -lt $until) { Start-Sleep -Seconds 2 }
if (-not (ModInPlace $targetAsm)) {
    [void](Ask "Hearthstone is closed, but Hearthstone Access is not back in yet. It will be put back within a few minutes; the log is in $Data\logs." $MB_OK $MB_ICONWARNING)
    exit 0
}
$again = Ask 'Hearthstone Access is back in. Start Hearthstone now?' $MB_YESNO $MB_ICONINFO
if ($again -eq $IDYES) { Start-Process 'battlenet://WTCG' }
