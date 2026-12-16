package com.devin.tvplayer;

import android.app.AlarmManager;
import android.app.PendingIntent;
import android.content.BroadcastReceiver;
import android.content.Context;
import android.content.Intent;
import android.net.ConnectivityManager;
import android.os.SystemClock;

/**
 * 电视开机自启：收到 BOOT_COMPLETED 直接拉起播放器并带 autoplay_live=true，
 * MainActivity 列表一到位就自动播央视直播（上次看的台，没有就 CCTV-1）。
 * 电脑不开机也能用——频道表内置在 APK 里，直播流直连 CDN，不经 chat-proxy。
 *
 * 2026-12-15：这台海尔电视开机时 Home（com.haier.tv.menusetting）会抢焦点，
 * 光 startActivity 常常被顶到后面，所以再用 AlarmManager 的 getActivity 在
 * 20 秒、60 秒各补拉一次（5.1 上闹钟拉 Activity 不受后台启动限制）。
 */
public class BootReceiver extends BroadcastReceiver {
    private static final int REQ_BOOT_ALARM = 0x7B001;
    private static volatile boolean netBootLaunched = false;

    @Override
    public void onReceive(Context context, Intent intent) {
        if (intent == null) return;
        String action = intent.getAction();
        boolean boot = Intent.ACTION_BOOT_COMPLETED.equals(action)
                || "android.intent.action.QUICKBOOT_POWERON".equals(action)
                || "android.intent.action.HTC_QUICKBOOT_BOOT_COMPLETED".equals(action);
        // 这台海尔电视实测不给第三方应用发 BOOT_COMPLETED，但插电/遥控唤醒会发 SCREEN_ON/USER_PRESENT；
        // 屏幕亮起来就拉起播放器（等同「开机就播央视」）。
        boolean wake = Intent.ACTION_SCREEN_ON.equals(action)
                || Intent.ACTION_USER_PRESENT.equals(action);
        // 开机后网络连上时系统会发 CONNECTIVITY_CHANGE / WIFI 状态广播（非 protected，试这条早启动）
        boolean net = ConnectivityManager.CONNECTIVITY_ACTION.equals(action)
                || "android.net.wifi.WIFI_STATE_CHANGED".equals(action)
                || "android.net.wifi.STATE_CHANGE".equals(action);
        boolean netBoot = false;
        if (net) {
            long up = SystemClock.elapsedRealtime();
            log("net action=" + action + " up=" + (up / 1000) + "s");
            if (up < 5 * 60 * 1000L && !netBootLaunched) {
                netBootLaunched = true;
                netBoot = true;
            }
        }
        if (!boot && !wake && !netBoot) {
            return;
        }
        log("event action=" + action);
        if (wake) {
            // 唤醒时桌面可能还没起来，晚 6 秒再拉一次；顺带补一次 20 秒的，避免被桌面盖住
            scheduleActivity(context, 6000L, 0xa1);
            scheduleActivity(context, 20000L, 0xa2);
            return;
        }
        log("boot action=" + action);
        try {
            context.startActivity(launchIntent(context));
            log("startActivity ok");
        } catch (Exception e) {
            log("startActivity fail: " + e);
        }
        try {
            scheduleActivity(context, 20000L, 0);
            scheduleActivity(context, 60000L, 1);
            log("alarms set +20s/+60s");
        } catch (Exception e) {
            log("alarm fail: " + e);
        }
    }

    private void scheduleActivity(Context context, long delayMs, int req) {
        try {
            AlarmManager am = (AlarmManager) context.getSystemService(Context.ALARM_SERVICE);
            PendingIntent pi = PendingIntent.getActivity(context, REQ_BOOT_ALARM + req,
                    launchIntent(context), PendingIntent.FLAG_UPDATE_CURRENT);
            am.setExact(AlarmManager.RTC_WAKEUP, System.currentTimeMillis() + delayMs, pi);
        } catch (Exception e) {
            log("schedule " + delayMs + " fail: " + e);
        }
    }

    private static Intent launchIntent(Context context) {
        Intent it = new Intent(context, MainActivity.class);
        it.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK | Intent.FLAG_ACTIVITY_CLEAR_TOP);
        it.putExtra("autoplay_live", true);
        return it;
    }

    /** 写和 App 同一份事件日志（/sdcard/tvplay_crash.log），这台电视 logcat 是空的，只能落文件查 */
    private static void log(String msg) {
        java.io.FileWriter w = null;
        try {
            w = new java.io.FileWriter("/sdcard/tvplay_crash.log", true);
            String ts = new java.text.SimpleDateFormat("EEE MMM dd HH:mm:ss z yyyy", java.util.Locale.US)
                    .format(new java.util.Date());
            w.write(ts + " bootReceiver " + msg + "\n");
        } catch (Exception ignored) {
        } finally {
            try { if (w != null) w.close(); } catch (Exception ignored) {}
        }
    }
}
