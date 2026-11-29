param(
    [string]$AndroidSdk = $env:ANDROID_HOME,
    [string]$BuildToolsVersion = '36.0.0',
    [string]$PlatformVersion = 'android-35'
)

$ErrorActionPreference = 'Stop'
$appRoot = $PSScriptRoot
$repoRoot = Split-Path -Parent (Split-Path -Parent $appRoot)
$version = (Get-Content -LiteralPath (Join-Path $repoRoot 'Resources\release-version.txt') -Raw).Trim()
if ($version -notmatch '^(\d+)\.(\d+)\.(\d+)$') { throw "Unexpected release version: $version" }
$versionCode = [int]([long]$Matches[1] * 1000000 + [long]$Matches[2] * 1000 + [long]$Matches[3])
$out = Join-Path $appRoot 'build'
$release = Join-Path $repoRoot 'release'
$buildTools = Join-Path $AndroidSdk "build-tools\$BuildToolsVersion"
$androidJar = Join-Path $AndroidSdk "platforms\$PlatformVersion\android.jar"
foreach ($required in @((Join-Path $buildTools 'aapt2.exe'), (Join-Path $buildTools 'd8.bat'), (Join-Path $buildTools 'zipalign.exe'), (Join-Path $buildTools 'apksigner.bat'), $androidJar)) {
    if (-not (Test-Path -LiteralPath $required)) { throw "Android build dependency is missing: $required" }
}

$env:HSA_ANDROID_KEYSTORE = Join-Path $appRoot 'release-signing.p12'
$env:HSA_ANDROID_STORE_PASSWORD_FILE = Join-Path $appRoot '.signing-password'
$env:HSA_ANDROID_ALIAS = 'hearthstone-access-mobile'
if (-not (Test-Path -LiteralPath $env:HSA_ANDROID_STORE_PASSWORD_FILE)) {
    $bytes = [byte[]]::new(36)
    [Security.Cryptography.RandomNumberGenerator]::Fill($bytes)
    $password = [Convert]::ToBase64String($bytes).TrimEnd('=').Replace('+', 'A').Replace('/', 'B')
    Set-Content -LiteralPath $env:HSA_ANDROID_STORE_PASSWORD_FILE -Value $password -NoNewline
}
$env:HSA_ANDROID_STORE_PASSWORD = (Get-Content -LiteralPath $env:HSA_ANDROID_STORE_PASSWORD_FILE -Raw).Trim()
if (-not (Test-Path -LiteralPath $env:HSA_ANDROID_KEYSTORE)) {
    Write-Host 'Creating a private app-signing key. Keep release-signing.p12 and .signing-password together; later Android app updates must use this key.'
    & keytool -genkeypair -noprompt -storetype PKCS12 -keystore $env:HSA_ANDROID_KEYSTORE -alias $env:HSA_ANDROID_ALIAS -keyalg RSA -keysize 3072 -validity 10000 -dname 'CN=Hearthstone Access Mobile' "-storepass:env" 'HSA_ANDROID_STORE_PASSWORD' "-keypass:env" 'HSA_ANDROID_STORE_PASSWORD'
    if ($LASTEXITCODE -ne 0) { throw 'Could not create the Android app-signing key.' }
}

Remove-Item -LiteralPath $out -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force -Path (Join-Path $out 'classes'), (Join-Path $out 'dex'), (Join-Path $release 'unsigned') | Out-Null
$compiledResources = Join-Path $out 'compiled-resources.zip'
$unsigned = Join-Path $out 'app-unsigned.apk'
$aligned = Join-Path $out 'app-aligned.apk'
$apk = Join-Path $release 'HearthstoneAccessMobile.apk'

& (Join-Path $buildTools 'aapt2.exe') compile --dir (Join-Path $appRoot 'res') -o $compiledResources
if ($LASTEXITCODE -ne 0) { throw 'aapt2 resource compilation failed.' }
& (Join-Path $buildTools 'aapt2.exe') link -o $unsigned -I $androidJar --manifest (Join-Path $appRoot 'AndroidManifest.xml') --min-sdk-version 28 --target-sdk-version 35 --version-code $versionCode --version-name $version $compiledResources
if ($LASTEXITCODE -ne 0) { throw 'aapt2 manifest/resource linking failed.' }

$sources = @(Get-ChildItem -LiteralPath (Join-Path $appRoot 'src') -Filter '*.java' -Recurse | ForEach-Object { $_.FullName })
& javac -source 8 -target 8 -encoding UTF-8 -classpath $androidJar -d (Join-Path $out 'classes') $sources
if ($LASTEXITCODE -ne 0) { throw 'Java compilation failed.' }
$classFiles = @(Get-ChildItem -LiteralPath (Join-Path $out 'classes') -Filter '*.class' -Recurse | ForEach-Object { $_.FullName })
& (Join-Path $buildTools 'd8.bat') --lib $androidJar --min-api 28 --output (Join-Path $out 'dex') $classFiles
if ($LASTEXITCODE -ne 0) { throw 'D8 dex compilation failed.' }
& jar uf $unsigned -C (Join-Path $out 'dex') classes.dex
if ($LASTEXITCODE -ne 0) { throw 'Could not add DEX bytecode to the package.' }

& (Join-Path $buildTools 'zipalign.exe') -f -p 4 $unsigned $aligned
if ($LASTEXITCODE -ne 0) { throw 'APK alignment failed.' }
& (Join-Path $buildTools 'apksigner.bat') sign --ks $env:HSA_ANDROID_KEYSTORE --ks-key-alias $env:HSA_ANDROID_ALIAS "--ks-pass=env:HSA_ANDROID_STORE_PASSWORD" "--key-pass=env:HSA_ANDROID_STORE_PASSWORD" --out $apk $aligned
if ($LASTEXITCODE -ne 0) { throw 'APK signing failed.' }
& (Join-Path $buildTools 'apksigner.bat') verify --verbose $apk
if ($LASTEXITCODE -ne 0) { throw 'APK signature verification failed.' }
Write-Host "Built signed Android app: $apk"
