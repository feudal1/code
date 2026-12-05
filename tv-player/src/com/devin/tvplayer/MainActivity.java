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
import android.view.MotionEvent;
import android.view.SurfaceHolder;
import android.view.SurfaceView;
import android.view.View;
import android.view.ViewGroup;
import android.widget.AbsListView;
import android.widget.AdapterView;
import android.widget.ArrayAdapter;
import android.widget.FrameLayout;
import android.widget.LinearLayout;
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
 * 十个列表页，列表态 ←→ 切换：片库（conf 源 + /sdcard 本地）/ 教学(chat-proxy) / B站推荐 / B站知识区 / B站搜「人工智能」 / B站生活区 / B站美食圈 / B站动物圈 / 美剧(vod 采集接口，剧单→点进去选集) / 美国电影(vod)。
 * 遥控：方向键选择/快进快退/音量，OK 暂停，返回回列表。
 * 控制口 :7755 —— GET /play?url= /pause /resume /toggle /stop /seek?ms= /vol?pct=
 *              /codecs /status /list /refresh /update；POST /upload?name= 传文件到 /sdcard。
 * 深链：tvplay://x?url=<编码后的地址> 直接开播。
 * 在线配置 /sdcard/tvplayer.conf（每行一条，# 注释）：
 *   remote=<base>   chat-proxy 教学视频接口；不写或写 remote=auto 时从 Gist/latest.json 自动找电脑地址
 *   list=<url>      通用播放列表，可多条：m3u（#EXTINF 名/group-title 分组）或 JSON [{title,url}]
 *   url=<地址>[|<标题>]  单条在线片源
 */
public class MainActivity extends Activity implements SurfaceHolder.Callback {

    private static final int HTTP_PORT = 7755;
    private static final String LOG_PATH = "/sdcard/tvplay_crash.log";
    private static final String CONF_PATH = "/sdcard/tvplayer.conf";
    private static final String DEFAULT_REMOTE = "http://192.168.1.7:8787";
    private static final String[] LATEST_URLS = {
            "https://gist.githubusercontent.com/feudal1/23062ac03eb13fccda5fdf845ec27258/raw/latest.json",
            "https://feudal.ifree.page/latest.json",
            "http://feudal.ifree.page/latest.json",
    };
    private static final long SAVE_PERIOD_MS = 2000;
    private static final long DONE_PCT = 95;
    private static final String UPDATE_MANIFEST_URL = "https://gitee.com/feudal_1/code/releases/download/apks/apks.json";
    private static final String UPDATE_APK_URL = "https://gitee.com/feudal_1/code/releases/download/apks/tvplay.apk";
    private static final String UPDATE_TMP_PATH = "/sdcard/tvplay_update.apk.tmp";
    private static final String UPDATE_APK_PATH = "/sdcard/tvplay_update.apk";
    private static final long UPDATE_PERIOD_MS = 6 * 60 * 60 * 1000L;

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
    private volatile String remoteBase = DEFAULT_REMOTE;
    private boolean confRemote = false;
    private String confRemoteBase = "";
    private String failedConfBase = "";
    private String discoveredRemote = "";
    private volatile boolean remoteDiscovering = false;
    private final List<String> listUrls = new ArrayList<String>();
    private final List<String> directItems = new ArrayList<String>(); // "title|src"
    private String curKey = ""; // 进度存档 key（B站条目用 bili:// 而不是会过期的 cdn 地址）

    // 十个列表页：片库 / 教学 / B站推荐 / B站知识区 / B站搜「人工智能」 / B站生活区 / B站美食圈 / B站动物圈 / 美剧 / 美国电影；列表态 ←→ 切页
    private static final String[] TAB_NAMES = {"片库", "教学", "推荐", "知识", "AI", "生活", "美食", "萌宠", "美剧", "电影"};
    private static final String AI_KEYWORD = "人工智能";
    // 推荐页续拉随机换分区，避免 popular 榜单十几页翻完永远重复
    private static final int[] ZONE_POOL = {1, 3, 4, 36, 160, 188, 211, 119, 129, 177, 181, 5, 217, 223, 234};
    private static final int[] LIFE_RID = {160, 211}; // 生活=rid160 / 美食=rid211；萌宠用搜索（动物圈217 newlist 恒空，B站分区接口里这区已废）
    private static final String DEFAULT_VOD = "https://api.wujinapi.me/api.php/provide/vod";
    private static final String VOD_JSZY = "https://jszyapi.com/api.php/provide/vod"; // 第二个采集站（极速）
    // vod 片源表：每行 {api 基址(空串=conf 的 vod=), 想要的分类名}；type_name 先精确再包含匹配，每页随机挑一源
    private static final String VOD_ZUIDA = "https://api.zuidapi.com/api.php/provide/vod"; // 最大资源：实测有 1080p 变体流
    private static final String VOD_HUYA = "https://www.huyaapi.com/api.php/provide/vod"; // 虎牙：playlist 快、真 1080p
    private static final String VOD_JINYING = "https://jinyingzy.com/api.php/provide/vod"; // 金鹰：playlist 快、真 1080p
    private static final String VOD_NIUNIU = "https://api.niuniuzy.me/api.php/provide/vod"; // 牛牛：1080p，有 Netflix 分类
    private static final String[][] VOD_DRAMA = {
            {VOD_HUYA, "欧美剧"}, {VOD_JINYING, "欧美剧"},
            {VOD_NIUNIU, "Netflix自制剧"}, {VOD_NIUNIU, "欧美剧"},
            {VOD_ZUIDA, "Netflix自制剧"}, {VOD_ZUIDA, "欧美剧"},
            {"", "美国剧"}, {VOD_JSZY, "欧美剧"},
    };
    private static final String[][] VOD_MOVIE = {
            {VOD_NIUNIU, "Netflix电影"}, {VOD_ZUIDA, "Netflix电影"},
            {VOD_HUYA, "动作片"}, {VOD_HUYA, "科幻片"},
            {VOD_JINYING, "动作片"}, {VOD_JINYING, "科幻片"},
            {"", "Netflix电影"}, {VOD_JSZY, "科幻片"},
    };
    private int tab = 0;
    private String vodBase = DEFAULT_VOD;
    private static String biliSessdata = "";
    private String biliFallbackSrc = "";
    private String biliFallbackLabel = "";
    @SuppressWarnings("unchecked")
    private final List<String>[] tabLabels = new List[]{new ArrayList<String>(), new ArrayList<String>(), new ArrayList<String>(), new ArrayList<String>(), new ArrayList<String>(), new ArrayList<String>(), new ArrayList<String>(), new ArrayList<String>(), new ArrayList<String>(), new ArrayList<String>()};
    @SuppressWarnings("unchecked")
    private final List<String>[] tabSrcs = new List[]{new ArrayList<String>(), new ArrayList<String>(), new ArrayList<String>(), new ArrayList<String>(), new ArrayList<String>(), new ArrayList<String>(), new ArrayList<String>(), new ArrayList<String>(), new ArrayList<String>(), new ArrayList<String>()};
    @SuppressWarnings("unchecked")
    private final java.util.Set<String>[] tabSeen = new java.util.Set[]{new java.util.HashSet<String>(), new java.util.HashSet<String>(), new java.util.HashSet<String>(), new java.util.HashSet<String>(), new java.util.HashSet<String>(), new java.util.HashSet<String>(), new java.util.HashSet<String>(), new java.util.HashSet<String>(), new java.util.HashSet<String>(), new java.util.HashSet<String>()};
    private final boolean[] tabLoaded = new boolean[10];
    private final int[] tabPage = new int[10];    // 最近拉到第几页（可续页用）
    private final int[] tabMaxPage = new int[10];
    private volatile boolean loadingMore = false;
    private volatile boolean inEpPicker = false; // vod 页点进某部片看分集/源中
    /** "基址|分类名" → type_id（""=该站没有这分类），探测结果缓存复用 */
    private final java.util.Map<String, String> vodTypeCache = new java.util.HashMap<String, String>();
    /** vod://<vod_id> → {集名, 播放地址}[] 分集表（美剧页点进去再选集） */
    private final java.util.Map<String, java.util.List<String[]>> vodMap = new java.util.HashMap<String, java.util.List<String[]>>();
    private TextView tabBar;
    private View listBox;
    private volatile boolean updateChecking = false;
    private final Runnable updateTick = new Runnable() {
        public void run() {
            if (!running) return;
            startUpdateCheck(false);
            if (ui != null) ui.postDelayed(this, UPDATE_PERIOD_MS);
        }
    };

    // ---------- 生命周期 ----------

    @Override
    protected void onCreate(Bundle savedInstanceState) {
        super.onCreate(savedInstanceState);
        getWindow().addFlags(0x80 /* FLAG_KEEP_SCREEN_ON */);
        PowerManager pm = (PowerManager) getSystemService(POWER_SERVICE);
        wl = pm.newWakeLock(PowerManager.SCREEN_BRIGHT_WAKE_LOCK | PowerManager.ON_AFTER_RELEASE, "tvplay:wake");
        ui = new Handler();
        prefs = getSharedPreferences("tvplay", 0);
        discoveredRemote = normalizeBase(prefs.getString("discovered_remote", ""));

        FrameLayout root = new FrameLayout(this);
        sv = new SurfaceView(this);
        holder = sv.getHolder();
        holder.setType(SurfaceHolder.SURFACE_TYPE_PUSH_BUFFERS); // 老设备 MediaPlayer 出画面必须
        holder.addCallback(this);
        setupTouchControls();
        root.addView(sv, new FrameLayout.LayoutParams(-1, -1));

        adapter = new ArrayAdapter<String>(this, android.R.layout.simple_list_item_1, new ArrayList<String>()) {
            @Override
            public View getView(int position, View convertView, ViewGroup parent) {
                TextView row = (TextView) super.getView(position, convertView, parent);
                row.setTextColor(0xFFFFFFFF);
                row.setTextSize(16);
                row.setPadding(30, 20, 30, 20);
                return row;
            }
        };
        fileList = new ListView(this);
        fileList.setAdapter(adapter);
        fileList.setOnItemClickListener(new AdapterView.OnItemClickListener() {
            @Override
            public void onItemClick(AdapterView<?> parent, View view, int pos, long id) {
                if (pos < 0 || pos >= srcs.size()) return;
                String src = srcs.get(pos);
                if (src.length() == 0) return; // 提示占位行
                if (src.equals("back://")) exitEps();
                else if (src.startsWith("vod://")) showEps(src);
                else if (src.startsWith("bili://")) resolveBili(src, adapter.getItem(pos));
                else play(src, adapter.getItem(pos));
            }
        });
        fileList.setOnScrollListener(new AbsListView.OnScrollListener() {
            public void onScrollStateChanged(AbsListView v, int s) {}
            public void onScroll(AbsListView v, int first, int vis, int total) {
                if (total > 0 && first + vis >= total) loadMore(); // 滚到底续下一页
            }
        });
        LinearLayout box = new LinearLayout(this);
        box.setOrientation(LinearLayout.VERTICAL);
        box.setBackgroundColor(0xE6000000);
        LinearLayout tabRow = new LinearLayout(this);
        tabRow.setOrientation(LinearLayout.HORIZONTAL);
        TextView prevTab = makeTabButton("◀", -1);
        TextView nextTab = makeTabButton("▶", 1);
        tabBar = new TextView(this);
        tabBar.setTextColor(0xFF9CCC65);
        tabBar.setTextSize(17);
        tabBar.setPadding(16, 18, 16, 8);
        tabRow.addView(prevTab, new LinearLayout.LayoutParams(-2, -2));
        LinearLayout.LayoutParams tabLp = new LinearLayout.LayoutParams(0, -2);
        tabLp.weight = 1;
        tabRow.addView(tabBar, tabLp);
        tabRow.addView(nextTab, new LinearLayout.LayoutParams(-2, -2));
        box.addView(tabRow, new LinearLayout.LayoutParams(-1, -2));
        box.addView(fileList, new LinearLayout.LayoutParams(-1, -1));
        listBox = box;
        listBox.setVisibility(View.GONE);
        root.addView(listBox, new FrameLayout.LayoutParams(-1, -1));
        updateTabBar();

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
        startRemoteDiscovery();
        refreshList();
        handleIntent(getIntent());
        startHttp();
        startUpdateCheck(false);
        ui.postDelayed(updateTick, UPDATE_PERIOD_MS);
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
        listUrls.clear();
        directItems.clear();
        biliSessdata = "";
        String confBase = "";
        boolean forceAuto = false;
        try {
            byte[] buf = new byte[4096];
            InputStream in = new java.io.FileInputStream(CONF_PATH);
            int n = in.read(buf);
            in.close();
            for (String line : new String(buf, 0, Math.max(0, n), "UTF-8").split("\\r?\\n")) {
                line = line.trim();
                if (line.startsWith("#")) continue;
                if (line.startsWith("remote=")) {
                    String v = line.substring(7).trim();
                    if ("auto".equalsIgnoreCase(v)) forceAuto = true;
                    else if (v.length() > 0) confBase = normalizeBase(v);
                } else if (line.startsWith("list=")) {
                    String v = line.substring(5).trim();
                    if (v.length() > 0) listUrls.add(v);
                } else if (line.startsWith("vod=")) {
                    String v = line.substring(4).trim();
                    if (v.length() > 0) vodBase = v;
                } else if (line.startsWith("bili_sessdata=")) {
                    biliSessdata = line.substring(14).trim();
                } else if (line.startsWith("url=")) {
                    String v = line.substring(4).trim();
                    if (v.length() > 0) {
                        int p = v.indexOf('|');
                        String src = (p > 0 ? v.substring(0, p) : v).trim();
                        String title = p > 0 ? v.substring(p + 1).trim() : tail(src);
                        if (src.length() > 0) directItems.add(title + "|" + src);
                    }
                }
            }
        } catch (Exception ignored) {}
        if (!forceAuto && confBase.length() > 0) {
            confRemote = true;
            confRemoteBase = confBase;
            remoteBase = confBase.equals(failedConfBase) && discoveredRemote.length() > 0 ? discoveredRemote : confBase;
        } else {
            confRemote = false;
            confRemoteBase = "";
            failedConfBase = "";
            remoteBase = discoveredRemote.length() > 0 ? discoveredRemote : DEFAULT_REMOTE;
        }
    }

    private void startRemoteDiscovery() {
        if (remoteDiscovering) return;
        remoteDiscovering = true;
        new Thread(new Runnable() {
            public void run() {
                String found = "";
                try {
                    found = findRemoteBase();
                } catch (Exception e) {
                    evlog("startRemoteDiscovery " + e);
                } finally {
                    remoteDiscovering = false;
                }
                if (found.length() > 0) applyDiscoveredRemote(found);
            }
        }, "remote-discovery").start();
    }

    private String findRemoteBase() {
        String preferred = confRemote && confRemoteBase.length() > 0
                ? confRemoteBase
                : (discoveredRemote.length() > 0 ? discoveredRemote : DEFAULT_REMOTE);
        if (probeRemote(preferred)) return preferred;
        List<String> lan = new ArrayList<String>();
        List<String> tunnel = new ArrayList<String>();
        for (String u0 : LATEST_URLS) {
            String u = u0 + (u0.contains("?") ? "&" : "?") + "t=" + System.currentTimeMillis();
            String body = httpGet(u, true, 4000, 5000);
            if (body == null) continue;
            try {
                JSONObject o = new JSONObject(body.trim());
                addUnique(lan, lanBase(o));
                addUnique(tunnel, tunnelBase(o));
            } catch (Exception e) {
                evlog("latest parse " + u0 + " " + e);
            }
        }
        for (String base : lan) if (probeRemote(base)) return base;
        for (String base : tunnel) if (probeRemote(base)) return base;
        return "";
    }

    private void applyDiscoveredRemote(String base) {
        final String b = normalizeBase(base);
        if (b.length() == 0 || b.equals(remoteBase)) return;
        boolean preferred = confRemote && b.equals(confRemoteBase);
        if (preferred) {
            failedConfBase = "";
        } else {
            discoveredRemote = b;
            prefs.edit().putString("discovered_remote", b).apply();
            if (confRemote) failedConfBase = confRemoteBase;
        }
        remoteBase = b;
        evlog("remoteBase auto " + b);
        ui.post(new Runnable() {
            public void run() {
                osd("已自动找到电脑 " + b);
                for (int i = 0; i < tabLoaded.length; i++) tabLoaded[i] = false;
                refreshList();
            }
        });
    }

    private static boolean probeRemote(String base) {
        String body = httpGet(base + "/api/teaching-videos", false, 2500, 3500);
        if (body == null) return false;
        String t = body.trim();
        return t.startsWith("{") && t.contains("\"items\"");
    }

    private static String lanBase(JSONObject o) {
        String v = first(o, "lanUrl", "localUrl");
        String host = hostOf(v);
        if (isPrivateIp(host)) return "http://" + host + ":8787";
        if (v.length() > 0) return origin(v);
        String ip = o.optString("lanIp", "");
        if (isPrivateIp(ip)) return "http://" + ip + ":8787";
        return "";
    }

    private static String tunnelBase(JSONObject o) {
        for (String k : new String[]{"url", "httpsUrl", "tailscaleUrl", "httpUrl"}) {
            String base = normalizeBase(o.optString(k, ""));
            if (base.length() == 0) continue;
            String host = hostOf(base);
            if (host.length() == 0 || host.endsWith(".ts.net") || host.startsWith("100.")) continue;
            if (isPrivateIp(host)) return "http://" + host + ":8787";
            return origin(base);
        }
        return "";
    }

    private static void addUnique(List<String> out, String v) {
        v = normalizeBase(v);
        if (v.length() > 0 && !out.contains(v)) out.add(v);
    }

    private static String normalizeBase(String raw) {
        String v = raw == null ? "" : raw.trim().replaceAll("/+$", "");
        return v.startsWith("http://") || v.startsWith("https://") ? v : "";
    }

    private static String hostOf(String url) {
        try {
            return new URL(url).getHost().toLowerCase();
        } catch (Exception e) {
            return "";
        }
    }

    private static boolean isPrivateIp(String host) {
        if (host.startsWith("192.168.") || host.startsWith("10.")) return true;
        return host.matches("172\\.(1[6-9]|2[0-9]|3[0-1])\\..*");
    }

    // ---------- 列表 ----------

    private void refreshList() { loadTab(tab); }

    /** 后台拉当前页内容，拉完写缓存并在仍停留该页时刷新显示 */
    private void loadTab(final int t) {
        new Thread(new Runnable() {
            public void run() {
                if (t == 0) {
                    readConf(); // conf 改动随 /refresh 生效，不用重启
                    final List<String> labels = new ArrayList<String>();
                    final List<String> paths = new ArrayList<String>();
                    scanLocal(labels, paths);
                    postCache(t, labels, paths); // 本地先上屏，在线拉到再整体替换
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
                    postCache(t, labels2, paths2);
                } else {
                    final List<String> labels = new ArrayList<String>();
                    final List<String> paths = new ArrayList<String>();
                    loadTabPage(t, labels, paths);
                    if (paths.size() == 0) { // 接口抖一下别直接空页，隔 1.2s 再试一次
                        try { Thread.sleep(1200); } catch (InterruptedException ignored) {}
                        loadTabPage(t, labels, paths);
                    }
                    if (paths.size() == 0) {
                        labels.add("【提示】拉取失败：左右切页或按 MENU 重试");
                    } else {
                        for (int i = 0; i < paths.size(); i++) labels.set(i, labels.get(i) + marker(paths.get(i)));
                    }
                    postCache(t, labels, paths);
                }
            }
        }, "tab" + t).start();
    }

    /** 各可翻页 tab 的首页拉取（B站推荐随机页 / 知识区第 1 页 / 生活区随机分区 / vod 页先摸 pagecount 再随机页） */
    private void loadTabPage(int t, List<String> labels, List<String> paths) {
        java.util.Random r = new java.util.Random();
        if (t == 1) fetchMathVideos(remoteBase, labels, paths);
        else if (t == 2) fetchBili(labels, paths, 1 + r.nextInt(5));
        else if (t == 3) fetchBiliZone(labels, paths, 36, 1, 3);
        else if (t == 4) {
            fetchBiliSearch(labels, paths, AI_KEYWORD, 1 + r.nextInt(3), 4);
            if (paths.size() == 0) fetchBiliZone(labels, paths, 188, 1, 4); // 搜索被风控时兜底科技区
        }
        else if (t >= 5 && t <= 6) fetchBiliZone(labels, paths, LIFE_RID[t - 5], 1 + r.nextInt(10), t);
        else if (t == 7) {
            fetchBiliSearch(labels, paths, "萌宠", 1 + r.nextInt(3), 7);
            if (paths.size() == 0) fetchBiliZone(labels, paths, 160, 1, 7); // 搜索被风控兜底生活区
        }
        else {
            String[][] feeds = t == 8 ? VOD_DRAMA : VOD_MOVIE;
            String tag = t == 8 ? "美剧" : "电影";
            fetchVod(labels, paths, 1, feeds, tag, t); // 先第 1 页摸 pagecount
            if (tabMaxPage[t] > 1) {
                int pg = 1 + r.nextInt(Math.min(tabMaxPage[t], 300));
                if (pg != 1) {
                    List<String> l2 = new ArrayList<String>();
                    List<String> p2 = new ArrayList<String>();
                    fetchVod(l2, p2, pg, feeds, tag, t);
                    if (p2.size() > 0) { labels.clear(); paths.clear(); labels.addAll(l2); paths.addAll(p2); }
                }
            }
        }
    }

    private void postCache(final int t, final List<String> labels, final List<String> paths) {
        ui.post(new Runnable() {
            public void run() {
                tabLabels[t].clear(); tabLabels[t].addAll(labels);
                tabSrcs[t].clear(); tabSrcs[t].addAll(paths);
                tabSeen[t].clear(); tabSeen[t].addAll(paths);
                tabLoaded[t] = true;
                if (tab == t) applyList(labels, paths);
            }
        });
    }

    private void setTab(int t) {
        inEpPicker = false;
        tab = ((t % TAB_NAMES.length) + TAB_NAMES.length) % TAB_NAMES.length;
        updateTabBar();
        if (tabLoaded[tab]) {
            applyList(tabLabels[tab], tabSrcs[tab]);
        } else {
            List<String> l = new ArrayList<String>();
            l.add("加载中…");
            applyList(l, new ArrayList<String>());
        }
        loadTab(tab);
    }

    private TextView makeTabButton(String label, final int dir) {
        TextView b = new TextView(this);
        b.setText(label);
        b.setTextColor(0xFFFFFFFF);
        b.setTextSize(22);
        b.setPadding(28, 10, 28, 10);
        b.setOnClickListener(new View.OnClickListener() {
            public void onClick(View v) { setTab(tab + dir); }
        });
        return b;
    }

    private void updateTabBar() {
        StringBuilder b = new StringBuilder(" ");
        for (int i = 0; i < TAB_NAMES.length; i++) {
            b.append(i == tab ? "【" + TAB_NAMES[i] + "】" : "  " + TAB_NAMES[i]).append("   ");
        }
        b.append("◀▶切源");
        tabBar.setText(b.toString());
    }

    /** 列表滚到底：推荐页随机换分区、知识页顺着翻、美剧页顺翻绕回；全部按 src 去重不再出旧内容 */
    private void loadMore() { loadMore(0); }

    /** depth：连续拉到空页/全重复页时自动再拉一页（最多连 4 次），滚下去基本一定有新内容 */
    private void loadMore(final int depth) {
        if (loadingMore || tab < 2 || inEpPicker) return;
        loadingMore = true;
        final int t = tab;
        new Thread(new Runnable() {
            public void run() {
                final List<String> labels = new ArrayList<String>();
                final List<String> paths = new ArrayList<String>();
                java.util.Random r = new java.util.Random();
                if (t == 2) {
                    fetchBiliZone(labels, paths, ZONE_POOL[r.nextInt(ZONE_POOL.length)], 1 + r.nextInt(10), 2);
                    if (paths.size() == 0) { // 这页空了就再换一个区试一次
                        fetchBiliZone(labels, paths, ZONE_POOL[r.nextInt(ZONE_POOL.length)], 1 + r.nextInt(10), 2);
                    }
                } else if (t == 3) {
                    fetchBiliZone(labels, paths, 36, tabPage[3] + 1, 3);
                } else if (t == 4) {
                    fetchBiliSearch(labels, paths, AI_KEYWORD, tabPage[4] + 1 > 50 ? 1 : tabPage[4] + 1, 4);
                    if (paths.size() == 0) fetchBiliZone(labels, paths, 188, tabPage[4] + 1, 4);
                } else if (t >= 5 && t <= 6) {
                    fetchBiliZone(labels, paths, LIFE_RID[t - 5], tabPage[t] + 1, t);
                } else if (t == 7) {
                    fetchBiliSearch(labels, paths, "萌宠", tabPage[7] + 1 > 50 ? 1 : tabPage[7] + 1, 7);
                    if (paths.size() == 0) fetchBiliZone(labels, paths, 160, tabPage[7] + 1, 7);
                } else {
                    int max = Math.max(1, tabMaxPage[t]);
                    fetchVod(labels, paths, tabPage[t] + 1 > max ? 1 : tabPage[t] + 1,
                            t == 8 ? VOD_DRAMA : VOD_MOVIE, t == 8 ? "美剧" : "电影", t);
                }
                for (int i = 0; i < paths.size(); i++) labels.set(i, labels.get(i) + marker(paths.get(i)));
                ui.post(new Runnable() {
                    public void run() {
                        loadingMore = false;
                        for (int i = paths.size() - 1; i >= 0; i--) {
                            if (!tabSeen[t].add(paths.get(i))) { paths.remove(i); labels.remove(i); }
                        }
                        if (paths.size() == 0) {
                            if (depth < 3) loadMore(depth + 1); // 全是看过的/空页，自动再拉一页
                            return;
                        }
                        tabLabels[t].addAll(labels);
                        tabSrcs[t].addAll(paths);
                        if (tab == t) {
                            for (String l : labels) adapter.add(l);
                            srcs.addAll(paths);
                        }
                    }
                });
            }
        }, "more" + t).start();
    }

    private void applyList(List<String> labels, List<String> paths) {
        adapter.clear();
        adapter.addAll(labels);
        srcs.clear();
        srcs.addAll(paths);
        if (!listVisible) showList();
        else osd("选择视频播放 (" + srcs.size() + ") ◀▶切源  http://" + localIp() + ":" + HTTP_PORT);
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
        for (String lu : new ArrayList<String>(listUrls)) fetchPlaylist(lu, titles, srcList);
        for (String it : new ArrayList<String>(directItems)) {
            int p = it.indexOf('|');
            titles.add("【在线】" + it.substring(0, p));
            srcList.add(proxify(it.substring(p + 1)));
        }
        synchronized (remoteTitles) {
            remoteTitles.clear();
            remoteTitles.addAll(titles);
            remoteSrcs.clear();
            remoteSrcs.addAll(srcList);
        }
    }

    /** JSON 接口拉取：直连拿不到 JSON（B站风控回 HTML 等）就改走 chat-proxy /api/proxy 代取 */
    private String fetchJson(String url) {
        String body = httpGet(url, true);
        if (body != null) {
            String t = body.trim();
            if (t.startsWith("{") || t.startsWith("[")) return t;
        }
        try {
            body = httpGet(remoteBase + "/api/proxy?u=" + URLEncoder.encode(url, "UTF-8"), true);
            if (body != null) {
                String t = body.trim();
                if (t.startsWith("{") || t.startsWith("[")) return t;
            }
        } catch (Exception ignored) {}
        return null;
    }

    private static String httpGet(String url) { return httpGet(url, false); }

    private static String httpGet(String url, boolean withUa) {
        return httpGet(url, withUa, 5000, 8000);
    }

    private static String httpGet(String url, boolean withUa, int connectMs, int readMs) {
        HttpURLConnection c = null;
        try {
            c = (HttpURLConnection) new URL(url).openConnection();
            c.setConnectTimeout(connectMs);
            c.setReadTimeout(readMs);
            if (withUa) {
                c.setRequestProperty("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64)");
                if (url.contains("api.bilibili.com")) {
                    // 匿名请求带个随机 buvid3，少吃 -352 风控；api 接口千万别带 Referer（会回 HTML 错误页）
                    c.setRequestProperty("Cookie", "buvid3=" + java.util.UUID.randomUUID().toString() + "infoc" + (biliSessdata.length() > 0 ? "; SESSDATA=" + biliSessdata : ""));
                } else if (url.contains("bili") || url.contains("upos") || url.contains("hdslb")) {
                    c.setRequestProperty("Referer", "https://www.bilibili.com"); // 媒体 CDN 反而必须带
                }
            }
            InputStream in = c.getInputStream();
            java.io.ByteArrayOutputStream bos = new java.io.ByteArrayOutputStream();
            byte[] b = new byte[8192];
            for (int n; (n = in.read(b)) >= 0; ) bos.write(b, 0, n);
            in.close();
            return new String(bos.toByteArray(), "UTF-8");
        } catch (Exception e) {
            evlog("httpGet " + url + " " + e);
            return null;
        } finally {
            if (c != null) c.disconnect();
        }
    }

    // ---------- 自动更新 ----------

    /** 启动后和每 6 小时检查 Gitee 发行版 apks.json；发现新版自动下载并调起系统安装器 */
    private void startUpdateCheck(final boolean manual) {
        if (updateChecking) {
            if (manual) osd("正在检查更新");
            return;
        }
        updateChecking = true;
        new Thread(new Runnable() {
            public void run() {
                try {
                    checkUpdateOnce(manual);
                } catch (Exception e) {
                    evlog("update check " + e);
                    if (manual) osd("检查更新失败");
                } finally {
                    updateChecking = false;
                }
            }
        }, "update-check").start();
    }

    private void checkUpdateOnce(boolean manual) throws Exception {
        android.content.pm.PackageInfo cur = getPackageManager().getPackageInfo(getPackageName(), 0);
        final int curCode = cur.versionCode;
        final String curName = cur.versionName == null ? "" : cur.versionName;
        if (manual) osd("检查更新…");
        String body = httpGet(UPDATE_MANIFEST_URL + "?t=" + System.currentTimeMillis(), true, 6000, 10000);
        if (body == null || !body.trim().startsWith("{")) {
            evlog("update manifest unavailable");
            if (manual) osd("更新清单拉取失败");
            return;
        }
        JSONObject info = new JSONObject(body).optJSONObject("tvplayer");
        if (info == null) {
            evlog("update manifest missing tvplayer");
            if (manual) osd("更新清单缺少 tvplayer");
            return;
        }
        final int newCode = info.optInt("versionCode", 0);
        final String newName = info.optString("versionName", "");
        if (newCode <= curCode) {
            evlog("update none cur=" + curCode + " remote=" + newCode);
            if (manual) osd("已是最新版 v" + curName);
            return;
        }
        String url = info.optString("url", "");
        if (url.length() == 0) url = UPDATE_APK_URL;
        final long size = info.optLong("sizeBytes", 0);
        final File apk = new File(UPDATE_APK_PATH);
        boolean ready = isUpdateApkReady(apk, newCode, size);
        if (!ready) {
            osd("发现新版 v" + newName + "，开始下载…");
            ready = downloadUpdate(url, apk, size, newName) && isUpdateApkReady(apk, newCode, size);
        }
        if (!ready) {
            evlog("update download invalid remote=" + newCode);
            osd("新版 v" + newName + " 下载失败");
            return;
        }
        evlog("update ready v" + newName + " code=" + newCode);
        ui.post(new Runnable() {
            public void run() { installDownloadedUpdate(apk, newName); }
        });
    }

    /** 已下载文件必须能解析出同包名、同 versionCode，避免把错误页/半截包拿去安装 */
    private boolean isUpdateApkReady(File apk, int expectCode, long expectSize) {
        if (!apk.exists() || apk.length() < 10000) return false;
        if (expectSize > 0 && apk.length() != expectSize) return false;
        try {
            android.content.pm.PackageInfo pi = getPackageManager().getPackageArchiveInfo(apk.getAbsolutePath(), 0);
            return pi != null && getPackageName().equals(pi.packageName) && pi.versionCode == expectCode;
        } catch (Exception e) {
            return false;
        }
    }

    private boolean downloadUpdate(String url, File outFile, long expectedSize, String versionName) {
        File tmp = new File(UPDATE_TMP_PATH);
        HttpURLConnection c = null;
        try {
            if (tmp.exists()) tmp.delete();
            c = (HttpURLConnection) new URL(url).openConnection();
            c.setInstanceFollowRedirects(true);
            c.setConnectTimeout(8000);
            c.setReadTimeout(20000);
            c.setRequestProperty("User-Agent", "TVPlay-Update/1.0");
            InputStream in = c.getInputStream();
            FileOutputStream fos = new FileOutputStream(tmp);
            byte[] buf = new byte[65536];
            long got = 0;
            long total = c.getContentLength();
            if (total <= 0) total = expectedSize;
            long last = 0;
            for (int n; (n = in.read(buf)) >= 0; ) {
                fos.write(buf, 0, n);
                got += n;
                long now = System.currentTimeMillis();
                if (now - last > 900) {
                    last = now;
                    if (total > 0) osd("下载新版 v" + versionName + " " + (got * 100 / total) + "%");
                    else osd("下载新版 v" + versionName + " " + got / 1048576 + "MB");
                }
            }
            fos.close();
            in.close();
            if (got < 10000) throw new Exception("apk too small " + got);
            if (expectedSize > 0 && got != expectedSize) throw new Exception("size mismatch " + got + "/" + expectedSize);
            if (outFile.exists()) outFile.delete();
            if (!tmp.renameTo(outFile)) throw new Exception("rename failed");
            return true;
        } catch (Exception e) {
            evlog("downloadUpdate " + e);
            try { if (tmp.exists()) tmp.delete(); } catch (Exception ignored) {}
            return false;
        } finally {
            if (c != null) c.disconnect();
        }
    }

    /** 先尽力静默安装（pm/su 可用时真正全自动），不行再弹系统安装界面让用户确认 */
    private void installDownloadedUpdate(File apk, String versionName) {
        try {
            osd("新版 v" + versionName + " 已下载，正在安装");
            if (trySilentInstall(apk)) {
                evlog("update silent install ok v" + versionName);
                return; // 成功后系统通常会立即结束旧进程
            }
            Intent it = new Intent(Intent.ACTION_VIEW);
            it.setDataAndType(Uri.fromFile(apk), "application/vnd.android.package-archive");
            it.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK);
            startActivity(it);
        } catch (Exception e) {
            evlog("install update " + e);
            osd("安装器启动失败");
        }
    }

    private boolean trySilentInstall(File apk) {
        String path = apk.getAbsolutePath();
        if (execInstall(new String[]{"pm", "install", "-r", path})) return true;
        String[] suPaths = {"/system/bin/su", "/system/xbin/su", "/su/bin/su"};
        for (String su : suPaths) {
            if (new File(su).exists() && execInstall(new String[]{su, "-c", "pm install -r " + path})) return true;
        }
        return false;
    }

    private static boolean execInstall(String[] cmd) {
        Process p = null;
        try {
            p = new ProcessBuilder(cmd).redirectErrorStream(true).start();
            try { p.getOutputStream().close(); } catch (Exception ignored) {} // su 要交互输入时直接失败，不挂住更新线程
            final InputStream pin = p.getInputStream();
            final java.io.ByteArrayOutputStream bout = new java.io.ByteArrayOutputStream();
            Thread drain = new Thread(new Runnable() {
                public void run() {
                    try {
                        byte[] b = new byte[4096];
                        for (int n; (n = pin.read(b)) >= 0; ) bout.write(b, 0, n);
                    } catch (Exception ignored) {}
                }
            });
            drain.setDaemon(true);
            drain.start();
            int rc = waitProcess(p, 8000);
            try { drain.join(500); } catch (Exception ignored) {}
            String outText = new String(bout.toByteArray(), "UTF-8");
            evlog("execInstall rc=" + rc + " out=" + outText.trim());
            return rc == 0 && outText.contains("Success"); // pm 失败时有些老系统也返回 0，必须看输出
        } catch (Exception e) {
            evlog("execInstall " + e);
            return false;
        } finally {
            if (p != null) try { p.destroy(); } catch (Exception ignored) {}
        }
    }

    /** Android 5 没有 waitFor(timeout)，用线程 join 实现，避免 su 弹授权框时永远卡住 */
    private static int waitProcess(final Process p, long timeoutMs) throws Exception {
        final int[] rc = {Integer.MIN_VALUE};
        Thread t = new Thread(new Runnable() {
            public void run() {
                try { rc[0] = p.waitFor(); } catch (Exception ignored) {}
            }
        });
        t.setDaemon(true);
        t.start();
        t.join(timeoutMs);
        if (t.isAlive()) {
            try { p.destroy(); } catch (Exception ignored) {}
            return Integer.MIN_VALUE;
        }
        return rc[0];
    }

    /** remote= 教学视频接口：JSON {items:[{id,repo,source,url,title,lesson}]} */
    private void fetchMathVideos(String base, List<String> titles, List<String> srcs) {
        String body = httpGet(base + "/api/teaching-videos");
        if (body == null) {
            startRemoteDiscovery();
            return;
        }
        try {
            JSONArray items = new JSONObject(body).optJSONArray("items");
            if (items == null) return;
            for (int i = 0; i < items.length(); i++) {
                JSONObject it = items.optJSONObject(i);
                if (it == null) continue;
                String playUrl = mathVideoPlayUrl(base, it);
                if (playUrl.length() == 0) continue;
                String tag = repoTag(it.optString("repo", ""), it.optString("lesson", ""));
                String title = it.optString("title", "");
                String lesson = it.optString("lesson", "");
                if (lesson.length() > 0 && !tag.equals(lesson)) title = lesson + "/" + title;
                titles.add("【" + tag + "】" + title);
                srcs.add(playUrl);
            }
        } catch (Exception e) {
            evlog("fetchMathVideos " + e);
        }
    }

    /** teaching-videos 条目 → 可播地址；bilibili 返回空（原生放不了 iframe） */
    private static String mathVideoPlayUrl(String base, JSONObject it) {
        String source = it.optString("source", "local");
        if ("bilibili".equals(source)) return "";
        if ("url".equals(source)) return it.optString("url", "");
        try {
            return base + "/api/teaching-videos/file?id=" + URLEncoder.encode(it.optString("id", ""), "UTF-8");
        } catch (Exception e) {
            return "";
        }
    }

    /** list= 通用播放列表：m3u（#EXTINF 名/group-title 分组）或 JSON [{title,url}] / {items|list|data:[...]} */
    private void fetchPlaylist(String listUrl, List<String> titles, List<String> srcs) {
        String body = httpGet(listUrl);
        if (body == null) return;
        String t = body.trim();
        if (t.startsWith("#EXTM3U")) parseM3U(body, listUrl, titles, srcs);
        else if (t.startsWith("{") || t.startsWith("[")) parseJsonList(t, listUrl, titles, srcs);
    }

    private void parseM3U(String body, String listUrl, List<String> titles, List<String> srcs) {
        String name = null, group = null;
        for (String line : body.split("\\r?\\n")) {
            line = line.trim();
            if (line.startsWith("#EXTINF")) {
                int c = line.lastIndexOf(',');
                name = c >= 0 ? line.substring(c + 1).trim() : null;
                group = null;
                java.util.regex.Matcher m = java.util.regex.Pattern.compile("group-title=\"([^\"]*)\"").matcher(line);
                if (m.find()) group = m.group(1);
            } else if (line.length() > 0 && !line.startsWith("#")) {
                String src = proxify(resolveUrl(listUrl, line));
                String tag = group != null && group.length() > 0 ? group : "在线";
                titles.add("【" + tag + "】" + (name != null && name.length() > 0 ? name : tail(src)));
                srcs.add(src);
                name = null;
                group = null;
            }
        }
    }

    private void parseJsonList(String body, String listUrl, List<String> titles, List<String> srcs) {
        try {
            JSONArray arr = null;
            if (body.startsWith("[")) {
                arr = new JSONArray(body);
            } else {
                JSONObject o = new JSONObject(body);
                for (String k : new String[]{"items", "list", "data", "videos"}) {
                    JSONArray a = o.optJSONArray(k);
                    if (a != null) { arr = a; break; }
                }
            }
            if (arr == null) return;
            for (int i = 0; i < arr.length(); i++) {
                JSONObject it = arr.optJSONObject(i);
                if (it == null) continue;
                String src = first(it, "url", "src", "link", "playUrl", "play_url", "file");
                if (src.length() == 0 && it.has("id") && it.has("repo")) {
                    src = mathVideoPlayUrl(origin(listUrl), it); // 直接指到 /api/teaching-videos 的地址也吃
                }
                if (src.length() == 0) continue;
                src = proxify(resolveUrl(listUrl, src));
                String title = first(it, "title", "name", "label");
                if (title.length() == 0) title = tail(src);
                String tag = first(it, "group", "tag", "category", "lesson");
                titles.add("【" + (tag.length() > 0 ? tag : "在线") + "】" + title);
                srcs.add(src);
            }
        } catch (Exception e) {
            evlog("parseJsonList " + e);
        }
    }

    private static String first(JSONObject o, String... keys) {
        for (String k : keys) {
            String v = o.optString(k, "");
            if (v.length() > 0) return v;
        }
        return "";
    }

    private static String origin(String url) {
        int i = url.indexOf("://");
        if (i < 0) return url;
        int j = url.indexOf('/', i + 3);
        return j < 0 ? url : url.substring(0, j);
    }

    private static String resolveUrl(String base, String rel) {
        if (rel.startsWith("http://") || rel.startsWith("https://") || rel.startsWith("tvplay:")) return rel;
        String o = origin(base);
        if (rel.startsWith("/")) return o + rel;
        int i = base.lastIndexOf('/');
        return (i > 8 ? base.substring(0, i + 1) : base + "/") + rel;
    }

    /** m3u8 一律走 chat-proxy /api/proxy 中转：外链 CDN 电视多半够不着，且老设备 https+HLS 容易挂 */
    private String proxify(String src) {
        if (!src.startsWith("http") || !src.contains(".m3u8")) return src;
        try {
            return remoteBase + "/api/hls.m3u8?u=" + URLEncoder.encode(src, "UTF-8");
        } catch (Exception e) {
            return src;
        }
    }

    private static String normalizeVodSrc(String src) {
        if (src.matches("(?i)^https?://[^/]+/play/[A-Za-z0-9_-]+/?$")) {
            return src.replaceAll("/+$", "") + "/index.m3u8";
        }
        return src;
    }

    private static String tail(String url) {
        int q = url.indexOf('?');
        String u = q > 0 ? url.substring(0, q) : url;
        int i = u.lastIndexOf('/');
        return i >= 0 && i < u.length() - 1 ? u.substring(i + 1) : u;
    }

    /** B站页：热门推荐，src 存 bili://bvid/cid，点播时再解析真实地址 */
    private void fetchBili(List<String> titles, List<String> srcsOut, int pn) {
        String body = fetchJson("https://api.bilibili.com/x/web-interface/popular?ps=30&pn=" + pn);
        if (body == null) return;
        try {
            JSONArray arr = new JSONObject(body).getJSONObject("data").getJSONArray("list");
            if (arr.length() > 0) tabPage[2] = pn;
            addBiliItems(arr, titles, srcsOut);
        } catch (Exception e) {
            evlog("fetchBili " + e);
        }
    }

    /** B站分区新投稿（newlist 接口，不用登录）：rid 分区号、pn 页号；tabIdx 记页码防知识页拉空后乱序 */
    private void fetchBiliZone(List<String> titles, List<String> srcsOut, int rid, int pn, int tabIdx) {
        boolean food = rid == 211;
        String body = fetchJson("https://api.bilibili.com/x/web-interface/newlist?rid=" + rid + "&ps=" + (food ? 50 : 20) + "&pn=" + pn);
        if (body == null) return;
        try {
            JSONArray arr = new JSONObject(body).getJSONObject("data").getJSONArray("archives");
            if (arr.length() > 0) tabPage[tabIdx] = pn;
            else tabPage[tabIdx] = 0; // 拉空归零，下次续拉绕回第 1 页
            addBiliItems(arr, titles, srcsOut, food);
        } catch (Exception e) {
            evlog("fetchBiliZone " + e);
        }
    }

    /** B站搜索页（search/type 免登录）：按关键词翻页，条目没 cid 用 bili://bvid/0 点播时 view 接口补；tabIdx 记页码 */
    private void fetchBiliSearch(List<String> titles, List<String> srcsOut, String keyword, int pn, int tabIdx) {
        String body;
        try {
            body = fetchJson("https://api.bilibili.com/x/web-interface/search/type?search_type=video&pagesize=20&order=click&page="
                    + pn + "&keyword=" + URLEncoder.encode(keyword, "UTF-8"));
        } catch (Exception e) {
            return;
        }
        if (body == null) return;
        try {
            JSONArray arr = new JSONObject(body).getJSONObject("data").getJSONArray("result");
            if (arr.length() > 0) tabPage[tabIdx] = pn;
            else tabPage[tabIdx] = 0;
            for (int i = 0; i < arr.length(); i++) {
                JSONObject it = arr.optJSONObject(i);
                if (it == null) continue;
                String bvid = it.optString("bvid", "");
                if (bvid.length() == 0) continue;
                String up = it.optString("author", "");
                String title = it.optString("title", bvid).replaceAll("<[^>]+>", ""); // 搜索词带 <em> 高亮标签
                titles.add("【" + (up.length() > 0 ? up : "B站") + "】" + title);
                srcsOut.add("bili://" + bvid + "/0");
            }
        } catch (Exception e) {
            evlog("fetchBiliSearch " + e);
        }
    }

    private void addBiliItems(JSONArray arr, List<String> titles, List<String> srcsOut) {
        addBiliItems(arr, titles, srcsOut, false);
    }

    private void addBiliItems(JSONArray arr, List<String> titles, List<String> srcsOut, boolean skipPortrait) {
        for (int i = 0; i < arr.length(); i++) {
            JSONObject it = arr.optJSONObject(i);
            if (it == null) continue;
            if (skipPortrait && isPortraitVideo(it)) continue;
            String bvid = it.optString("bvid", "");
            long cid = it.optLong("cid", 0);
            if (bvid.length() == 0) continue;
            JSONObject ow = it.optJSONObject("owner");
            String up = ow != null ? ow.optString("name", "") : "";
            titles.add("【" + (up.length() > 0 ? up : "B站") + "】" + it.optString("title", bvid));
            srcsOut.add("bili://" + bvid + "/" + cid); // cid 可能为 0，resolveBili 会走 view 接口补
        }
    }

    private static boolean isPortraitVideo(JSONObject it) {
        JSONObject d = it.optJSONObject("dimension");
        if (d == null) return false;
        int w = d.optInt("width", 0);
        int h = d.optInt("height", 0);
        int rotate = d.optInt("rotate", 0);
        if (rotate == 90 || rotate == 270) {
            int t = w;
            w = h;
            h = t;
        }
        return w > 0 && h > w;
    }

    /** vod 分类探测：ac=list 里找分类，先精确匹配 type_name，再包含匹配（跳过综艺/动漫/电影等明显不符的），结果缓存复用 */
    private String detectVodType(String api, String want) {
        String body = fetchJson(api + "ac=list&pg=1");
        if (body == null) return "";
        try {
            JSONArray cls = new JSONObject(body).optJSONArray("class");
            if (cls == null) return "";
            String fuzzy = "";
            for (int i = 0; i < cls.length(); i++) {
                JSONObject c = cls.optJSONObject(i);
                if (c == null) continue;
                String n = c.optString("type_name", "");
                if (n.equals(want)) return c.optString("type_id", "");
                if (fuzzy.length() == 0 && n.contains(want)
                        && !n.contains("综艺") && !n.contains("动漫") && !n.contains("电影") && !n.contains("体育")) {
                    fuzzy = c.optString("type_id", "");
                }
            }
            return fuzzy;
        } catch (Exception e) {
            evlog("detectVodType " + e);
        }
        return "";
    }

    /** vod 页（美剧/电影）：feeds 里随机挑一源，分类探测后 ac=videolist 取指定页；每部片一行存 vodMap，点进去再展开 */
    private void fetchVod(List<String> titles, List<String> srcsOut, int pg, String[][] feeds, String tag, int tabIdx) {
        java.util.Random r = new java.util.Random();
        int start = r.nextInt(feeds.length);
        for (int k = 0; k < feeds.length; k++) {
            String[] f = feeds[(start + k) % feeds.length];
            String base = f[0].length() > 0 ? f[0] : vodBase;
            String api = base + (base.contains("?") ? "&" : "?");
            String ck = base + "|" + f[1];
            String tid = vodTypeCache.containsKey(ck) ? vodTypeCache.get(ck) : null;
            if (tid == null) {
                tid = detectVodType(api, f[1]);
                vodTypeCache.put(ck, tid);
            }
            if (tid.length() == 0) continue; // 这站没这分类，换下一源
            String body = fetchJson(api + "ac=videolist&pg=" + pg + "&t=" + tid);
            if (body == null) continue;
            try {
                JSONObject root = new JSONObject(body);
                JSONArray list = root.optJSONArray("list");
                if (list == null || list.length() == 0) continue;
                tabMaxPage[tabIdx] = (int) Math.max(1, root.optLong("pagecount", 1));
                tabPage[tabIdx] = pg;
                String siteKey = Integer.toHexString(base.hashCode());
                int count = 0;
                for (int i = 0; i < list.length() && count < 100; i++) {
                    JSONObject v = list.optJSONObject(i);
                    if (v == null) continue;
                    String name = v.optString("vod_name", "?");
                    String pu = v.optString("vod_play_url", "");
                    int d = pu.indexOf("$$$");
                    if (d >= 0) {
                        // 多源并行时优先名字带 m3u8 的源（直链流，另一个一般是播放器网页）
                        String[] froms = v.optString("vod_play_from", "").split("\\$\\$\\$");
                        String[] urls = pu.split("\\$\\$\\$");
                        int pick = 0;
                        for (int fi = 0; fi < froms.length; fi++) {
                            if (froms[fi].toLowerCase().contains("m3u8") && fi < urls.length) { pick = fi; break; }
                        }
                        pu = pick < urls.length ? urls[pick] : urls[0];
                    }
                    List<String[]> eps = new ArrayList<String[]>();
                    for (String ep : pu.split("#")) {
                        int s = ep.indexOf('$');
                        if (s < 0) continue;
                        String src = normalizeVodSrc(ep.substring(s + 1).trim());
                        if (!src.startsWith("http")) continue;
                        eps.add(new String[]{ep.substring(0, s).trim(), proxify(src)});
                    }
                    if (eps.size() == 0) continue;
                    String id = "vod://" + siteKey + ":" + v.optString("vod_id", "x" + i);
                    vodMap.put(id, eps); // 点进去才展开分集
                    String rmk = v.optString("vod_remarks", "");
                    titles.add("【" + tag + "】" + name + (rmk.length() > 0 ? " " + rmk : "") + (eps.size() > 1 ? "（" + eps.size() + "集）" : ""));
                    srcsOut.add(id);
                    if (++count >= 100) break;
                }
                if (count > 0) return;
            } catch (Exception e) {
                evlog("fetchVod " + e);
            }
        }
    }

    /** vod 页点进某部片：列出分集/源，首行「返回」回片单 */
    private void showEps(String id) {
        List<String[]> eps = vodMap.get(id);
        if (eps == null || eps.size() == 0) return;
        List<String> labels = new ArrayList<String>();
        List<String> paths = new ArrayList<String>();
        labels.add("« 返回片单");
        paths.add("back://");
        for (String[] e : eps) {
            labels.add(e[0] + marker(e[1]));
            paths.add(e[1]);
        }
        inEpPicker = true;
        applyList(labels, paths);
        fileList.setSelection(0);
    }

    private void exitEps() {
        inEpPicker = false;
        applyList(tabLabels[tab], tabSrcs[tab]);
        fileList.setSelection(0);
    }

    /** bili://bvid/cid → playurl 接口取 mp4 durl，再正常开播（进度 key 仍记 bili:// 串） */
        /** bili:// 优先走 chat-proxy 混流端点拿 1080p ts 流，播放失败（onError）再回落直连 mp4 */
    private void resolveBili(final String src, final String label) {
        String[] pp = src.substring(7).split("/");
        if (remoteBase.length() > 0 && pp.length >= 1 && pp[0].length() > 0) {
            String cid = pp.length >= 2 ? pp[1] : "0";
            biliFallbackSrc = src;
            biliFallbackLabel = label;
            play(remoteBase + "/api/bili-hd.ts?bvid=" + pp[0] + "&cid=" + cid, label, src);
            return;
        }
        resolveBiliDirect(src, label);
    }

    private void resolveBiliDirect(final String src, final String label) {
        osd("解析中… " + label);
        new Thread(new Runnable() {
            public void run() {
                String[] p = src.substring(7).split("/");
                String playUrl = null;
                if (p.length >= 2) {
                    String cid = p[1];
                    if ("0".equals(cid) || cid.length() == 0) { // newlist 等接口可能不给 cid，view 接口补
                        String v = fetchJson("https://api.bilibili.com/x/web-interface/view?bvid=" + p[0]);
                        try {
                            cid = String.valueOf(new JSONObject(v).getJSONObject("data").optLong("cid", 0));
                        } catch (Exception e) {
                            evlog("bili view " + e);
                        }
                    }
                    String body = fetchJson("https://api.bilibili.com/x/player/playurl?bvid=" + p[0] + "&cid=" + cid + "&fnval=1&platform=html5&high_quality=1&qn=116");
                    try {
                        playUrl = new JSONObject(body).getJSONObject("data")
                                .getJSONArray("durl").getJSONObject(0).getString("url");
                    } catch (Exception e) {
                        evlog("bili playurl " + e);
                    }
                }
                final String f = playUrl;
                ui.post(new Runnable() {
                    public void run() {
                        if (f != null) play(f, label, src);
                        else osd("解析失败");
                    }
                });
            }
        }, "biliResolve").start();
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

    private void play(final String src, final String label) { play(src, label, src); }

    private void play(final String src, final String label, final String prefKey) {
        releasePlayer();
        curSrc = src;
        curKey = prefKey;
        curTitle = label;
        prepared = false;
        finished = false;
        evlog("start src=[" + src + "]");
        try {
            mp = new MediaPlayer();
            if (src.startsWith("http")) {
                java.util.Map<String, String> h = new java.util.HashMap<String, String>();
                h.put("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64)");
                if (src.contains("bili") || src.contains("upos") || src.contains("hdslb")) {
                    h.put("Referer", "https://www.bilibili.com"); // B站 cdn 要 Referer 才给流
                }
                mp.setDataSource(this, Uri.parse(src), h);
            } else {
                mp.setDataSource(src);
            }
            if (!nosurface && surfaceReady) mp.setDisplay(holder);
            mp.setAudioStreamType(AudioManager.STREAM_MUSIC);
            mp.setOnPreparedListener(new MediaPlayer.OnPreparedListener() {
                public void onPrepared(MediaPlayer m) {
                    prepared = true;
                    long dur = m.getDuration();
                    long resume = prefs.getLong(prefKey, 0);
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
                    if (biliFallbackSrc.length() > 0 && biliFallbackSrc.equals(curKey)) {
                        String s = biliFallbackSrc, l = biliFallbackLabel;
                        biliFallbackSrc = ""; biliFallbackLabel = "";
                        osd("混流失败转普通");
                        resolveBiliDirect(s, l);
                        return true;
                    }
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
        if (curKey.length() == 0) return;
        long pos = 0;
        try { if (mp != null) pos = mp.getCurrentPosition(); } catch (Exception ignored) {}
        prefs.edit().putLong(curKey, finished ? dur : pos).putLong(curKey + ".d", dur).apply();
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

    private void setupTouchControls() {
        sv.setOnTouchListener(new View.OnTouchListener() {
            float downX;
            float downY;
            long downAt;
            public boolean onTouch(View v, MotionEvent e) {
                if (listVisible) return false;
                if (e.getActionMasked() == MotionEvent.ACTION_DOWN) {
                    downX = e.getX();
                    downY = e.getY();
                    downAt = System.currentTimeMillis();
                    return true;
                }
                if (e.getActionMasked() != MotionEvent.ACTION_UP) return true;
                float dx = e.getX() - downX;
                float dy = e.getY() - downY;
                float ax = Math.abs(dx);
                float ay = Math.abs(dy);
                if (ax < 24 && ay < 24) {
                    if (System.currentTimeMillis() - downAt > 500) showList();
                    else toggle();
                } else if (ax > ay && ax > 90) {
                    seek(dx > 0 ? 10000 : -10000);
                } else if (ay > 90) {
                    vol(dy < 0 ? 1 : -1);
                }
                return true;
            }
        });
    }

    // ---------- 列表显隐 ----------

    private void showList() {
        listVisible = true;
        listBox.setVisibility(View.VISIBLE);
        fileList.requestFocus();
        osd("选择视频播放 (" + srcs.size() + ") ◀▶切源  http://" + localIp() + ":" + HTTP_PORT);
    }

    private void hideList() {
        listVisible = false;
        listBox.setVisibility(View.GONE);
    }

    // ---------- 按键 ----------

    @Override
    public boolean onKeyDown(int code, KeyEvent e) {
        evlog("keyDown code=" + code + " list=" + listVisible + " player=" + prepared);
        switch (code) {
            case KeyEvent.KEYCODE_BACK:
                if (listVisible && inEpPicker) { exitEps(); return true; } // 分集态返回 = 回剧集列表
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
                if (listVisible) { setTab(tab - 1); return true; }
                seek(-10000); return true;
            case KeyEvent.KEYCODE_DPAD_RIGHT:
                if (listVisible) { setTab(tab + 1); return true; }
                seek(10000); return true;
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
                ui.post(new Runnable() { public void run() {
                    if (url.startsWith("bili://")) resolveBili(url, url);
                    else if (url.startsWith("vod://")) showEps(url);
                    else play(url, url);
                } });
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
        if ("/update".equals(path)) {
            startUpdateCheck(true);
            return "checking";
        }
        if ("/refresh".equals(path)) {
            startRemoteDiscovery();
            for (int i = 0; i < tabLoaded.length; i++) tabLoaded[i] = false;
            refreshList();
            return "ok";
        }
        if ("/tab".equals(path)) {
            String n = arg(q, "n");
            if (n != null) {
                final int t = Integer.parseInt(n);
                ui.post(new Runnable() { public void run() { setTab(t); } });
            }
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
