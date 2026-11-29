param(
    [string]$XapkPath,
    [string]$Sha256,
    [string]$BepInExDir,
    [string]$RemoteBepInExDir = '/sdcard/FusionCore/com.blizzard.wtcg.hearthstone/BepInEx',
    [switch]$DownloadLatest,
    [switch]$InstallGame,
    [switch]$InstallPlugin,
    [switch]$UpdatePatcher,
    [switch]$UpdateGame,
    [switch]$UpdateFusionCore,
    [switch]$UpdateAccessibility,
    [switch]$UpdateAll,
    [switch]$SkipSelfUpdate
)

$ErrorActionPreference = 'Stop'
$Package = 'com.blizzard.wtcg.hearthstone'
$FusionPackage = 'dev.allofus.fusioncore'
$HsaRepo = 'patricus3/hsa-enhanced'
$FusionRepo = 'All-Of-Us-Mods/FusionCore'
$PatcherAsset = '6.Hearthstone.access.for.Android.zip'
$ListingUrl = 'https://apkpure.net/hearth-stone-android/com.blizzard.wtcg.hearthstone/download'
$DownloadUrl = 'https://d.apkpure.net/b/XAPK/com.blizzard.wtcg.hearthstone?version=latest'
$Root = Split-Path -Parent $MyInvocation.MyCommand.Path
$Work = Join-Path $env:TEMP 'HearthstoneAccessAndroid'
$PatcherHome = Join-Path $env:LOCALAPPDATA 'HearthstoneAccess\AndroidPatcher'

function Invoke-Adb([string[]]$Arguments) {
    $start = [Diagnostics.ProcessStartInfo]::new()
    $start.FileName = 'adb'
    $start.UseShellExecute = $false
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    foreach ($argument in $Arguments) { [void]$start.ArgumentList.Add($argument) }
    $process = [Diagnostics.Process]::Start($start)
    $stdout = $process.StandardOutput.ReadToEnd()
    $stderr = $process.StandardError.ReadToEnd()
    $process.WaitForExit()
    if ($process.ExitCode -ne 0) { throw "adb $($Arguments -join ' ') failed: $stderr`n$stdout" }
    return $stdout.Trim()
}

function Require-Device {
    if ((Invoke-Adb @('get-state')) -ne 'device') { throw 'Connect one Android device with USB debugging enabled.' }
}

function Get-GitHubRelease([string]$Repository) {
    $headers = @{ 'User-Agent' = 'HearthstoneAccessAndroid-Updater'; 'Accept' = 'application/vnd.github+json' }
    $release = Invoke-RestMethod -Uri "https://api.github.com/repos/$Repository/releases/latest" -Headers $headers -TimeoutSec 30
    if ($release.draft -or $release.prerelease -or -not $release.tag_name) { throw "No stable GitHub release is available for $Repository." }
    return $release
}

function Save-ReleaseAsset($Release, [string]$AssetName, [string]$Destination) {
    $asset = $Release.assets | Where-Object { $_.name -eq $AssetName } | Select-Object -First 1
    if (-not $asset) { throw "GitHub release $($Release.tag_name) has no $AssetName asset." }
    if ($asset.digest -notmatch '^sha256:([a-fA-F0-9]{64})$') { throw "GitHub asset $AssetName has no usable SHA-256 digest." }
    $expected = $Matches[1].ToLowerInvariant()
    New-Item -ItemType Directory -Force -Path (Split-Path -Parent $Destination) | Out-Null
    Invoke-WebRequest -Uri $asset.browser_download_url -OutFile $Destination -UseBasicParsing
    $actual = (Get-FileHash -LiteralPath $Destination -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($actual -ne $expected) { throw "GitHub SHA-256 mismatch for $AssetName. Expected $expected; received $actual." }
    return $asset
}

function Install-PatcherFiles($Release) {
    $tagFile = Join-Path $PatcherHome 'release-tag.txt'
    $installedScript = Join-Path $PatcherHome 'Resources\android\patch-android.ps1'
    if ((Test-Path -LiteralPath $installedScript) -and (Test-Path -LiteralPath $tagFile) -and (Get-Content -LiteralPath $tagFile -Raw).Trim() -eq $Release.tag_name) {
        return $false
    }

    $archivePath = Join-Path $Work $PatcherAsset
    Save-ReleaseAsset $Release $PatcherAsset $archivePath | Out-Null
    Add-Type -AssemblyName System.IO.Compression
    $file = [IO.File]::OpenRead($archivePath)
    try {
        $zip = [IO.Compression.ZipArchive]::new($file, [IO.Compression.ZipArchiveMode]::Read, $false)
        try {
            $prefix = 'Hearthstone access for Android/Resources/android/'
            $entries = @($zip.Entries | Where-Object { $_.FullName.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase) -and -not $_.FullName.EndsWith('/') })
            if (-not ($entries | Where-Object { $_.FullName -eq ($prefix + 'patch-android.ps1') })) { throw 'The GitHub Android patcher package is missing patch-android.ps1.' }
            foreach ($entry in $entries) {
                $relative = $entry.FullName.Substring($prefix.Length)
                if ($relative -match '(^|[\\/])\.\.([\\/]|$)' -or $relative.StartsWith('/') -or $relative.Contains(':')) { throw 'The GitHub patcher archive contains an unsafe path.' }
                $target = Join-Path $PatcherHome (Join-Path 'Resources\android' $relative)
                New-Item -ItemType Directory -Force -Path (Split-Path -Parent $target) | Out-Null
                $input = $entry.Open()
                $output = [IO.File]::Create($target)
                try { $input.CopyTo($output) } finally { $output.Dispose(); $input.Dispose() }
            }
        }
        finally { $zip.Dispose() }
    }
    finally { $file.Dispose() }
    New-Item -ItemType Directory -Force -Path $PatcherHome | Out-Null
    Set-Content -LiteralPath $tagFile -Value $Release.tag_name -NoNewline
    return $true
}

function Start-InstalledPatcher([string[]]$Arguments) {
    $script = Join-Path $PatcherHome 'Resources\android\patch-android.ps1'
    $command = Get-Command pwsh -ErrorAction Stop
    $childArgs = @('-NoProfile', '-File', $script) + $Arguments
    & $command.Source @childArgs
    if ($?) { exit 0 } else { exit 1 }
}

function Get-PublishedSha256 {
    $html = (Invoke-WebRequest -Uri $ListingUrl -UseBasicParsing).Content
    if ($html -match '(?is)SHA-256:.{0,400}?([a-f0-9]{64})') { return $Matches[1].ToLowerInvariant() }
    throw 'APKPure listing did not provide a readable SHA-256. Supply -Sha256 from its listing.'
}

function Read-XapkManifest([string]$Path) {
    Add-Type -AssemblyName System.IO.Compression
    $file = [IO.File]::OpenRead($Path)
    try {
        $zip = [IO.Compression.ZipArchive]::new($file, [IO.Compression.ZipArchiveMode]::Read, $false)
        try {
            $entry = $zip.GetEntry('manifest.json')
            if ($null -eq $entry) { throw 'The archive has no XAPK manifest.json.' }
            $reader = [IO.StreamReader]::new($entry.Open())
            try { $manifest = $reader.ReadToEnd() | ConvertFrom-Json } finally { $reader.Dispose() }
            if ($manifest.package_name -ne $Package) { throw "Unexpected package name: $($manifest.package_name)" }
            $apkFiles = @($manifest.split_apks | ForEach-Object { $_.file } | Where-Object { $_ -match '^[A-Za-z0-9._-]+\.apk$' })
            if ($apkFiles.Count -lt 2 -or -not ($apkFiles -contains 'com.blizzard.wtcg.hearthstone.apk') -or -not ($apkFiles -contains 'config.arm64_v8a.apk')) {
                throw 'The XAPK does not contain the expected base and arm64 APK splits.'
            }
            return [pscustomobject]@{ Archive = $zip; Manifest = $manifest; ApkFiles = $apkFiles }
        }
        catch { $zip.Dispose(); throw }
    }
    catch { $file.Dispose(); throw }
}

function Expand-Xapk([string]$Path) {
    $parsed = Read-XapkManifest $Path
    $output = Join-Path $Work ("splits-" + $parsed.Manifest.version_name)
    New-Item -ItemType Directory -Force -Path $output | Out-Null
    try {
        foreach ($name in $parsed.ApkFiles) {
            $entry = $parsed.Archive.GetEntry($name)
            if ($null -eq $entry) { throw "Manifest entry is missing: $name" }
            $destination = Join-Path $output $name
            $sourceStream = $entry.Open()
            $targetStream = [IO.File]::Create($destination)
            try { $sourceStream.CopyTo($targetStream) } finally { $targetStream.Dispose(); $sourceStream.Dispose() }
        }
        return [pscustomobject]@{ Directory = $output; Version = $parsed.Manifest.version_name; Files = @($parsed.ApkFiles | ForEach-Object { Join-Path $output $_ }) }
    }
    finally { $parsed.Archive.Dispose(); $parsed.Archive = $null }
}

function Download-Hearthstone {
    New-Item -ItemType Directory -Force -Path $Work | Out-Null
    if (-not $Sha256) { $Sha256 = Get-PublishedSha256 }
    if ($Sha256 -notmatch '^[a-fA-F0-9]{64}$') { throw '-Sha256 must be a 64-digit SHA-256 value.' }
    if (-not $XapkPath) { $XapkPath = Join-Path $Work 'Hearthstone-latest.xapk' }
    Write-Host 'Downloading Hearthstone XAPK from APKPure...'
    Invoke-WebRequest -Uri $DownloadUrl -OutFile $XapkPath -UseBasicParsing
    $actual = (Get-FileHash -LiteralPath $XapkPath -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($actual -ne $Sha256.ToLowerInvariant()) { throw "APKPure SHA-256 mismatch. Expected $Sha256; received $actual. The file was not installed." }
    Write-Host "Verified APKPure SHA-256: $actual"
    return $XapkPath
}

function Stop-GameForUpdate {
    Require-Device
    $running = Invoke-Adb @('shell', 'pidof ' + $Package + ' || true')
    if ($running) {
        $answer = Read-Host 'Hearthstone is running. Stop it now so Android can update it? (y/N)'
        if ($answer -notmatch '^(y|yes)$') { throw 'Update cancelled; Hearthstone is still running.' }
        Invoke-Adb @('shell', 'am force-stop ' + $Package) | Out-Null
    }
}

function Install-Hearthstone {
    if (-not $XapkPath) { throw 'Provide -XapkPath or use -DownloadLatest / -UpdateGame.' }
    $resolvedXapk = (Resolve-Path -LiteralPath $XapkPath).Path
    $expanded = Expand-Xapk $resolvedXapk
    Write-Host "Hearthstone $($expanded.Version): extracted $($expanded.Files.Count) APK splits."
    Stop-GameForUpdate
    Write-Host 'Installing the verified official split APK set...'
    $adbArgs = @('install-multiple', '-r') + $expanded.Files
    Invoke-Adb $adbArgs | Write-Host
}

function Install-FusionCore {
    Require-Device
    $release = Get-GitHubRelease $FusionRepo
    $apkPath = Join-Path $Work 'fusionApp-release.apk'
    Save-ReleaseAsset $release 'fusionApp-release.apk' $apkPath | Out-Null
    Write-Host "Updating FusionCore from GitHub release $($release.tag_name)..."
    Invoke-Adb @('install', '-r', $apkPath) | Write-Host
    $path = Invoke-Adb @('shell', 'pm path ' + $FusionPackage)
    if (-not $path) { throw 'FusionCore did not appear as installed after its GitHub update.' }
}

function Build-InstallPlugin {
    Require-Device
    if (-not $BepInExDir) {
        $BepInExDir = Join-Path $Work ('framework-' + [guid]::NewGuid().ToString('N'))
        Invoke-Adb @('pull', $RemoteBepInExDir, $BepInExDir) | Write-Host
    }
    $BepInExDir = (Resolve-Path -LiteralPath $BepInExDir).Path
    Write-Host 'Building the mobile accessibility plugin...'
    dotnet build (Join-Path $Root 'HSAAndroid.csproj') -c Release "-p:BepInExDir=$BepInExDir"
    if ($LASTEXITCODE -ne 0) { throw 'The Android plugin build failed.' }
    $plugin = Join-Path $Root 'bin\Release\net10.0\HSAAndroid.dll'
    if (-not (Test-Path -LiteralPath $plugin)) { throw 'The Android plugin DLL was not produced.' }
    Invoke-Adb @('shell', 'mkdir -p ' + $RemoteBepInExDir + '/plugins') | Out-Null
    Invoke-Adb @('push', $plugin, $RemoteBepInExDir + '/plugins/HSAAndroid.dll') | Write-Host
    Write-Host 'Accessibility plugin installed. Restart Hearthstone through FusionCore to load it.'
}

if ($UpdateAll) {
    $UpdatePatcher = $true
    $UpdateFusionCore = $true
    $UpdateGame = $true
    $UpdateAccessibility = $true
}

if ($UpdatePatcher -or $UpdateAccessibility -or $UpdateAll) {
    $latest = Get-GitHubRelease $HsaRepo
    $changed = Install-PatcherFiles $latest
    if (($UpdateAll -or $UpdateAccessibility) -and $changed -and -not $SkipSelfUpdate) {
        $child = @('-SkipSelfUpdate')
        if ($UpdateAll) { $child += '-UpdateAll' }
        else { $child += @('-UpdateAccessibility', '-InstallPlugin') }
        if ($BepInExDir) { $child += @('-BepInExDir', (Resolve-Path -LiteralPath $BepInExDir).Path) }
        if ($XapkPath) { $child += @('-XapkPath', (Resolve-Path -LiteralPath $XapkPath).Path) }
        if ($RemoteBepInExDir -ne '/sdcard/FusionCore/com.blizzard.wtcg.hearthstone/BepInEx') { $child += @('-RemoteBepInExDir', $RemoteBepInExDir) }
        Start-InstalledPatcher $child
    }
    if ($UpdatePatcher -and -not $UpdateGame -and -not $UpdateFusionCore -and -not $UpdateAccessibility -and -not $UpdateAll) {
        Write-Host "Patcher updated from GitHub $($latest.tag_name) at $PatcherHome"
        exit 0
    }
}

if ($UpdateFusionCore) { Install-FusionCore }

if ($UpdateGame) {
    $DownloadLatest = $true
    $InstallGame = $true
}

if ($DownloadLatest) { $XapkPath = Download-Hearthstone }
if ($InstallGame) { Install-Hearthstone }

if ($UpdateAccessibility) { $InstallPlugin = $true }
if ($InstallPlugin) { Build-InstallPlugin }

if (-not ($DownloadLatest -or $InstallGame -or $InstallPlugin -or $UpdatePatcher -or $UpdateFusionCore -or $UpdateGame -or $UpdateAccessibility -or $UpdateAll)) {
    Write-Host 'Use -UpdateAll to update the GitHub patcher, FusionCore, Hearthstone, and the accessibility plugin.'
    Write-Host 'Use -UpdatePatcher, -UpdateFusionCore, -UpdateGame, or -UpdateAccessibility to update one component.'
}
