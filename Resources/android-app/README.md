# Hearthstone Access Mobile

This is a native Android app. Tap **Download and install latest Hearthstone from APKPure** to download the full current Hearthstone XAPK, check its SHA-256 against the APKPure listing, and install the base APK plus device splits through Android's Package Installer. This downloads and installs the game itself; the accessibility service is included in the same app. No PC, ADB, FusionCore, or separate plugin is required.

Android requires the user to approve installs from this app and confirm each package install/update. The app cannot silently install or replace Hearthstone.

## Accessibility setup

After installing the app, enable **Hearthstone Access Mobile** in Android Settings > Accessibility. Open Hearthstone and use the strip on the left edge:

- Swipe up or left to move backward; swipe down or right to move forward.
- Tap to speak the selected control; double tap to activate it.
- Two finger tap performs Android Back; long press reads help.

Unity screens that expose accessible Android nodes can be navigated and read. Hearthstone's Unity/IL2CPP screens may expose few or no nodes; in that case, the service cannot infer card or board content from the game's rendered pixels. This APK does not modify Blizzard's signed game files.

## Update

The app can install an Android patcher APK named `HearthstoneAccessMobile.apk` from this project's latest stable GitHub release, and it can update Hearthstone from APKPure. Android will show the appropriate install confirmation dialogs. The app updater only accepts packages signed with the same key as the installed app.

## Build

The project uses Android SDK Platform 35 and Build Tools 36.0.0. Build instructions and signing-key handling are in `build.ps1`.
