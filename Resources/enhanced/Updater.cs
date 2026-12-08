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
using HSAEnhanced.Core;
using UnityEngine;

namespace HSAEnhanced
{
    // F5: check GitHub for a newer release (Shift+F5: force reinstall/repatch latest release).
    // Uses api.github.com (uncached, live tag_name) with github.com/releases/latest redirect as fallback.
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
            if (s_busy) { Speech.Say(Speech.S("HSA_ENHANCED_UPDATE_BUSY"), true); return; }
            s_busy = true;
            Log.Info("update: checking (force=" + force + ")");
            Speech.Say(Speech.S("HSA_ENHANCED_UPDATE_CHECKING"), true);
            Jobs.Run(Check(force));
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

            s_busy = false;
            Speech.Say(Speech.S("HSA_ENHANCED_UPDATE_STARTING", cleanLatest), true);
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
                    var script = Path.Combine(dataDir, "src/hsa-watch.sh");
                    if (!File.Exists(script)) { error = "updater script not found"; return false; }
                    var psi = new ProcessStartInfo();
                    psi.FileName = "/bin/bash";
                    psi.Arguments = "\"" + script + "\" --force-update";
                    psi.UseShellExecute = false;
                    psi.CreateNoWindow = true;
                    Process.Start(psi);
                    return true;
                }
                else
                {
                    var script = Path.Combine(dataDir, "src\\windows\\prompt.ps1");
                    if (!File.Exists(script)) { error = "updater script not found"; return false; }
                    var psi = new ProcessStartInfo();
                    psi.FileName = "powershell.exe";
                    psi.Arguments = "-NoProfile -NonInteractive -ExecutionPolicy Bypass -WindowStyle Hidden -File \"" + script + "\" -Force";
                    psi.UseShellExecute = false;
                    psi.CreateNoWindow = true;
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
