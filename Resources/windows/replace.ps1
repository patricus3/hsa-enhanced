# User-confirmed handoff from Hearthstone Access Enhanced to Hearthstone Maccess.
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
[Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12

$SetupUri = 'https://store.arctic-labs.com/api/app-updates/1307bf8b234accfef577f3b52472a212/windows/setup'
$Data = if ($env:HSA_DATA_DIR) { $env:HSA_DATA_DIR } else { Join-Path $env:ProgramData 'HearthstoneAccess' }
$Mine = Join-Path $env:LOCALAPPDATA 'HearthstoneAccess'
$LogFile = Join-Path $Mine 'replacement.log'
New-Item -ItemType Directory -Force $Mine | Out-Null

Add-Type -Namespace HsaReplace -Name Native -MemberDefinition @'
[DllImport("user32.dll", CharSet = CharSet.Unicode)]
public static extern int MessageBoxW(System.IntPtr hWnd, string text, string caption, uint type);
'@
$MB_YESNO = 0x4; $MB_OK = 0; $MB_ICONWARNING = 0x30; $MB_ICONINFO = 0x40
$MB_SYSTEMMODAL = 0x1000; $MB_SETFOREGROUND = 0x10000; $MB_TOPMOST = 0x40000
function Show-Message([string]$text, [uint32]$buttons, [uint32]$icon) {
    return [HsaReplace.Native]::MessageBoxW([IntPtr]::Zero, $text, 'Hearthstone Access Enhanced', $buttons -bor $icon -bor $MB_SYSTEMMODAL -bor $MB_SETFOREGROUND -bor $MB_TOPMOST)
}
function Log-Replace([string]$text) {
    try { Add-Content -Path $LogFile -Value "[$(Get-Date -Format 'yyyy-MM-dd HH:mm:ss')] $text" } catch { }
}

$answer = Show-Message ("Patricus Productions is sunsetting Hearthstone Access Enhanced. Hearthstone Maccess is made by Arctic Labs and is not affiliated with us. `n`n" +
    "The setup file is unsigned, so Windows cannot verify its publisher. If you continue, Windows will show an Unknown Publisher warning. The current mod will be removed only after the setup completes successfully. Continue?") $MB_YESNO $MB_ICONWARNING
if ($answer -ne 6) { Log-Replace 'user cancelled before download'; exit 0 }

$setup = Join-Path $Mine 'Hearthstone-Maccess-Manager.exe'
try {
    $uri = [Uri]$SetupUri
    if ($uri.Scheme -ne 'https' -or $uri.Host -ne 'store.arctic-labs.com') { throw 'The replacement URL did not match the expected Arctic Labs HTTPS host.' }
    Log-Replace 'downloading Hearthstone Maccess setup'
    Invoke-WebRequest -UseBasicParsing -Uri $SetupUri -OutFile $setup -TimeoutSec 120
    $file = Get-Item -LiteralPath $setup
    if ($file.Length -lt 1000000) { throw 'The downloaded setup was unexpectedly small.' }
    if ($file.VersionInfo.ProductName -ne 'Hearthstone Maccess' -or $file.VersionInfo.CompanyName -ne 'Hearthstone Maccess Manager') {
        throw 'The downloaded file did not identify itself as Hearthstone Maccess.'
    }
    $signature = Get-AuthenticodeSignature -FilePath $setup
    if ($signature.Status -ne 'NotSigned' -and $signature.Status -ne 'Valid') { throw "The setup has an invalid digital signature: $($signature.Status)." }

    foreach ($p in Get-Process Hearthstone -ErrorAction SilentlyContinue) { [void]$p.CloseMainWindow() }
    $until = (Get-Date).AddSeconds(25)
    while ((Get-Process Hearthstone -ErrorAction SilentlyContinue) -and (Get-Date) -lt $until) { Start-Sleep -Milliseconds 500 }
    if (Get-Process Hearthstone -ErrorAction SilentlyContinue) {
        [void](Show-Message 'Hearthstone is still open. Close it and choose the replacement action again. The current mod is still installed.' $MB_OK $MB_ICONWARNING)
        exit 1
    }

    Log-Replace 'starting Hearthstone Maccess setup; user must approve the Windows publisher prompt'
    $process = Start-Process -FilePath $setup -Verb RunAs -Wait -PassThru
    if ($process.ExitCode -ne 0) { throw "Hearthstone Maccess setup exited with code $($process.ExitCode). The current mod was left installed." }

    $uninstaller = Join-Path $Data 'replacement\uninstall.ps1'
    if (-not (Test-Path -LiteralPath $uninstaller)) { throw 'Hearthstone Maccess setup completed, but the Hearthstone Access Enhanced uninstaller was not found.' }
    Log-Replace 'replacement setup completed; removing Hearthstone Access Enhanced'
    $arguments = '-NoProfile -ExecutionPolicy Bypass -File "{0}"' -f $uninstaller
    $removed = Start-Process -FilePath 'powershell.exe' -Verb RunAs -ArgumentList $arguments -Wait -PassThru
    if ($removed.ExitCode -ne 0) { throw "The replacement installed, but Hearthstone Access Enhanced could not be removed (uninstaller exit $($removed.ExitCode))." }

    Log-Replace 'replacement installed and Hearthstone Access Enhanced removed'
    [void](Show-Message 'Hearthstone Maccess setup completed, and Hearthstone Access Enhanced was removed. Start Hearthstone from Battle.net to use the replacement.' $MB_OK $MB_ICONINFO)
} catch {
    Log-Replace "replacement failed: $($_.Exception.Message)"
    [void](Show-Message ("The replacement process did not finish: $($_.Exception.Message) `n`nHearthstone Access Enhanced was left installed unless the message says its removal had already started. See $LogFile for details.") $MB_OK $MB_ICONWARNING)
    exit 1
}
