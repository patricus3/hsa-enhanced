package com.patricusprod.hsaee.patcher;

import android.content.BroadcastReceiver;
import android.content.Context;
import android.content.Intent;
import android.content.pm.PackageInstaller;

public final class InstallStatusReceiver extends BroadcastReceiver {
    @Override public void onReceive(Context context, Intent intent) {
        int status = intent.getIntExtra(PackageInstaller.EXTRA_STATUS, PackageInstaller.STATUS_FAILURE);
        if (status == PackageInstaller.STATUS_PENDING_USER_ACTION) {
            Intent confirmation = intent.getParcelableExtra(Intent.EXTRA_INTENT);
            if (confirmation != null) {
                confirmation.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK);
                context.startActivity(confirmation);
            }
            return;
        }
        String message = status == PackageInstaller.STATUS_SUCCESS
                ? "Installation completed."
                : "Installation did not complete: " + intent.getStringExtra(PackageInstaller.EXTRA_STATUS_MESSAGE);
        boolean updatePatcher = context.getSharedPreferences(MainActivity.PREFS, Context.MODE_PRIVATE)
                .getBoolean(MainActivity.PREF_UPDATE_PATCHER_AFTER_GAME, false);
        context.getSharedPreferences(MainActivity.PREFS, Context.MODE_PRIVATE)
                .edit().putBoolean(MainActivity.PREF_UPDATE_PATCHER_AFTER_GAME, false).apply();
        updatePatcher &= status == PackageInstaller.STATUS_SUCCESS;
        Intent activity = new Intent(context, MainActivity.class)
                .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK | Intent.FLAG_ACTIVITY_SINGLE_TOP)
                .putExtra(MainActivity.EXTRA_INSTALL_MESSAGE, message)
                .putExtra(MainActivity.EXTRA_UPDATE_PATCHER, updatePatcher);
        context.startActivity(activity);
    }
}
