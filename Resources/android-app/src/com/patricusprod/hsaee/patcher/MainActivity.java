package com.patricusprod.hsaee.patcher;

import android.app.Activity;
import android.app.PendingIntent;
import android.content.Intent;
import android.content.pm.PackageInstaller;
import android.net.Uri;
import android.os.Bundle;
import android.provider.Settings;
import android.view.View;
import android.widget.Button;
import android.widget.LinearLayout;
import android.widget.ProgressBar;
import android.widget.ScrollView;
import android.widget.TextView;

import org.json.JSONArray;
import org.json.JSONObject;

import java.io.File;
import java.io.FileOutputStream;
import java.io.InputStream;
import java.io.OutputStream;
import java.net.HttpURLConnection;
import java.net.URL;
import java.security.MessageDigest;
import java.util.ArrayList;
import java.util.Locale;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;
import java.util.regex.Matcher;
import java.util.regex.Pattern;
import java.util.zip.ZipEntry;
import java.util.zip.ZipFile;

public final class MainActivity extends Activity {
    static final String EXTRA_INSTALL_MESSAGE = "install_message";
    static final String EXTRA_UPDATE_PATCHER = "update_patcher";
    static final String PREFS = "mobile_installer";
    static final String PREF_UPDATE_PATCHER_AFTER_GAME = "update_patcher_after_game";
    private static final String GAME_PACKAGE = "com.blizzard.wtcg.hearthstone";
    private static final String APKPURE_PAGE = "https://apkpure.net/hearth-stone-android/com.blizzard.wtcg.hearthstone/download";
    private static final String APKPURE_XAPK = "https://d.apkpure.net/b/XAPK/com.blizzard.wtcg.hearthstone?version=latest";
    private static final String RELEASE_API = "https://api.github.com/repos/patricus3/hsa-enhanced/releases/latest";
    private static final String PATCHER_APK = "HearthstoneAccessMobile.apk";
    private final ExecutorService worker = Executors.newSingleThreadExecutor();
    private TextView status;
    private ProgressBar progress;

    @Override public void onCreate(Bundle state) {
        super.onCreate(state);
        buildUi();
        String message = getIntent().getStringExtra(EXTRA_INSTALL_MESSAGE);
        if (message != null) say(message);
        if (getIntent().getBooleanExtra(EXTRA_UPDATE_PATCHER, false)) updatePatcher();
    }

    @Override protected void onNewIntent(Intent intent) {
        super.onNewIntent(intent);
        setIntent(intent);
        String message = intent.getStringExtra(EXTRA_INSTALL_MESSAGE);
        if (message != null) say(message);
        if (intent.getBooleanExtra(EXTRA_UPDATE_PATCHER, false)) updatePatcher();
    }

    private void buildUi() {
        int pad = dp(20);
        LinearLayout column = new LinearLayout(this);
        column.setOrientation(LinearLayout.VERTICAL);
        column.setPadding(pad, pad, pad, pad);
        column.setBackgroundColor(0xff101820);
        TextView title = new TextView(this);
        title.setText("Hearthstone Access Mobile");
        title.setTextSize(25);
        title.setTextColor(0xffffffff);
        title.setPadding(0, 0, 0, dp(10));
        column.addView(title);
        TextView intro = new TextView(this);
        intro.setText("Download the full latest Hearthstone package from APKPure, install or update it, then enable touch accessibility. Android will ask you to approve each install.");
        intro.setTextSize(16);
        intro.setTextColor(0xffe1e8ef);
        intro.setPadding(0, 0, 0, dp(14));
        column.addView(intro);
        progress = new ProgressBar(this, null, android.R.attr.progressBarStyleHorizontal);
        progress.setIndeterminate(true);
        progress.setVisibility(View.GONE);
        column.addView(progress, new LinearLayout.LayoutParams(-1, dp(6)));
        addButton(column, "Download and install latest Hearthstone from APKPure", () -> installGame());
        addButton(column, "Update accessibility app", () -> updatePatcher());
        addButton(column, "Update everything", () -> updateEverything());
        addButton(column, "Enable touch accessibility", () -> startActivity(new Intent(Settings.ACTION_ACCESSIBILITY_SETTINGS)));
        addButton(column, "Install permission settings", () -> startActivity(new Intent(Settings.ACTION_MANAGE_UNKNOWN_APP_SOURCES, Uri.parse("package:" + getPackageName()))));
        status = new TextView(this);
        status.setTextColor(0xffffffff);
        status.setTextSize(15);
        status.setPadding(0, dp(12), 0, 0);
        column.addView(status);
        ScrollView scroll = new ScrollView(this);
        scroll.addView(column);
        setContentView(scroll);
    }

    private void addButton(LinearLayout parent, String label, Runnable action) {
        Button button = new Button(this);
        button.setText(label);
        button.setTextSize(16);
        button.setOnClickListener(v -> action.run());
        LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(-1, -2);
        lp.topMargin = dp(8);
        parent.addView(button, lp);
    }

    private int dp(int value) { return Math.round(value * getResources().getDisplayMetrics().density); }
    private void say(String text) { runOnUiThread(() -> status.setText(text)); }
    private void busy(boolean value) { runOnUiThread(() -> progress.setVisibility(value ? View.VISIBLE : View.GONE)); }

    private void installGame() { installGame(false); }

    private void updateEverything() { installGame(true); }

    private void installGame(boolean thenUpdatePatcher) {
        if (!getPackageManager().canRequestPackageInstalls()) {
            say("Allow installs from Hearthstone Access Mobile in Android settings, then tap Install / update Hearthstone again.");
            startActivity(new Intent(Settings.ACTION_MANAGE_UNKNOWN_APP_SOURCES, Uri.parse("package:" + getPackageName())));
            return;
        }
        getSharedPreferences(PREFS, MODE_PRIVATE).edit().putBoolean(PREF_UPDATE_PATCHER_AFTER_GAME, thenUpdatePatcher).apply();
        work("Reading the APKPure listing…", () -> {
            String expected = fetchApkPureSha256();
            File xapk = new File(getCacheDir(), "hearthstone-latest.xapk");
            say("Downloading Hearthstone. This is a large XAPK; keep the app open on Wi-Fi.");
            download(APKPURE_XAPK, xapk);
            String actual = sha256(xapk);
            if (!actual.equalsIgnoreCase(expected)) throw new Exception("APKPure SHA-256 mismatch. The download was not installed.");
            say("Checksum verified. Preparing the device-specific APK splits…");
            installXapk(xapk);
        });
    }

    private void updatePatcher() {
        if (!getPackageManager().canRequestPackageInstalls()) {
            say("Allow installs from this app in Android settings, then tap Update accessibility app again.");
            startActivity(new Intent(Settings.ACTION_MANAGE_UNKNOWN_APP_SOURCES, Uri.parse("package:" + getPackageName())));
            return;
        }
        work("Checking the latest stable GitHub release…", () -> {
            JSONObject release = new JSONObject(readUrl(RELEASE_API));
            if (release.optBoolean("draft") || release.optBoolean("prerelease")) throw new Exception("GitHub did not return a stable release.");
            int availableVersion = versionCode(release.optString("tag_name"));
            if (availableVersion <= getPackageManager().getPackageInfo(getPackageName(), 0).getLongVersionCode()) {
                say("The accessibility app is already up to date.");
                return;
            }
            JSONArray assets = release.getJSONArray("assets");
            JSONObject apk = null;
            for (int i = 0; i < assets.length(); i++) {
                JSONObject item = assets.getJSONObject(i);
                if (PATCHER_APK.equals(item.optString("name"))) { apk = item; break; }
            }
            if (apk == null) throw new Exception("The latest GitHub release has no " + PATCHER_APK + " asset yet.");
            String digest = apk.optString("digest");
            if (!digest.matches("(?i)^sha256:[0-9a-f]{64}$")) throw new Exception("GitHub did not provide a SHA-256 for the app package.");
            File file = new File(getCacheDir(), PATCHER_APK);
            download(apk.getString("browser_download_url"), file);
            if (!sha256(file).equalsIgnoreCase(digest.substring(7))) throw new Exception("GitHub SHA-256 mismatch. The update was not installed.");
            say("Verified GitHub app update. Android will ask you to confirm it.");
            installSingleApk(file);
        });
    }

    private void work(String initial, ThrowingRunnable task) {
        say(initial);
        busy(true);
        worker.execute(() -> {
            try { task.run(); }
            catch (Exception e) {
                getSharedPreferences(PREFS, MODE_PRIVATE).edit().putBoolean(PREF_UPDATE_PATCHER_AFTER_GAME, false).apply();
                say("Could not finish: " + e.getMessage());
            }
            finally { busy(false); }
        });
    }

    private String fetchApkPureSha256() throws Exception {
        String html = readUrl(APKPURE_PAGE);
        Matcher matcher = Pattern.compile("(?is)(?:SHA[- ]?256|sha256)[^0-9a-f]{0,500}([0-9a-f]{64})").matcher(html);
        if (!matcher.find()) throw new Exception("Could not read the XAPK SHA-256 from APKPure. No APK was installed.");
        return matcher.group(1).toLowerCase(Locale.ROOT);
    }

    private int versionCode(String tag) throws Exception {
        Matcher matcher = Pattern.compile("^v?(\\d+)\\.(\\d+)\\.(\\d+)$").matcher(tag);
        if (!matcher.matches()) throw new Exception("Unexpected GitHub release version: " + tag);
        long code = Long.parseLong(matcher.group(1)) * 1000000L
                + Long.parseLong(matcher.group(2)) * 1000L + Long.parseLong(matcher.group(3));
        if (code > Integer.MAX_VALUE) throw new Exception("GitHub release version is too large for Android.");
        return (int) code;
    }

    private String readUrl(String address) throws Exception {
        HttpURLConnection connection = (HttpURLConnection) new URL(address).openConnection();
        connection.setConnectTimeout(20000);
        connection.setReadTimeout(30000);
        connection.setRequestProperty("User-Agent", "HearthstoneAccessMobile/1.0 (Android)");
        try (InputStream in = connection.getInputStream(); java.io.ByteArrayOutputStream out = new java.io.ByteArrayOutputStream()) {
            byte[] buffer = new byte[16384];
            int count;
            while ((count = in.read(buffer)) != -1) out.write(buffer, 0, count);
            return out.toString("UTF-8");
        } finally { connection.disconnect(); }
    }

    private void download(String address, File destination) throws Exception {
        HttpURLConnection connection = (HttpURLConnection) new URL(address).openConnection();
        connection.setConnectTimeout(20000);
        connection.setReadTimeout(60000);
        connection.setInstanceFollowRedirects(true);
        connection.setRequestProperty("User-Agent", "HearthstoneAccessMobile/1.0 (Android)");
        try (InputStream in = connection.getInputStream(); OutputStream out = new FileOutputStream(destination)) {
            byte[] buffer = new byte[65536];
            int count;
            long received = 0;
            while ((count = in.read(buffer)) != -1) { out.write(buffer, 0, count); received += count; if (received % (16L * 1024 * 1024) < buffer.length) say("Downloaded " + (received / (1024 * 1024)) + " MB…"); }
        } finally { connection.disconnect(); }
    }

    private String sha256(File file) throws Exception {
        MessageDigest digest = MessageDigest.getInstance("SHA-256");
        try (InputStream in = new java.io.FileInputStream(file)) {
            byte[] buffer = new byte[131072];
            int count;
            while ((count = in.read(buffer)) != -1) digest.update(buffer, 0, count);
        }
        StringBuilder result = new StringBuilder();
        for (byte value : digest.digest()) result.append(String.format(Locale.ROOT, "%02x", value & 255));
        return result.toString();
    }

    private void installXapk(File xapk) throws Exception {
        try (ZipFile zip = new ZipFile(xapk)) {
            ZipEntry manifestEntry = zip.getEntry("manifest.json");
            if (manifestEntry == null) throw new Exception("The downloaded file has no XAPK manifest.");
            JSONObject manifest;
            try (InputStream in = zip.getInputStream(manifestEntry); java.io.ByteArrayOutputStream out = new java.io.ByteArrayOutputStream()) {
                byte[] buffer = new byte[8192]; int count;
                while ((count = in.read(buffer)) != -1) out.write(buffer, 0, count);
                manifest = new JSONObject(out.toString("UTF-8"));
            }
            if (!GAME_PACKAGE.equals(manifest.optString("package_name"))) throw new Exception("Unexpected Android package in the APKPure archive.");
            JSONArray splits = manifest.getJSONArray("split_apks");
            ArrayList<ZipEntry> apks = new ArrayList<>();
            long total = 0;
            boolean hasArm64 = false;
            for (int i = 0; i < splits.length(); i++) {
                String name = splits.getJSONObject(i).optString("file");
                if (!name.matches("[A-Za-z0-9._-]+\\.apk")) continue;
                ZipEntry entry = zip.getEntry(name);
                if (entry == null) throw new Exception("XAPK manifest entry is missing: " + name);
                apks.add(entry); total += entry.getSize();
                if (name.equals("config.arm64_v8a.apk")) hasArm64 = true;
            }
            if (apks.size() < 2 || !hasArm64) throw new Exception("This installer currently requires the Hearthstone base APK and arm64 split.");
            PackageInstaller installer = getPackageManager().getPackageInstaller();
            PackageInstaller.SessionParams params = new PackageInstaller.SessionParams(PackageInstaller.SessionParams.MODE_FULL_INSTALL);
            params.setSize(total);
            int sessionId = installer.createSession(params);
            try (PackageInstaller.Session session = installer.openSession(sessionId)) {
                byte[] buffer = new byte[131072];
                for (ZipEntry apk : apks) {
                    say("Adding " + apk.getName() + " to Android's installer…");
                    try (InputStream in = zip.getInputStream(apk); OutputStream out = session.openWrite(apk.getName(), 0, apk.getSize())) {
                        int count; while ((count = in.read(buffer)) != -1) out.write(buffer, 0, count);
                        session.fsync(out);
                    }
                }
                commit(installer, session, sessionId);
            } catch (Exception e) { installer.abandonSession(sessionId); throw e; }
        }
    }

    private void installSingleApk(File apk) throws Exception {
        PackageInstaller installer = getPackageManager().getPackageInstaller();
        PackageInstaller.SessionParams params = new PackageInstaller.SessionParams(PackageInstaller.SessionParams.MODE_FULL_INSTALL);
        params.setSize(apk.length());
        int sessionId = installer.createSession(params);
        try (PackageInstaller.Session session = installer.openSession(sessionId); InputStream in = new java.io.FileInputStream(apk); OutputStream out = session.openWrite(apk.getName(), 0, apk.length())) {
            byte[] buffer = new byte[65536]; int count;
            while ((count = in.read(buffer)) != -1) out.write(buffer, 0, count);
            session.fsync(out);
            commit(installer, session, sessionId);
        } catch (Exception e) { installer.abandonSession(sessionId); throw e; }
    }

    private void commit(PackageInstaller installer, PackageInstaller.Session session, int sessionId) {
        Intent intent = new Intent(this, InstallStatusReceiver.class).setAction("com.patricusprod.hsaee.patcher.INSTALL_" + sessionId);
        int flags = PendingIntent.FLAG_UPDATE_CURRENT;
        if (android.os.Build.VERSION.SDK_INT >= 31) flags |= PendingIntent.FLAG_MUTABLE;
        PendingIntent callback = PendingIntent.getBroadcast(this, sessionId, intent, flags);
        session.commit(callback.getIntentSender());
        say("Android Package Installer is ready. Approve the install on screen.");
    }

    @Override protected void onDestroy() { super.onDestroy(); worker.shutdown(); }
    private interface ThrowingRunnable { void run() throws Exception; }
}
