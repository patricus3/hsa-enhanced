using System;
using System.Diagnostics;
using System.IO;
using HSAEnhanced.Core;
using UnityEngine;

namespace HSAEnhanced
{
    // Starts the user-confirmed handoff to Hearthstone Maccess from the accessible main menu.
    static class Replacement
    {
        internal static void Start()
        {
            if (Application.platform != RuntimePlatform.WindowsPlayer)
            {
                Speech.Say("The Hearthstone Maccess setup linked here is for Windows.", true);
                return;
            }

            string dataDir = Environment.GetEnvironmentVariable("HSA_DATA_DIR");
            if (string.IsNullOrEmpty(dataDir))
                dataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "HearthstoneAccess");
            string script = Path.Combine(dataDir, "replacement", "replace.ps1");
            if (!File.Exists(script))
            {
                Speech.Say("The replacement installer action is not available. Reinstall Hearthstone Access Enhanced first.", true);
                return;
            }

            try
            {
                string systemPowerShell = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell\\v1.0\\powershell.exe");
                var start = new ProcessStartInfo
                {
                    FileName = File.Exists(systemPowerShell) ? systemPowerShell : "powershell.exe",
                    Arguments = "-NoProfile -WindowStyle Hidden -ExecutionPolicy Bypass -File \"" + script + "\"",
                    UseShellExecute = true
                };
                Process.Start(start);
                Speech.Say("A confirmation dialog will ask whether to download and run the unsigned third-party Hearthstone Maccess setup. Hearthstone Access Enhanced is removed only after that setup succeeds.", true);
            }
            catch (Exception e)
            {
                Log.Error(e);
                Speech.Say("Could not start the replacement installer: " + e.Message, true);
            }
        }
    }
}
