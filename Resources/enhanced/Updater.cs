using System;
using System.Collections;
using System.Diagnostics;
using System.IO;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Hearthstone;
using HSAEnhanced.Core;
using UnityEngine;

namespace HSAEnhanced
{
    // F5: check GitHub for a newer release (Shift+F5: force reinstall/repatch latest release).
    // Blocked during a match/combat. Uses api.github.com (uncached, live tag_name) with
    // github.com/releases/latest redirect as fallback, writes a self-contained updater script
    // (so it never depends on an older installed prompt.ps1), and exits Hearthstone cleanly.
    static class Updater
    {
        const string ApiHost = "api.github.com";
        const string ApiPath = "/repos/patricus3/hsa-enhanced/releases/latest";
        const string WebHost = "github.com";
        const string WebPath = "/patricus3/hsa-enhanced/releases/latest";
        const int Port = 443;

        static readonly Regex TagNameRegex = new Regex("\"tag_name\"\\s*:\\s*\"([^\"]+)\"");

        static bool s_busy;

        internal static readonly HSAEnhanced.Core.Key Bind = HSAEnhanced.Core.Key.Of(KeyCode.F5);
        internal static readonly HSAEnhanced.Core.Key ForceBind = HSAEnhanced.Core.Key.WithShift(KeyCode.F5);

        internal static void Start(bool force = false)
        {
            if (InMatch())
            {
                Log.Info("update: blocked during match");
                Speech.Say(Speech.S("HSA_ENHANCED_UPDATE_IN_MATCH"), true);
                return;
            }
            if (s_busy) { Speech.Say(Speech.S("HSA_ENHANCED_UPDATE_BUSY"), true); return; }
            s_busy = true;
            Log.Info("update: checking (force=" + force + ")");
            Speech.Say(Speech.S("HSA_ENHANCED_UPDATE_CHECKING"), true);
            Jobs.Run(Check(force));
        }

        static bool InMatch()
        {
            try
            {
                if (GameState.Get() != null) return true;
                var scenes = SceneMgr.Get();
                if (scenes != null && (scenes.IsInGame() || scenes.GetMode() == SceneMgr.Mode.GAMEPLAY
                    || scenes.GetNextMode() == SceneMgr.Mode.GAMEPLAY))
                    return true;
                var gm = GameMgr.Get();
                if (gm != null && (gm.IsFindingGame() || gm.IsTransitionPopupShown()))
                    return true;
            }
            catch { }
            return false;
        }

        static IEnumerator Check(bool force)
        {
            string dataDir = DataDir();
            string installed = "";
            try { installed = File.ReadAllText(Path.Combine(dataDir, "release-version.txt")).Trim(); } catch { }
            bool isMac = Application.platform == RuntimePlatform.OSXPlayer;

            string latest = null;
            string why = null;
            var finished = new ManualResetEvent(false);
            var worker = new Thread(() =>
            {
                try { latest = FetchLatestVersion(out why); }
                catch (Exception e) { while (e.InnerException != null) e = e.InnerException; why = e.Message; }
                finally { finished.Set(); }
            });
            worker.IsBackground = true;
            worker.Start();
            while (!finished.WaitOne(0)) yield return null;
            finished.Close();

            if (InMatch())
            {
                s_busy = false;
                Log.Info("update: aborted because match started");
                Speech.Say(Speech.S("HSA_ENHANCED_UPDATE_IN_MATCH"), true);
                yield break;
            }

            string cleanInstalled = StripV(installed);
            string cleanLatest = StripV(latest);
            if (string.IsNullOrEmpty(cleanLatest) || ParseParts(cleanLatest) == null)
            {
                s_busy = false;
                why = string.IsNullOrEmpty(why) ? "invalid version response" : why;
                Log.Info("update: check failed: " + why + " (raw='" + (latest ?? "") + "')");
                Speech.Say(Speech.S("HSA_ENHANCED_UPDATE_FAILED", why), true);
                yield break;
            }

            if (!force && !IsNewer(cleanLatest, cleanInstalled))
            {
                s_busy = false;
                string shown = string.IsNullOrEmpty(cleanInstalled) ? cleanLatest : cleanInstalled;
                Log.Info("update: up to date (installed=" + cleanInstalled + ", latest=" + cleanLatest + ")");
                Speech.Say(Speech.S("HSA_ENHANCED_UPDATE_LATEST", shown), true);
                yield break;
            }

            Log.Info("update: launching updater (" + cleanInstalled + " -> " + cleanLatest + ", force=" + force + ")");
            string launchError;
            if (!LaunchUpdater(dataDir, isMac, out launchError))
            {
                s_busy = false;
                Log.Info("update: failed to launch updater: " + launchError);
                Speech.Say(Speech.S("HSA_ENHANCED_UPDATE_FAILED", launchError), true);
                yield break;
            }

            Speech.Say(Speech.S("HSA_ENHANCED_UPDATE_STARTING", cleanLatest), true);
            // Let the screen reader finish speaking before Hearthstone exits.
            yield return new WaitForSecondsRealtime(1.5f);
            s_busy = false;
            ExitGame();
        }

        static void ExitGame()
        {
            Log.Info("update: exiting Hearthstone");
            try
            {
                var app = HearthstoneApplication.Get();
                if (app != null) { app.Exit(); return; }
            }
            catch (Exception e) { Log.Error(e); }
            try { Application.Quit(); } catch { }
        }

        static string FetchLatestVersion(out string why)
        {
            string apiErr;
            var tag = FetchFromApi(out apiErr);
            if (!string.IsNullOrEmpty(tag)) { why = null; return tag; }
            var fallback = FetchFromRedirect(out why);
            if (!string.IsNullOrEmpty(fallback)) { why = null; return fallback; }
            if (!string.IsNullOrEmpty(apiErr)) why = apiErr;
            return null;
        }

        static string FetchFromApi(out string why)
        {
            why = null;
            var text = HttpsRequest(ApiHost, "GET " + ApiPath + " HTTP/1.1\r\n"
                + "Host: " + ApiHost + "\r\n"
                + "User-Agent: HearthstoneAccessEnhanced-Updater\r\n"
                + "Accept: application/vnd.github+json\r\n"
                + "Connection: close\r\n\r\n", 32768, out why);
            if (string.IsNullOrEmpty(text)) return null;
            var m = TagNameRegex.Match(text);
            if (m.Success && m.Groups[1].Value.Trim().Length > 0) return m.Groups[1].Value.Trim();
            why = "tag_name not found in API response";
            return null;
        }

        static string FetchFromRedirect(out string why)
        {
            why = null;
            var text = HttpsRequest(WebHost, "HEAD " + WebPath + " HTTP/1.1\r\n"
                + "Host: " + WebHost + "\r\n"
                + "User-Agent: HearthstoneAccessEnhanced-Updater\r\n"
                + "Cache-Control: no-cache\r\n"
                + "Connection: close\r\n\r\n", 16384, out why);
            if (string.IsNullOrEmpty(text)) return null;
            foreach (var raw in text.Split('\n'))
            {
                var line = raw.Trim();
                if (!line.StartsWith("Location:", StringComparison.OrdinalIgnoreCase)) continue;
                int tagIdx = line.LastIndexOf("/tag/", StringComparison.OrdinalIgnoreCase);
                if (tagIdx < 0) continue;
                var tag = line.Substring(tagIdx + 5).Trim();
                int q = tag.IndexOfAny(new[] { '?', '#', '/' });
                if (q >= 0) tag = tag.Substring(0, q);
                if (tag.Length > 0) return tag;
            }
            why = "unexpected server response";
            return null;
        }

        static string HttpsRequest(string host, string request, int maxBytes, out string why)
        {
            why = null;
            using (var tcp = new TcpClient())
            {
                var ar = tcp.BeginConnect(host, Port, null, null);
                if (!ar.AsyncWaitHandle.WaitOne(15000)) { why = "connection timed out"; return null; }
                tcp.EndConnect(ar);
                var net = tcp.GetStream();
                net.ReadTimeout = 15000;
                net.WriteTimeout = 15000;
                using (var tls = new SslStream(net, false, (sender, cert, chain, errors) => cert != null))
                {
                    tls.ReadTimeout = 15000;
                    tls.WriteTimeout = 15000;
                    tls.AuthenticateAsClient(host, null, SslProtocols.Tls12, false);
                    var bytes = Encoding.ASCII.GetBytes(request);
                    tls.Write(bytes, 0, bytes.Length);
                    tls.Flush();

                    var answer = new MemoryStream();
                    var buf = new byte[4096];
                    int n;
                    while (answer.Length < maxBytes && (n = tls.Read(buf, 0, buf.Length)) > 0) answer.Write(buf, 0, n);
                    return Encoding.UTF8.GetString(answer.ToArray());
                }
            }
        }

        static bool LaunchUpdater(string dataDir, bool isMac, out string error)
        {
            error = null;
            try
            {
                if (isMac)
                {
                    Directory.CreateDirectory(dataDir);
                    var script = Path.Combine(dataDir, "f5-update.sh");
                    File.WriteAllBytes(script, new UTF8Encoding(false).GetBytes(MacUpdaterScript().Replace("\r\n", "\n")));
                    var psi = new ProcessStartInfo();
                    psi.FileName = "/bin/bash";
                    psi.Arguments = "\"" + script + "\"";
                    psi.UseShellExecute = false;
                    psi.CreateNoWindow = true;
                    Process.Start(psi);
                    return true;
                }
                else
                {
                    var localDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HearthstoneAccess");
                    Directory.CreateDirectory(localDir);
                    var script = Path.Combine(localDir, "f5-update.ps1");
                    File.WriteAllBytes(script, new UTF8Encoding(true).GetBytes(WindowsUpdaterScript()));

                    var sysPs = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell\\v1.0\\powershell.exe");
                    var psExe = File.Exists(sysPs) ? sysPs : "powershell.exe";
                    var psi = new ProcessStartInfo();
                    psi.FileName = psExe;
                    psi.Arguments = "-NoProfile -ExecutionPolicy Bypass -File \"" + script + "\"";
                    // UseShellExecute = true launches powershell in its own independent console/job
                    // so it survives Hearthstone exiting and has foreground rights for the UAC prompt.
                    psi.UseShellExecute = true;
                    Process.Start(psi);
                    return true;
                }
            }
            catch (Exception e)
            {
                error = e.Message;
                return false;
            }
        }

        static string WindowsUpdaterScript()
        {
            return @"$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
[Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
$mine = Join-Path $env:LOCALAPPDATA 'HearthstoneAccess'
New-Item -ItemType Directory -Force $mine | Out-Null
$logFile = Join-Path $mine 'update.log'
function Log-Update([string]$text) {
    Write-Host $text
    try { Add-Content -Path $logFile -Value ""[$(Get-Date -Format 'yyyy-MM-dd HH:mm:ss')] $text"" } catch { }
}
Add-Type -Namespace HsaF5 -Name Native -MemberDefinition @'
[DllImport(""user32.dll"", CharSet = CharSet.Unicode)]
public static extern int MessageBoxW(System.IntPtr hWnd, string text, string caption, uint type);
'@
function Show-Msg([string]$text, [uint32]$icon) {
    [void][HsaF5.Native]::MessageBoxW([IntPtr]::Zero, $text, 'Hearthstone Access Enhanced', $icon -bor 0x1000 -bor 0x10000 -bor 0x40000)
}
$isPl = ([Globalization.CultureInfo]::CurrentUICulture.TwoLetterISOLanguageName -eq 'pl')

try {
    Log-Update 'F5 update: waiting for Hearthstone to close...'
    $until = (Get-Date).AddSeconds(12)
    while ((Get-Process Hearthstone -ErrorAction SilentlyContinue) -and (Get-Date) -lt $until) { Start-Sleep -Milliseconds 400 }
    foreach ($p in Get-Process Hearthstone -ErrorAction SilentlyContinue) { [void]$p.CloseMainWindow() }
    $until2 = (Get-Date).AddSeconds(6)
    while ((Get-Process Hearthstone -ErrorAction SilentlyContinue) -and (Get-Date) -lt $until2) { Start-Sleep -Milliseconds 400 }
    foreach ($p in Get-Process Hearthstone -ErrorAction SilentlyContinue) { Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue }
    Start-Sleep -Seconds 2

    Log-Update 'F5 update: fetching latest release metadata from GitHub...'
    $release = Invoke-RestMethod -UseBasicParsing -Headers @{ 'User-Agent' = 'HearthstoneAccessEnhanced-Updater' } -TimeoutSec 20 `
        -Uri 'https://api.github.com/repos/patricus3/hsa-enhanced/releases/latest'
    $latestTag = [string]$release.tag_name
    if ($latestTag -notmatch '^v?(\d+\.\d+\.\d+)$') { throw ""Unexpected release tag: $latestTag"" }
    $asset = $release.assets | Where-Object { $_.name -eq '1.Hearthstone.access.enhanced.for.Windows.zip' -or $_.name -eq '1 Hearthstone access enhanced for Windows.zip' } | Select-Object -First 1
    if (-not $asset) { throw ""Windows update package is missing from release $latestTag"" }
    $digest = [string]$asset.digest
    if ($digest -notmatch '^sha256:([a-fA-F0-9]{64})$') { throw ""Release $latestTag has no valid Windows package checksum"" }
    $expectedHash = $Matches[1]

    $updates = Join-Path $mine 'updates'
    New-Item -ItemType Directory -Force $updates | Out-Null
    $archive = Join-Path $updates ""$latestTag-windows.zip""
    $extract = Join-Path $updates ""$latestTag-windows""
    Remove-Item $extract -Recurse -Force -ErrorAction SilentlyContinue

    Log-Update ""F5 update: downloading $latestTag...""
    Invoke-WebRequest -UseBasicParsing -Uri $asset.browser_download_url -OutFile $archive -TimeoutSec 180
    if ((Get-FileHash -Algorithm SHA256 $archive).Hash -ine $expectedHash) { throw 'Downloaded package failed SHA-256 verification.' }

    Log-Update ""F5 update: extracting $latestTag...""
    Expand-Archive -LiteralPath $archive -DestinationPath $extract -Force
    $installer = Get-ChildItem -Path $extract -Recurse -Filter 'install.ps1' | Where-Object { $_.FullName -match '[\\/]Resources[\\/]windows[\\/]install\.ps1$' } | Select-Object -First 1
    if (-not $installer) { throw 'Downloaded package did not contain install.ps1.' }

    Log-Update ""F5 update: running elevated installer for $latestTag (approve Windows UAC prompt)...""
    $arguments = '-NoProfile -ExecutionPolicy Bypass -File ""{0}""' -f $installer.FullName
    $process = Start-Process -FilePath 'powershell.exe' -Verb RunAs -ArgumentList $arguments -Wait -PassThru
    if ($process.ExitCode -ne 0) { throw ""Installer exited with code $($process.ExitCode)"" }

    Set-Content (Join-Path $mine 'release-offered.txt') $latestTag
    Remove-Item $extract -Recurse -Force -ErrorAction SilentlyContinue
    Remove-Item $archive -Force -ErrorAction SilentlyContinue
    Log-Update ""F5 update: successfully installed $latestTag""
    if ($isPl) {
        Show-Msg ""Zainstalowano Hearthstone Access Enhanced $latestTag. Możesz teraz uruchomić Hearthstone."" 0x40
    } else {
        Show-Msg ""Hearthstone Access Enhanced $latestTag has been installed. You can start Hearthstone now."" 0x40
    }
} catch {
    Log-Update ""F5 update failed: $($_.Exception.Message)""
    if ($isPl) {
        Show-Msg ""Aktualizacja nie powiodła się: $($_.Exception.Message)"" 0x10
    } else {
        Show-Msg ""Update failed: $($_.Exception.Message)"" 0x10
    }
    exit 1
}
";
        }

        static string MacUpdaterScript()
        {
            return @"#!/bin/bash
H=""$HOME/Library/Application Support/HearthstoneAccess""
LOG=""$HOME/Library/Logs/HearthstoneAccess/watch.log""
mkdir -p ""$H"" ""$(dirname ""$LOG"")""
log() { echo ""[$(date '+%F %T')] F5 update: $*"" >> ""$LOG""; }

log ""waiting for Hearthstone to close""
for i in $(seq 1 15); do pgrep -x Hearthstone >/dev/null || break; sleep 1; done
osascript -e 'quit app ""Hearthstone""' >/dev/null 2>&1
for i in $(seq 1 10); do pgrep -x Hearthstone >/dev/null || break; sleep 1; done
pkill -x Hearthstone 2>/dev/null
sleep 2

json=$(curl -fsSL --max-time 20 -H 'User-Agent: HearthstoneAccessEnhanced-Updater' https://api.github.com/repos/patricus3/hsa-enhanced/releases/latest) || { log ""GitHub API request failed""; exit 1; }
latest_tag=$(printf '%s' ""$json"" | python3 -c 'import json,sys; print(json.load(sys.stdin).get(""tag_name"", """"))')
asset_url=$(printf '%s' ""$json"" | python3 -c 'import json,sys; r=json.load(sys.stdin); print(next((a[""browser_download_url""] for a in r.get(""assets"",[]) if a.get(""name"") in (""2.Hearthstone.access.enhanced.for.Mac.zip"", ""2 Hearthstone access enhanced for Mac.zip"")), """"))')
asset_digest=$(printf '%s' ""$json"" | python3 -c 'import json,sys; r=json.load(sys.stdin); print(next((a.get(""digest"", """") for a in r.get(""assets"",[]) if a.get(""name"") in (""2.Hearthstone.access.enhanced.for.Mac.zip"", ""2 Hearthstone access enhanced for Mac.zip"")), """"))')
[[ ""$asset_digest"" =~ ^sha256:([[:xdigit:]]{64})$ ]] || { log ""missing valid SHA-256 digest""; exit 1; }
expected_digest=$(printf '%s' ""${BASH_REMATCH[1]}"" | tr '[:upper:]' '[:lower:]')

tmp=$(mktemp -d ""$H/update.XXXXXX"") || exit 1
if ! curl -fL --max-time 180 -o ""$tmp/update.zip"" ""$asset_url"" >>""$LOG"" 2>&1 || ! unzip -tq ""$tmp/update.zip"" >/dev/null 2>&1; then
    log ""download failed""
    rm -rf ""$tmp""
    exit 1
fi
actual_digest=$(shasum -a 256 ""$tmp/update.zip"" | awk '{print $1}' | tr '[:upper:]' '[:lower:]')
if [ ""$actual_digest"" != ""$expected_digest"" ]; then
    log ""SHA-256 mismatch""
    rm -rf ""$tmp""
    exit 1
fi
unzip -q ""$tmp/update.zip"" -d ""$tmp"" || { rm -rf ""$tmp""; exit 1; }
installer=$(find ""$tmp"" -type f -name 'Install Hearthstone access.command' -print -quit)
[ -n ""$installer"" ] || { rm -rf ""$tmp""; exit 1; }
chmod +x ""$installer""
echo ""$latest_tag"" > ""$H/release-offered.txt""
touch ""$H/update-installing""
open ""$installer"" || { rm -f ""$H/update-installing""; rm -rf ""$tmp""; exit 1; }
log ""started installer for $latest_tag""
";
        }

        static string StripV(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            s = s.Trim().Trim('\uFEFF');
            return s.Length > 0 && (s[0] == 'v' || s[0] == 'V') ? s.Substring(1) : s;
        }

        static bool IsNewer(string latest, string installed)
        {
            int[] a = ParseParts(latest);
            int[] b = ParseParts(installed);
            if (a == null) return false;
            if (b == null) return true;
            for (int i = 0; i < 3; i++)
            {
                if (a[i] != b[i]) return a[i] > b[i];
            }
            return false;
        }

        static int[] ParseParts(string s)
        {
            if (string.IsNullOrEmpty(s)) return null;
            var parts = s.Split('.');
            if (parts.Length < 3) return null;
            int x, y, z;
            if (!int.TryParse(parts[0], out x) || !int.TryParse(parts[1], out y) || !int.TryParse(parts[2], out z)) return null;
            return new[] { x, y, z };
        }

        static string DataDir()
        {
            var env = Environment.GetEnvironmentVariable("HSA_DATA_DIR");
            if (!string.IsNullOrEmpty(env)) return env;
            if (Application.platform == RuntimePlatform.OSXPlayer)
                return Path.Combine(Environment.GetEnvironmentVariable("HOME") ?? "", "Library/Application Support/HearthstoneAccess");
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "HearthstoneAccess");
        }
    }
}
