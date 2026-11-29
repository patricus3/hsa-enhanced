# Android accessibility patcher

This is a separate Android path for Hearthstone's IL2CPP build. It uses the open-source [FusionCore](https://github.com/All-Of-Us-Mods/FusionCore) loader and a small BepInEx IL2CPP plugin; the Windows and macOS Mono.Cecil patcher is not used on Android.

The plugin adds a narrow control strip at the left edge of the screen. Touches elsewhere continue to work as normal. Gestures on the strip are:

- Swipe up or left: move to the previous visible Unity selectable control.
- Swipe down or right: move to the next visible Unity selectable control.
- Tap: read the selected control.
- Double tap: activate the selected control.
- Two finger tap: activate a visible Back, Cancel, or Close control when one exists.
- Long press: speak gesture help.

This Android path is an early preview. It navigates visible Unity controls and speaks their labels; it does not yet read Hearthstone's board state, cards, or match announcements. FusionCore compatibility and gesture behavior need confirmation on real target devices.

Labels come from visible Unity UI text, and speech uses Android's system text-to-speech voice. This is an initial mobile UI navigation layer; it does not yet read Hearthstone's board state, cards, or match announcements like the desktop mod.

## Requirements

- Windows 11, PowerShell 7, .NET 10 SDK, and Android platform tools (`adb`).
- An Android 9+ arm64 device with USB debugging enabled.
- FusionCore installed on the device. FusionCore is a separate community loader; its compatibility with Hearthstone needs to be confirmed on the target device.
- Run Hearthstone once through FusionCore before building the plugin so it generates the Unity interop assemblies.

## Install Hearthstone

Download and verify the latest APKPure XAPK, then install its APK splits over USB:

```powershell
.\Resources\android\patch-android.ps1 -DownloadLatest -InstallGame
```

The script checks the XAPK SHA-256 against APKPure's listing before extracting or installing it. Use `-UpdateAll` to update the patcher from this project's latest stable GitHub release, FusionCore from its latest stable GitHub release, Hearthstone from APKPure, and the accessibility plugin. FusionCore's APK and the project's Android patcher asset are checked against the SHA-256 digests GitHub publishes. Updating Hearthstone asks before stopping a running game. You can update components separately with `-UpdatePatcher`, `-UpdateFusionCore`, `-UpdateGame`, or `-UpdateAccessibility`.

## Build and install the accessibility plugin

After launching Hearthstone through FusionCore once, pull the per-game BepInEx folder from the device. FusionCore's default external folder is shown below; adjust it if your installation uses a different location.

```powershell
adb pull /sdcard/FusionCore/com.blizzard.wtcg.hearthstone/BepInEx Resources\android\framework
.\Resources\android\patch-android.ps1 `
  -XapkPath "$env:TEMP\HearthstoneAccessAndroid\Hearthstone-latest.xapk" `
  -BepInExDir Resources\android\framework `
  -InstallPlugin
```

Then launch Hearthstone from FusionCore. The plugin is installed at `BepInEx/plugins/HSAAndroid.dll` in FusionCore's per-game folder. Pass `-RemoteBepInExDir` if that folder differs from the default.

`patch-android.ps1 -XapkPath <file> -InstallGame` can install a previously downloaded XAPK without downloading it again. If APKPure changes its page format and checksum detection fails, pass the displayed checksum with `-Sha256`. Patcher updates install into `%LOCALAPPDATA%\HearthstoneAccess\AndroidPatcher`; start the updated script from there to use it on later runs.
