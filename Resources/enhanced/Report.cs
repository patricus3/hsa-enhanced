using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using HSAEnhanced.Core;
using UnityEngine;

namespace HSAEnhanced
{
    // Ctrl+F1: report a problem. The player describes it (the game's text box; Escape cancels);
    // the logs of this game session and the one before it, the mod's own logs and the description
    // go to the mod author's relay as one zip, over TLS pinned to the relay's certificate. The relay
    // holds it in memory until the author's PC collects it (server/report-relay).
    static class Report
    {
        const string Url = "https://posix.live:47830/report";
        const string SubmitKey = "MWo4NawPuE7hlpc_B4AxpQCN";
        // SHA-256 of the relay's certificate (DER)
        const string CertSha256 = "A465696834EDED067EB961D76DFB8344DC2E4236FEEB8CBBC8F7AD3CE2B27970";
        const long MaxFile = 8L * 1024 * 1024;     // the end of a longer log
        const int MaxZip = 19 * 1024 * 1024;

        static bool s_busy;

        internal static readonly HSAEnhanced.Core.Key Bind = HSAEnhanced.Core.Key.WithCtrl(KeyCode.F1);

        internal static void Start()
        {
            if (s_busy) { Speech.Say(Speech.S("HSA_ENHANCED_REPORT_BUSY"), true); return; }
            Log.Info("report: asked");
            if (!TextInput.Ask(Speech.S("HSA_ENHANCED_REPORT_PROMPT"), note =>
                {
                    s_busy = true;
                    Speech.Say(Speech.S("HSA_ENHANCED_REPORT_SENDING"), true);
                    Jobs.Run(Send(note));
                },
                () => Speech.Say(Speech.S("HSA_ENHANCED_REPORT_CANCELLED"), true)))
                Speech.Say(Str.Unavailable, true);
        }

        static IEnumerator Send(string note)
        {
            // what is known only on the game's thread
            string name = "", version = "", game = "", system = "";
            try { var me = BnetPresenceMgr.Get() == null ? null : BnetPresenceMgr.Get().GetMyPlayer(); var tag = me == null ? null : me.GetBattleTag(); if (tag != null) name = tag.GetString(); } catch { }
            var dataDir = DataDir();
            try { version = File.ReadAllText(Path.Combine(dataDir, "release-version.txt")).Trim(); } catch { }
            try { game = Application.version; system = SystemInfo.operatingSystem; } catch { }
            var dataPath = Application.dataPath;
            Log.Info("report: collecting");

            // the zip, off the game's thread (reading and packing logs takes a moment)
            var header = new StringBuilder();
            header.AppendLine("Problem: " + note);
            header.AppendLine("BattleTag: " + name);
            header.AppendLine("Mod version: " + version);
            header.AppendLine("Game version: " + game);
            header.AppendLine("System: " + system);
            header.AppendLine("Sent: " + DateTime.UtcNow.ToString("u"));
            // packing and sending, off the game's thread (reading logs and the upload take a moment)
            bool ok = false; string why = null;
            var noteHead = note.Length > 300 ? note.Substring(0, 300) : note;
            // not Thread.IsAlive: the Mac game's stripped mscorlib doesn't have it
            var finished = new System.Threading.ManualResetEvent(false);
            var worker = new System.Threading.Thread(() =>
            {
                try
                {
                    var packed = Pack(header.ToString(), dataPath, dataDir);
                    if (packed.Length > MaxZip) { why = "logs too large"; return; }
                    Log.Info("report: sending " + packed.Length + " bytes");
                    ok = Upload(packed, name, noteHead, version, out why);
                }
                catch (Exception e) { while (e.InnerException != null) e = e.InnerException; why = e.Message; }
                finally { finished.Set(); }
            });
            worker.IsBackground = true;
            worker.Start();
            while (!finished.WaitOne(0)) yield return null;
            finished.Close();
            Done(ok, why);
        }

        // POST to the relay over TLS, trusted only with the relay's own certificate. The game's
        // copies of .NET's HTTP clients are stripped down, so this writes the request itself
        const string Host = "posix.live";
        const int Port = 47830;

        static bool Upload(byte[] zip, string name, string note, string version, out string why)
        {
            why = null;
            using (var tcp = new System.Net.Sockets.TcpClient())
            {
                var ar = tcp.BeginConnect(Host, Port, null, null);
                if (!ar.AsyncWaitHandle.WaitOne(15000)) { why = "connection timed out"; return false; }
                tcp.EndConnect(ar);
                var net = tcp.GetStream();
                net.ReadTimeout = 30000;
                net.WriteTimeout = 30000;
                using (var tls = new System.Net.Security.SslStream(net, false, (sender, cert, chain, errors) => Matches(cert)))
                {
                    tls.ReadTimeout = 30000;
                    tls.WriteTimeout = 30000;
                    tls.AuthenticateAsClient(Host, null, System.Security.Authentication.SslProtocols.Tls12, false);
                    var head = new StringBuilder();
                    head.Append("POST /report HTTP/1.1\r\n");
                    head.Append("Host: " + Host + ":" + Port + "\r\n");
                    head.Append("Content-Type: application/zip\r\n");
                    head.Append("Content-Length: " + zip.Length + "\r\n");
                    head.Append("X-HSA-Key: " + SubmitKey + "\r\n");
                    head.Append("X-HSA-Name: " + B64(name) + "\r\n");
                    head.Append("X-HSA-Note: " + B64(note) + "\r\n");
                    head.Append("X-HSA-Version: " + B64(version) + "\r\n");
                    head.Append("Connection: close\r\n\r\n");
                    var bytes = Encoding.ASCII.GetBytes(head.ToString());
                    tls.Write(bytes, 0, bytes.Length);
                    tls.Write(zip, 0, zip.Length);
                    tls.Flush();
                    // the status line and whatever the relay says
                    var answer = new MemoryStream();
                    var buf = new byte[4096];
                    int n;
                    while (answer.Length < 65536 && (n = tls.Read(buf, 0, buf.Length)) > 0) answer.Write(buf, 0, n);
                    var text = Encoding.UTF8.GetString(answer.ToArray());
                    var firstLine = text.Split('\n')[0].Trim();
                    if (firstLine.Contains(" 200 ")) return true;
                    int body = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                    why = (firstLine.Length > 9 ? firstLine.Substring(9) : firstLine) + (body >= 0 ? " " + text.Substring(body + 4).Trim() : "");
                    return false;
                }
            }
        }

        static bool Matches(System.Security.Cryptography.X509Certificates.X509Certificate cert)
        {
            if (cert == null) return false;
            try
            {
                using (var sha = SHA256.Create())
                    return BitConverter.ToString(sha.ComputeHash(cert.GetRawCertData())).Replace("-", "") == CertSha256;
            }
            catch { return false; }
        }

        static void Done(bool ok, string why)
        {
            s_busy = false;
            Log.Info("report: " + (ok ? "sent" : "failed: " + why));
            Speech.Say(ok ? Speech.S("HSA_ENHANCED_REPORT_SENT") : Speech.S("HSA_ENHANCED_REPORT_FAILED", why), true);
        }

        static string B64(string s) { return Convert.ToBase64String(Encoding.UTF8.GetBytes(s ?? "")); }

        // the mod's data folder: Windows' ProgramData, the Mac's Application Support
        static string DataDir()
        {
            var env = Environment.GetEnvironmentVariable("HSA_DATA_DIR");
            if (!string.IsNullOrEmpty(env)) return env;
            if (Application.platform == RuntimePlatform.OSXPlayer)
                return Path.Combine(Environment.GetEnvironmentVariable("HOME") ?? "", "Library/Application Support/HearthstoneAccess");
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "HearthstoneAccess");
        }

        // the game's Logs folder: next to the game (a few folders up from its data)
        static string GameLogs(string dataPath)
        {
            var dir = new DirectoryInfo(dataPath);
            for (int i = 0; i < 4 && dir != null; i++, dir = dir.Parent)
            {
                var logs = Path.Combine(dir.FullName, "Logs");
                if (Directory.Exists(logs) && Directory.GetDirectories(logs, "Hearthstone_*").Length > 0) return logs;
            }
            return null;
        }

        static byte[] Pack(string header, string dataPath, string data)
        {
            var files = new List<KeyValuePair<string, byte[]>>();
            files.Add(new KeyValuePair<string, byte[]>("report.txt", Encoding.UTF8.GetBytes(header)));
            var logs = GameLogs(dataPath);
            if (logs != null)
            {
                var sessions = new List<DirectoryInfo>(); foreach (var d in Directory.GetDirectories(logs, "Hearthstone_*")) sessions.Add(new DirectoryInfo(d));
                sessions.Sort((a, b) => b.LastWriteTimeUtc.CompareTo(a.LastWriteTimeUtc));
                for (int i = 0; i < sessions.Count && i < 2; i++)
                    foreach (var f in Directory.GetFiles(sessions[i].FullName))
                        Add(files, "game/" + sessions[i].Name + "/" + Path.GetFileName(f), f);
            }
            if (!string.IsNullOrEmpty(data) && Directory.Exists(data))
            {
                foreach (var f in Directory.GetFiles(data, "*.txt")) Add(files, "mod/" + Path.GetFileName(f), f);
                var modLogs = Path.Combine(data, "logs");
                if (Directory.Exists(modLogs))
                    foreach (var f in Directory.GetFiles(modLogs)) Add(files, "mod/logs/" + Path.GetFileName(f), f);
            }
            return Zip.Write(files);
        }

        // a log the game is still writing: read shared, the end of it when it is long
        static void Add(List<KeyValuePair<string, byte[]>> files, string name, string path)
        {
            try
            {
                using (var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    long start = Math.Max(0, s.Length - MaxFile);
                    s.Seek(start, SeekOrigin.Begin);
                    var buf = new byte[s.Length - start];
                    int read = 0, n;
                    while (read < buf.Length && (n = s.Read(buf, read, buf.Length - read)) > 0) read += n;
                    if (read < buf.Length) Array.Resize(ref buf, read);
                    files.Add(new KeyValuePair<string, byte[]>(name, buf));
                }
            }
            catch (Exception e) { Log.Warn("report: skipped " + name + ": " + e.Message); }
        }
    }

    // A plain zip (deflate), as Windows' Explorer and the Mac's Archive Utility open it
    static class Zip
    {
        static uint[] s_crc;

        static uint Crc32(byte[] data)
        {
            if (s_crc == null)
            {
                var t = new uint[256];
                for (uint i = 0; i < 256; i++)
                {
                    uint c = i;
                    for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
                    t[i] = c;
                }
                s_crc = t;
            }
            uint crc = 0xFFFFFFFFu;
            foreach (var b in data) crc = s_crc[(crc ^ b) & 0xFF] ^ (crc >> 8);
            return crc ^ 0xFFFFFFFFu;
        }

        internal static byte[] Write(List<KeyValuePair<string, byte[]>> files)
        {
            var now = DateTime.Now;
            ushort time = (ushort)((now.Hour << 11) | (now.Minute << 5) | (now.Second / 2));
            ushort date = (ushort)(((now.Year - 1980) << 9) | (now.Month << 5) | now.Day);
            using (var outStream = new MemoryStream())
            using (var w = new BinaryWriter(outStream))
            {
                var central = new MemoryStream();
                var cw = new BinaryWriter(central);
                foreach (var f in files)
                {
                    var name = Encoding.UTF8.GetBytes(f.Key);
                    byte[] packed;
                    using (var ms = new MemoryStream())
                    {
                        var d = new DeflateStream(ms, CompressionMode.Compress);
                        d.Write(f.Value, 0, f.Value.Length);
                        d.Close();
                        packed = ms.ToArray();
                    }
                    uint crc = Crc32(f.Value);
                    uint offset = (uint)outStream.Position;
                    // local header
                    w.Write(0x04034b50u); w.Write((ushort)20); w.Write((ushort)0x0800); w.Write((ushort)8);
                    w.Write(time); w.Write(date); w.Write(crc); w.Write((uint)packed.Length); w.Write((uint)f.Value.Length);
                    w.Write((ushort)name.Length); w.Write((ushort)0); w.Write(name); w.Write(packed);
                    // central directory entry
                    cw.Write(0x02014b50u); cw.Write((ushort)20); cw.Write((ushort)20); cw.Write((ushort)0x0800); cw.Write((ushort)8);
                    cw.Write(time); cw.Write(date); cw.Write(crc); cw.Write((uint)packed.Length); cw.Write((uint)f.Value.Length);
                    cw.Write((ushort)name.Length); cw.Write((ushort)0); cw.Write((ushort)0); cw.Write((ushort)0); cw.Write((ushort)0);
                    cw.Write(0u); cw.Write(offset); cw.Write(name);
                }
                cw.Flush();
                uint centralStart = (uint)outStream.Position;
                var dir = central.ToArray();
                w.Write(dir);
                // end of central directory
                w.Write(0x06054b50u); w.Write((ushort)0); w.Write((ushort)0);
                w.Write((ushort)files.Count); w.Write((ushort)files.Count);
                w.Write((uint)dir.Length); w.Write(centralStart); w.Write((ushort)0);
                w.Flush();
                return outStream.ToArray();
            }
        }
    }
}
