package com.devin.tvplayer;

import android.app.Activity;
import android.content.Intent;
import android.content.SharedPreferences;
import android.media.AudioManager;
import android.media.MediaCodecInfo;
import android.media.MediaCodecList;
import android.media.MediaPlayer;
import android.net.Uri;
import android.os.Bundle;
import android.os.Handler;
import android.os.PowerManager;
import android.view.KeyEvent;
import android.view.SurfaceHolder;
import android.view.SurfaceView;
import android.view.View;
import android.view.ViewGroup;
import android.widget.AdapterView;
import android.widget.ArrayAdapter;
import android.widget.FrameLayout;
import android.widget.ListView;
import android.widget.TextView;

import org.json.JSONArray;
import org.json.JSONObject;

import java.io.File;
import java.io.FileOutputStream;
import java.io.FileWriter;
import java.io.InputStream;
import java.io.OutputStream;
import java.io.PrintWriter;
import java.net.HttpURLConnection;
import java.net.Inet4Address;
import java.net.InetAddress;
import java.net.NetworkInterface;
import java.net.ServerSocket;
import java.net.Socket;
import java.net.URL;
import java.net.URLEncoder;
import java.util.ArrayList;
import java.util.Arrays;
import java.util.Comparator;
import java.util.Enumeration;
import java.util.List;

/**
 * TVPlay：海尔老电视（Android 5.1）用的极简遥控器播放器。
 * 列表 = 在线视频（chat-proxy /api/math-videos，电脑出新片即出，不用拷贝）
 *       + /sdcard 本地 mp4/ts/mkv/m4v。
 * 遥控：方向键选择/快进快退/音量，OK 暂停，返回回列表。
 * 控制口 :7755 —— GET /play?url= /pause /resume /toggle /stop /seek?ms= /vol?pct=
 *              /codecs /status /list /refresh；POST /upload?name= 传文件到 /sdcard。
 * 深链：tvplay://x?url=<编码后的地址> 直接开播。
 * 在线源地址在 /sdcard/tvplayer.conf 写 remote=http://<电脑>:8787，缺省 192.168.1.7。
 */
public class MainActivity extends Activity implements SurfaceHolder.Callback {

    private static final int HTTP_PORT = 7755;
    private static final String LOG_PATH = "/sdcard/tvplay_crash.log";
    private static final String CONF_PATH = "/sdcard/tvplayer.conf";
    private static final String DEFAULT_REMOTE = "http://192.168.1.7:8787";
    private static final long SAVE_PERIOD_MS = 2000;
    private static final long DONE_PCT = 95;

    private SurfaceView sv;
    private SurfaceHolder holder;
    private ListView fileList;
    private ArrayAdapter<String> adapter;
    private TextView osd;
    private final List<String> srcs = new ArrayList<String>(); // 与列表行一一对应的播放地址
    private final List<String> remoteTitles = new ArrayList<String>();
    private final List<String> remoteSrcs = new ArrayList<String>();

    private SharedPreferences prefs;
    private Handler ui;
    private PowerManager.WakeLock wl;

    private MediaPlayer mp;
    private String curSrc = "";
    private String curTitle = "";
    private boolean prepared = false;
    private boolean finished = false;

    private volatile boolean running = true;
    private volatile boolean listVisible = false;
    private volatile boolean surfaceReady = false;
    private volatile boolean nosurface = false;
    private ServerSocket http;
    private String remoteBase = DEFAULT_REMOTE;

    // ---------- 生命周期 ----------

    @Override
    protected void onCreate(Bundle savedInstanceState) {
        super.onCreate(savedInstanceState);
        getWindow().addFlags(0x80 /* FLAG_KEEP_SCREEN_ON */);
        PowerManager pm = (PowerManager) getSystemService(POWER_SERVICE);
        wl = pm.newWakeLock(PowerManager.SCREEN_BRIGHT_WAKE_LOCK | PowerManager.ON_AFTER_RELEASE, "tvplay:wake");
        ui = new Handler();
        prefs = getSharedPreferences("tvplay", 0);

        FrameLayout root = new FrameLayout(this);
        sv = new SurfaceView(this);
        holder = sv.getHolder();
        holder.setType(SurfaceHolder.SURFACE_TYPE_PUSH_BUFFERS); // 老设备 MediaPlayer 出画面必须
        holder.addCallback(this);
        root.addView(sv, new FrameLayout.LayoutParams(-1, -1));

        adapter = new ArrayAdapter<String>(this, android.R.layout.simple_list_item_1, new ArrayList<String>());
        fileList = new ListView(this);
        fileList.setBackgroundColor(0xE6000000);
        fileList.setAdapter(adapter);
        fileList.setOnItemClickListener(new AdapterView.OnItemClickListener() {
            @Override
            public void onItemClick(AdapterView<?> parent, View view, int pos, long id) {
                if (pos >= 0 && pos < srcs.size()) play(srcs.get(pos), adapter.getItem(pos));
            }
        });
        fileList.setVisibility(View.GONE);
        root.addView(fileList, new FrameLayout.LayoutParams(-1, -1));

        osd = new TextView(this);
        osd.setTextColor(0xFFFFFFFF);
        osd.setTextSize(16);
        osd.setBackgroundColor(0x88000000);
        osd.setPadding(28, 14, 28, 14);
        FrameLayout.LayoutParams olp = new FrameLayout.LayoutParams(-2, -2);
        olp.leftMargin = 30;
        olp.topMargin = 20;
        root.addView(osd, olp);

        setContentView(root);

        readConf();
        refreshList();
        handleIntent(getIntent());
        startHttp();
    }

    @Override
    protected void onNewIntent(Intent intent) {
        super.onNewIntent(intent);
        handleIntent(intent);
    }

    @Override
    protected void onDestroy() {
        running = false;
        try { if (http != null) http.close(); } catch (Exception ignored) {}
        releasePlayer();
        try { if (wl.isHeld()) wl.release(); } catch (Exception ignored) {}
        super.onDestroy();
    }

    private void handleIntent(Intent it) {
        if (it == null) return;
        Uri d = it.getData();
        if (d != null && "tvplay".equals(d.getScheme())) {
            String url = d.getQueryParameter("url");
            if (url != null && url.length() > 0) play(url, url);
        }
    }

    // ---------- 配置 ----------

    private void readConf() {
        try {
            byte[] buf = new byte[4096];
            InputStream in = new java.io.FileInputStream(CONF_PATH);
            int n = in.read(buf);
            in.close();
            for (String line : new String(buf, 0, Math.max(0, n), "UTF-8").split("\\r?\\n")) {
                line = line.trim();
                if (line.startsWith("remote=")) {
                    String v = line.substring(7).trim();
                    if (v.length() > 0) remoteBase = v.replaceAll("/+$", "");
                }
            }
        } catch (Exception ignored) {}
    }

    // ---------- 列表 ----------

    private void refreshList() {
        new Thread(new Runnable() {
            public void run() {
                final List<String> labels = new ArrayList<String>();
                final List<String> paths = new ArrayList<String>();
                scanLocal(labels, paths);
                ui.post(new Runnable() { public void run() { applyList(labels, paths); } });
                // 在线列表网络拉取，拉到后再整体替换一次
                fetchRemote();
                final List<String> labels2 = new ArrayList<String>();
                final List<String> paths2 = new ArrayList<String>();
                synchronized (remoteTitles) {
                    for (int i = 0; i < remoteTitles.size(); i++) {
                        labels2.add(remoteTitles.get(i) + marker(remoteSrcs.get(i)));
                        paths2.add(remoteSrcs.get(i));
                    }
                }
                labels2.addAll(labels);
                paths2.addAll(paths);
                ui.post(new Runnable() { public void run() { applyList(labels2, paths2); } });
            }
        }, "refresh").start();
    }

    private void applyList(List<String> labels, List<String> paths) {
        adapter.clear();
        adapter.addAll(labels);
        srcs.clear();
        srcs.addAll(paths);
        if (!listVisible) showList();
        else osd("选择视频播放 (" + srcs.size() + ")  http://" + localIp() + ":" + HTTP_PORT);
    }

    private void scanLocal(List<String> labels, List<String> paths) {
        File[] fs = new File("/sdcard").listFiles();
        if (fs == null) return;
        Arrays.sort(fs, new Comparator<File>() {
            public int compare(File a, File b) { return a.getName().compareToIgnoreCase(b.getName()); }
        });
        for (File f : fs) {
            String n = f.getName().toLowerCase();
            if (!f.isFile()) continue;
            if (!(n.endsWith(".mp4") || n.endsWith(".ts") || n.endsWith(".mkv") || n.endsWith(".m4v"))) continue;
            labels.add(f.getName() + marker(f.getAbsolutePath()));
            paths.add(f.getAbsolutePath());
        }
    }

    private void fetchRemote() {
        List<String> titles = new ArrayList<String>();
        List<String> srcList = new ArrayList<String>();
        HttpURLConnection c = null;
        try {
            c = (HttpURLConnection) new URL(remoteBase + "/api/math-videos").openConnection();
            c.setConnectTimeout(5000);
            c.setReadTimeout(8000);
            InputStream in = c.getInputStream();
            java.io.ByteArrayOutputStream bos = new java.io.ByteArrayOutputStream();
            byte[] b = new byte[8192];
            for (int n; (n = in.read(b)) >= 0; ) bos.write(b, 0, n);
            in.close();
            JSONObject root = new JSONObject(new String(bos.toByteArray(), "UTF-8"));
            JSONArray items = root.optJSONArray("items");
            if (items != null) {
                for (int i = 0; i < items.length(); i++) {
                    JSONObject it = items.optJSONObject(i);
                    if (it == null) continue;
                    String source = it.optString("source", "local");
                    if ("bilibili".equals(source)) continue; // 原生播放器放不了 B 站 iframe
                    String playUrl;
                    if ("url".equals(source)) {
                        playUrl = it.optString("url", "");
                    } else {
                        playUrl = remoteBase + "/api/math-videos/file?id=" + URLEncoder.encode(it.optString("id", ""), "UTF-8");
                    }
                    if (playUrl.length() == 0) continue;
                    String tag = repoTag(it.optString("repo", ""), it.optString("lesson", ""));
                    String title = it.optString("title", "");
                    String lesson = it.optString("lesson", "");
                    if (lesson.length() > 0 && !tag.equals(lesson)) title = lesson + "/" + title;
                    titles.add("【" + tag + "】" + title);
                    srcList.add(playUrl);
                }
            }
        } catch (Exception e) {
            evlog("fetchRemote " + e);
        }
        synchronized (remoteTitles) {
            remoteTitles.clear();
            remoteTitles.addAll(titles);
            remoteSrcs.clear();
            remoteSrcs.addAll(srcList);
        }
    }

    private static String repoTag(String repo, String lesson) {
        if ("phil_video_build".equals(repo)) return "数学";
        if ("mech_video_build".equals(repo)) return "机原";
        if ("online".equals(repo)) return lesson.length() > 0 ? lesson : "在线";
        return repo.length() > 0 ? repo : "在线";
    }

    /** 「 [已看完]」/「 [N%]」进度角标，键就是 src 串（本地路径或 http 都行） */
    private String marker(String src) {
        long pos = prefs.getLong(src, 0);
        long dur = prefs.getLong(src + ".d", 0);
        if (pos <= 5000 || dur <= 0) return "";
        int pct = (int) (pos * 100 / dur);
        return pct >= DONE_PCT ? "  [已看完]" : "  [" + pct + "%]";
    }

    // ---------- 播放 ----------

    private void play(final String src, final String label) {
        releasePlayer();
        curSrc = src;
        curTitle = label;
        prepared = false;
        finished = false;
        evlog("start src=[" + src + "]");
        try {
            mp = new MediaPlayer();
            mp.setDataSource(src);
            if (!nosurface && surfaceReady) mp.setDisplay(holder);
            mp.setAudioStreamType(AudioManager.STREAM_MUSIC);
            mp.setOnPreparedListener(new MediaPlayer.OnPreparedListener() {
                public void onPrepared(MediaPlayer m) {
                    prepared = true;
                    long dur = m.getDuration();
                    long resume = prefs.getLong(src, 0);
                    if (resume > 5000 && resume < dur - 10000) m.seekTo((int) resume);
                    m.start();
                    try { if (!wl.isHeld()) wl.acquire(); } catch (Exception ignored) {}
                    osd(label);
                    startSaver();
                }
            });
            mp.setOnErrorListener(new MediaPlayer.OnErrorListener() {
                public boolean onError(MediaPlayer m, int what, int extra) {
                    evlog("player error " + what + "/" + extra);
                    osd("播放错误 " + what);
                    return true;
                }
            });
            mp.setOnCompletionListener(new MediaPlayer.OnCompletionListener() {
                public void onCompletion(MediaPlayer m) {
                    evlog("completed");
                    finished = true;
                    savePos(m.getDuration());
                    releasePlayer();
                    showList();
                }
            });
            mp.prepareAsync();
            osd("加载中… " + label);
            if (listVisible) hideList();
        } catch (Exception e) {
            evlog("play fail " + e);
            osd("播放失败 " + e.getMessage());
        }
    }

    private void releasePlayer() {
        savePos();
        try {
            if (mp != null) { mp.reset(); mp.release(); mp = null; }
        } catch (Exception ignored) {}
        prepared = false;
        try { if (wl.isHeld()) wl.release(); } catch (Exception ignored) {}
    }

    private void savePos() { if (prepared && mp != null) savePos(mp.getDuration()); }

    private void savePos(long dur) {
        if (curSrc.length() == 0) return;
        long pos = 0;
        try { if (mp != null) pos = mp.getCurrentPosition(); } catch (Exception ignored) {}
        prefs.edit().putLong(curSrc, finished ? dur : pos).putLong(curSrc + ".d", dur).apply();
    }

    private void startSaver() {
        ui.postDelayed(new Runnable() {
            public void run() {
                if (prepared && mp != null) {
                    savePos();
                    ui.postDelayed(this, SAVE_PERIOD_MS);
                }
            }
        }, SAVE_PERIOD_MS);
    }

    private void seek(int deltaMs) {
        if (prepared && mp != null) {
            int t = mp.getCurrentPosition() + deltaMs;
            int dur = mp.getDuration();
            if (t < 0) t = 0;
            if (dur > 0 && t > dur) t = dur;
            mp.seekTo(t);
            osd((deltaMs > 0 ? "快进 " : "快退 ") + Math.abs(deltaMs / 1000) + "s  " + fmt(t));
            savePos();
        }
    }

    private void toggle() {
        if (!prepared || mp == null) return;
        if (mp.isPlaying()) { mp.pause(); osd("暂停"); }
        else { mp.start(); osd("继续"); }
        savePos();
    }

    private void vol(int step) {
        AudioManager am = (AudioManager) getSystemService(AUDIO_SERVICE);
        int max = am.getStreamMaxVolume(AudioManager.STREAM_MUSIC);
        int cur = am.getStreamVolume(AudioManager.STREAM_MUSIC);
        int nv = Math.max(0, Math.min(max, cur + step));
        am.setStreamVolume(AudioManager.STREAM_MUSIC, nv, 0);
        osd("音量 " + nv * 100 / max + "%");
    }

    private void volPct(int pct) {
        AudioManager am = (AudioManager) getSystemService(AUDIO_SERVICE);
        int max = am.getStreamMaxVolume(AudioManager.STREAM_MUSIC);
        int nv = Math.max(0, Math.min(100, pct)) * max / 100;
        am.setStreamVolume(AudioManager.STREAM_MUSIC, nv, 0);
    }

    private static String fmt(int ms) {
        int s = ms / 1000;
        return String.format("%d:%02d", s / 60, s % 60);
    }

    // ---------- 列表显隐 ----------

    private void showList() {
        listVisible = true;
        fileList.setVisibility(View.VISIBLE);
        fileList.requestFocus();
        osd("选择视频播放 (" + srcs.size() + ")  http://" + localIp() + ":" + HTTP_PORT);
    }

    private void hideList() {
        listVisible = false;
        fileList.setVisibility(View.GONE);
    }

    // ---------- 按键 ----------

    @Override
    public boolean onKeyDown(int code, KeyEvent e) {
        evlog("keyDown code=" + code + " list=" + listVisible + " player=" + prepared);
        switch (code) {
            case KeyEvent.KEYCODE_BACK:
                if (listVisible) return super.onKeyDown(code, e); // 列表态按返回 = 退出
                releasePlayer();
                showList();
                return true;
            case KeyEvent.KEYCODE_DPAD_CENTER:
            case KeyEvent.KEYCODE_ENTER:
                if (listVisible) return super.onKeyDown(code, e);
                toggle();
                return true;
            case KeyEvent.KEYCODE_DPAD_LEFT:
                if (!listVisible) { seek(-10000); return true; }
                break;
            case KeyEvent.KEYCODE_DPAD_RIGHT:
                if (!listVisible) { seek(10000); return true; }
                break;
            case KeyEvent.KEYCODE_DPAD_UP:
                if (!listVisible) { vol(1); return true; }
                break;
            case KeyEvent.KEYCODE_DPAD_DOWN:
                if (!listVisible) { vol(-1); return true; }
                break;
            case KeyEvent.KEYCODE_VOLUME_UP:
                vol(1);
                return true;
            case KeyEvent.KEYCODE_VOLUME_DOWN:
                vol(-1);
                return true;
            case KeyEvent.KEYCODE_MENU:
                if (listVisible) hideList(); else showList();
                return true;
            case KeyEvent.KEYCODE_MEDIA_PLAY_PAUSE:
                toggle();
                return true;
        }
        return super.onKeyDown(code, e);
    }

    // ---------- Surface ----------

    public void surfaceCreated(SurfaceHolder h) { surfaceReady = true; }
    public void surfaceChanged(SurfaceHolder h, int f, int w, int ht) {}
    public void surfaceDestroyed(SurfaceHolder h) {
        evlog("surfaceDestroyed");
        surfaceReady = false;
        releasePlayer();
    }

    // ---------- HTTP 控制口 ----------

    private void startHttp() {
        new Thread(new Runnable() {
            public void run() {
                try {
                    http = new ServerSocket(HTTP_PORT);
                    while (running) {
                        final Socket s = http.accept();
                        new Thread(new Runnable() { public void run() { handle(s); } }).start();
                    }
                } catch (Exception e) {
                    if (running) osd("HTTP错误: " + e.getMessage());
                }
            }
        }, "http").start();
    }

    private static String arg(String q, String name) {
        for (String kv : q.split("&")) {
            int i = kv.indexOf('=');
            if (i > 0 && kv.substring(0, i).equals(name)) {
                try { return java.net.URLDecoder.decode(kv.substring(i + 1), "UTF-8"); }
                catch (Exception e) { return kv.substring(i + 1); }
            }
        }
        return null;
    }

    private void handle(Socket s) {
        String resp = "ok";
        try {
            InputStream in = s.getInputStream();
            StringBuilder sb = new StringBuilder();
            for (int b; (b = in.read()) != -1; ) {
                sb.append((char) b);
                String t = sb.toString();
                if (t.endsWith("\r\n\r\n") || t.endsWith("\n\n")) break;
            }
            String[] lines = sb.toString().split("\r?\n");
            String req = lines.length > 0 ? lines[0] : "";
            int contentLength = 0;
            for (String l : lines) {
                int i = l.indexOf(':');
                if (i > 0 && l.substring(0, i).trim().equalsIgnoreCase("Content-Length")) {
                    try { contentLength = Integer.parseInt(l.substring(i + 1).trim()); } catch (Exception ignored) {}
                }
            }
            if (req.startsWith("POST /upload")) {
                resp = doUpload(req, in, contentLength);
            } else if (req.startsWith("GET ")) {
                String pathq = req.substring(4, req.indexOf(' ', 4));
                String path = pathq.contains("?") ? pathq.substring(0, pathq.indexOf('?')) : pathq;
                String query = pathq.contains("?") ? pathq.substring(pathq.indexOf('?') + 1) : "";
                resp = route(path, query);
            }
            OutputStream out = s.getOutputStream();
            byte[] body = resp.getBytes("UTF-8");
            out.write(("HTTP/1.0 200 OK\r\nContent-Type: text/plain; charset=utf-8\r\nContent-Length: " + body.length + "\r\n\r\n").getBytes("UTF-8"));
            out.write(body);
            out.flush();
        } catch (Exception e) {
            evlog("handle " + e);
        } finally {
            try { s.close(); } catch (Exception ignored) {}
        }
    }

    private String route(String path, String q) {
        if ("/play".equals(path)) {
            final String url = arg(q, "url");
            String dec = arg(q, "dec");
            nosurface = "1".equals(arg(q, "nosurface"));
            if (url != null) {
                ui.post(new Runnable() { public void run() { play(url, url); } });
                return "ok";
            }
            return "need url";
        }
        if ("/pause".equals(path)) {
            ui.post(new Runnable() { public void run() { if (prepared && mp != null) mp.pause(); } });
            return "ok";
        }
        if ("/resume".equals(path)) {
            ui.post(new Runnable() { public void run() { if (prepared && mp != null) mp.start(); } });
            return "ok";
        }
        if ("/toggle".equals(path)) {
            ui.post(new Runnable() { public void run() { toggle(); } });
            return "ok";
        }
        if ("/stop".equals(path)) {
            ui.post(new Runnable() { public void run() { releasePlayer(); showList(); } });
            return "ok";
        }
        if ("/seek".equals(path)) {
            String ms = arg(q, "ms");
            if (ms != null) {
                final int t = Integer.parseInt(ms);
                ui.post(new Runnable() { public void run() { seek(t); } });
            }
            return "ok";
        }
        if ("/vol".equals(path)) {
            String pct = arg(q, "pct");
            if (pct != null) {
                final int p = Integer.parseInt(pct);
                ui.post(new Runnable() { public void run() { volPct(p); } });
            }
            return "ok";
        }
        if ("/codecs".equals(path)) {
            StringBuilder o = new StringBuilder();
            int n = MediaCodecList.getCodecCount();
            for (int i = 0; i < n; i++) {
                MediaCodecInfo ci = MediaCodecList.getCodecInfoAt(i);
                o.append(ci.isEncoder() ? "ENC " : "DEC ").append(ci.getName());
                for (String t : ci.getSupportedTypes()) o.append(" [").append(t).append("]");
                o.append("\n");
            }
            return o.toString();
        }
        if ("/refresh".equals(path)) {
            refreshList();
            return "ok";
        }
        if ("/list".equals(path)) {
            StringBuilder o = new StringBuilder("[");
            synchronized (srcs) {
                for (int i = 0; i < srcs.size(); i++) {
                    if (i > 0) o.append(",");
                    o.append("{\"title\":\"").append(jsonEsc(adapter.getItem(i))).append("\",\"url\":\"").append(jsonEsc(srcs.get(i))).append("\"}");
                }
            }
            return o.append("]").toString();
        }
        if ("/status".equals(path)) {
            int pos = -1, dur = -1;
            boolean playing = false;
            try {
                if (prepared && mp != null) {
                    pos = mp.getCurrentPosition();
                    dur = mp.getDuration();
                    playing = mp.isPlaying();
                }
            } catch (Exception ignored) {}
            return "{\"pos\":" + pos + ",\"dur\":" + dur + ",\"playing\":" + playing + ",\"url\":\"" + jsonEsc(curSrc) + "\"}";
        }
        return "unknown: " + path;
    }

    private String doUpload(String req, InputStream in, int contentLength) throws Exception {
        String q = req.contains("?") ? req.substring(req.indexOf('?') + 1) : "";
        int sp = q.indexOf(' ');
        if (sp > 0) q = q.substring(0, sp);
        String name = arg(q, "name");
        if (name == null || name.contains("/") || name.contains("..")) return "bad name";
        final File f = new File("/sdcard/" + name);
        FileOutputStream fos = new FileOutputStream(f);
        byte[] buf = new byte[65536];
        int got = 0;
        long t0 = System.currentTimeMillis();
        while (got < contentLength) {
            int want = Math.min(buf.length, contentLength - got);
            int n = in.read(buf, 0, want);
            if (n < 0) break;
            fos.write(buf, 0, n);
            got += n;
            if (System.currentTimeMillis() - t0 > 800) {
                t0 = System.currentTimeMillis();
                final int pct = contentLength > 0 ? got * 100 / contentLength : 0;
                final int g = got, cl = contentLength;
                ui.post(new Runnable() {
                    public void run() { osd("上传 " + g / 1048576 + "/" + cl / 1048576 + "MB " + pct + "%"); }
                });
            }
        }
        fos.close();
        boolean done = got == contentLength;
        osd("上传" + (done ? "完成 " : "中断 ") + got / 1048576 + "MB " + name);
        if (listVisible) refreshList();
        return "{\"written\":" + got + ",\"file\":\"" + jsonEsc(name) + "\"}";
    }

    private static String jsonEsc(String s) {
        return s.replace("\\", "\\\\").replace("\"", "\\\"");
    }

    // ---------- 杂项 ----------

    private void osd(final String s) {
        ui.post(new Runnable() { public void run() { osd.setText(s); } });
    }

    private String localIp() {
        try {
            for (Enumeration<NetworkInterface> e = NetworkInterface.getNetworkInterfaces(); e.hasMoreElements(); ) {
                for (Enumeration<InetAddress> a = e.nextElement().getInetAddresses(); a.hasMoreElements(); ) {
                    InetAddress ia = a.nextElement();
                    if (!ia.isLoopbackAddress() && ia instanceof Inet4Address) return ia.getHostAddress();
                }
            }
        } catch (Exception ignored) {}
        return "?";
    }

    private static void evlog(String s) {
        try {
            FileWriter w = new FileWriter(LOG_PATH, true);
            w.append(new java.util.Date().toString()).append(" ").append(s).append("\n");
            w.close();
        } catch (Exception ignored) {}
    }
}
