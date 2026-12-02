# Collects problem reports from the relay (server/report-relay/relay.py) onto this PC: each one is
# unpacked into Documents\HSA reports\<date> <BattleTag>, deleted from the relay, and announced with
# a Windows notification. Run every minute by the "HSA report collector" task (install-collector.ps1).
# Reads its owner token from %LOCALAPPDATA%\HSA-reports\owner.token (never in the repository).
$ErrorActionPreference = 'Stop'
$Relay = 'https://posix.live:47830'
$CertSha256 = 'A465696834EDED067EB961D76DFB8344DC2E4236FEEB8CBBC8F7AD3CE2B27970'
$Mine = Join-Path $env:LOCALAPPDATA 'HSA-reports'
$Inbox = Join-Path ([Environment]::GetFolderPath('MyDocuments')) 'HSA reports'
$LogFile = Join-Path $Mine 'collect.log'
function Log([string]$text) { Add-Content -Path $LogFile -Value "[$(Get-Date -Format 'yyyy-MM-dd HH:mm:ss')] $text" }

Add-Type -TypeDefinition @"
using System;
using System.IO;
using System.Net;
using System.Security.Cryptography;
public static class HsaRelay {
    public static string Pin;
    static bool Check(object s, System.Security.Cryptography.X509Certificates.X509Certificate c,
                      System.Security.Cryptography.X509Certificates.X509Chain ch, System.Net.Security.SslPolicyErrors e) {
        if (c == null) return false;
        using (var sha = SHA256.Create())
            return BitConverter.ToString(sha.ComputeHash(c.GetRawCertData())).Replace("-", "") == Pin;
    }
    public static byte[] Call(string method, string url, string token) {
        var req = (HttpWebRequest)WebRequest.Create(url);
        req.Method = method;
        req.Timeout = 60000;
        req.Headers["Authorization"] = "Bearer " + token;
        req.ServerCertificateValidationCallback = Check;
        using (var resp = (HttpWebResponse)req.GetResponse())
        using (var s = resp.GetResponseStream())
        using (var ms = new MemoryStream()) { s.CopyTo(ms); return ms.ToArray(); }
    }
}
"@
[HsaRelay]::Pin = $CertSha256
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

function Notify([string]$title, [string]$text) {
    try {
        [void][Windows.UI.Notifications.ToastNotificationManager, Windows.UI.Notifications, ContentType = WindowsRuntime]
        [void][Windows.Data.Xml.Dom.XmlDocument, Windows.Data.Xml.Dom.XmlDocument, ContentType = WindowsRuntime]
        $xml = New-Object Windows.Data.Xml.Dom.XmlDocument
        $esc = { param($s) [Security.SecurityElement]::Escape($s) }
        $xml.LoadXml("<toast><visual><binding template=`"ToastGeneric`"><text>$(& $esc $title)</text><text>$(& $esc $text)</text></binding></visual></toast>")
        $app = '{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}\WindowsPowerShell\v1.0\powershell.exe'
        [Windows.UI.Notifications.ToastNotificationManager]::CreateToastNotifier($app).Show([Windows.UI.Notifications.ToastNotification]::new($xml))
    } catch { Log "notification failed: $($_.Exception.Message)" }
}

New-Item -ItemType Directory -Force $Mine, $Inbox | Out-Null
$token = (Get-Content (Join-Path $Mine 'owner.token') -Raw).Trim()
try {
    $list = [Text.Encoding]::UTF8.GetString([HsaRelay]::Call('GET', "$Relay/inbox", $token)) | ConvertFrom-Json
} catch { Log "relay not reachable: $($_.Exception.Message)"; exit 0 }

foreach ($r in @($list)) {
    if (-not $r -or $r.id -notmatch '^[0-9a-f]{16}$') { continue }
    $folder = $null
    try {
        $when = [DateTimeOffset]::FromUnixTimeSeconds([long]$r.time).LocalDateTime
        $who = if ($r.name) { $r.name } else { 'unknown player' }
        $safe = ($who -replace '[\x00-\x1f\\/:*?"<>|\[\]]', '_').Trim(' ', '.')
        if (-not $safe) { $safe = 'unknown player' }
        $folder = Join-Path $Inbox ("{0:yyyy-MM-dd HH.mm} {1}" -f $when, $safe)
        $n = 2; $base = $folder; while (Test-Path -LiteralPath $folder) { $folder = "$base ($n)"; $n++ }
        New-Item -ItemType Directory -Force -Path $folder | Out-Null
        $zip = Join-Path $folder 'report.zip'
        [IO.File]::WriteAllBytes($zip, [HsaRelay]::Call('GET', "$Relay/inbox/$($r.id)", $token))
        try {
            Expand-Archive -LiteralPath $zip -DestinationPath $folder -Force
            Remove-Item -LiteralPath $zip -Force
        } catch {
            Log "report $($r.id) archive invalid, kept raw zip at $zip ($($_.Exception.Message))"
        }
        [void][HsaRelay]::Call('DELETE', "$Relay/inbox/$($r.id)", $token)
        Log "report $($r.id) from $who saved to $folder"
        $note = if ($r.note) { $r.note } else { '(no description)' }
        $ver = if ($r.version) { " (mod $($r.version))" } else { '' }
        Notify "Hearthstone Access problem report from $who$ver" "$note`nSaved in Documents\HSA reports\$(Split-Path $folder -Leaf)"
    } catch {
        if ($folder -and (Test-Path -LiteralPath $folder)) { Remove-Item -LiteralPath $folder -Recurse -Force -ErrorAction SilentlyContinue }
        Log "report $($r.id) failed: $($_.Exception.Message)"
    }
}
