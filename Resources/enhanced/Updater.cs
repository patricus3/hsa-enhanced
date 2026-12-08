using System;
using System.Collections;
using System.Diagnostics;
using System.IO;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;
using System.Threading;
using HSAEnhanced.Core;
using UnityEngine;

namespace HSAEnhanced
{
    // F5: check GitHub for a newer release. If up to date, speaks the current version;
    // if a newer release exists, launches the platform updater (prompt.ps1 / hsa-watch.sh)
    // which verifies the SHA-256 checksum, closes Hearthstone, and installs the update.
    static class Updater
    {
        const string Host = "github.com";
        const int Port = 443;
        const string PathLatest = "/patricus3/hsa-enhanced/releases/latest";

        static bool s_busy;

        internal static readonly HSAEnhanced.Core.Key Bind = HSAEnhanced.Core.Key.Of(KeyCode.F5);

        internal static void Start()
        {
            if (s_busy) { Speech.Say(Speech.S("HSA_ENHANCED_UPDATE_BUSY"), true); return; }
            s_busy = true;
            Log.Info("update: checking");
            Speech.Say(Speech.S("HSA_ENHANCED_UPDATE_CHECKING"), true);
            Jobs.Run(Check());
        }

        static IEnumerator Check()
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

            if (string.IsNullOrEmpty(latest))
            {
                s_busy = false;
                why = string.IsNullOrEmpty(why) ? "unknown error" : why;
                Log.Info("update: check failed: " + why);
                Speech.Say(Speech.S("HSA_ENHANCED_UPDATE_FAILED", why), true);
                yield break;
            }

            string cleanInstalled = StripV(installed);
            string cleanLatest = StripV(latest);
            if (!IsNewer(cleanLatest, cleanInstalled))
            {
                s_busy = false;
                string shown = string.IsNullOrEmpty(cleanInstalled) ? cleanLatest : cleanInstalled;
                Log.Info("update: up to date (installed=" + cleanInstalled + ", latest=" + cleanLatest + ")");
                Speech.Say(Speech.S("HSA_ENHANCED_UPDATE_LATEST", shown), true);
                yield break;
            }

            Log.Info("update: newer version available (" + cleanInstalled + " -> " + cleanLatest + ")");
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
            why = null;
            using (var tcp = new TcpClient())
            {
                var ar = tcp.BeginConnect(Host, Port, null, null);
                if (!ar.AsyncWaitHandle.WaitOne(15000)) { why = "connection timed out"; return null; }
                tcp.EndConnect(ar);
                var net = tcp.GetStream();
                net.ReadTimeout = 15000;
                net.WriteTimeout = 15000;
                // Only reads the public redirect Location header to compare version numbers;
                // the actual download and SHA-256 verification are done by the OS updater script.
                using (var tls = new SslStream(net, false, (sender, cert, chain, errors) => cert != null))
                {
                    tls.ReadTimeout = 15000;
                    tls.WriteTimeout = 15000;
                    tls.AuthenticateAsClient(Host, null, SslProtocols.Tls12, false);
                    var req = "HEAD " + PathLatest + " HTTP/1.1\r\n"
                        + "Host: " + Host + "\r\n"
                        + "User-Agent: HearthstoneAccessEnhanced-Updater\r\n"
                        + "Connection: close\r\n\r\n";
                    var bytes = Encoding.ASCII.GetBytes(req);
                    tls.Write(bytes, 0, bytes.Length);
                    tls.Flush();

                    var answer = new MemoryStream();
                    var buf = new byte[4096];
                    int n;
                    while (answer.Length < 16384 && (n = tls.Read(buf, 0, buf.Length)) > 0) answer.Write(buf, 0, n);
                    var text = Encoding.UTF8.GetString(answer.ToArray());
                    foreach (var raw in text.Split('\n'))
                    {
                        var line = raw.Trim();
                        if (!line.StartsWith("Location:", StringComparison.OrdinalIgnoreCase)) continue;
                        int tagIdx = line.LastIndexOf("/tag/", StringComparison.OrdinalIgnoreCase);
                        if (tagIdx < 0) continue;
                        var tag = line.Substring(tagIdx + 5).Trim();
                        if (tag.Length > 0) return tag;
                    }
                    why = "unexpected server response";
                    return null;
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
            s = s.Trim();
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
