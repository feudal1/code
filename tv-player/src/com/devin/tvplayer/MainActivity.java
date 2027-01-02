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
 * 十二个列表页：片库 / 教学 / B站推荐 / 知识 / AI / 生活 / 美食 / 萌宠 / 美剧 / 电影 / 清剧 / 宝莱坞(MacCMS 快源名剧搜索)。
 * 遥控：方向键选择/快进快退/音量，OK 暂停，返回回列表。
 * 控制口 :7755 —— GET /play?url= /live?n= /launch?pkg= /pause /resume /toggle /stop /seek?ms= /vol?pct=
 *              /codecs /status /list /refresh /update；POST /upload?name= 传文件到 /sdcard。
 *              /live?n= 切央视频道（1..17 或 cctv-9/频道全名）；/launch?pkg= 打开应用（tvplay/self/youku/home）。
 * UDP 发现 :7755 —— 广播 TVPLAY_DISCOVER，回 TVPLAY_IP <本机IP>（ESP 遥控自动找 IP，不用写死）。
 * 深链：tvplay://x?url=<编码后的地址> 直接开播。
 * 在线配置 /sdcard/tvplayer.conf（每行一条，# 注释）：
 *   remote=auto     可选：强制只用 Gist/latest.json 自动发现（默认用 APK 内置 BUILTIN_REMOTE + 后台发现）
 *   list=<url>      通用播放列表，可多条：m3u（#EXTINF 名/group-title 分组）或 JSON [{title,url}]
 *   url=<地址>[|<标题>]  单条在线片源
 */
public class MainActivity extends Activity implements SurfaceHolder.Callback {

    private static final int HTTP_PORT = 7755;
    private static final String LOG_PATH = "/sdcard/tvplay_crash.log";
    private static final String CONF_PATH = "/sdcard/tvplayer.conf";
    /** chat-proxy 基址，写死在 APK 里；换电脑 IP 时改这里重新打包即可，不必依赖 /sdcard/tvplayer.conf */
    private static final String BUILTIN_REMOTE = "http://192.168.1.230:8787";
    private static final String DEFAULT_REMOTE = BUILTIN_REMOTE;
    /** 电脑换 IP 后 latest.json 可能只有 Tailscale；局域网再试这些 chat-proxy 地址 */
    private static final String[] REMOTE_LAN_FALLBACKS = {
            BUILTIN_REMOTE,
            "http://192.168.1.7:8787",
    };
    private static final String[] LATEST_URLS = {
            "https://gist.githubusercontent.com/feudal1/23062ac03eb13fccda5fdf845ec27258/raw/latest.json",
            "https://feudal.ifree.page/latest.json",
            "http://feudal.ifree.page/latest.json",
    };
    private static final long SAVE_PERIOD_MS = 2000;
    private static final long DONE_PCT = 95;
    private static final String UPDATE_MANIFEST_URL = "https://gitee.com/feudal_1/code/releases/download/apks/apks.json";

    // ---------- 央视直播（电脑不开机也能看：频道表内置，直连 CDN 不经 chat-proxy） ----------
    /** 直播 CDN 前缀 + 频道号；地址规则 G_CCTV-<n>-HQ/G_CCTV-<n>-HQ.m3u8 */
    private static final String LIVE_CDN = "http://shangyan-livod-cdn.cmsrict.com/gitv_live";
    /** 可选：/sdcard/cctv.m3u 存在且是 #EXTM3U 就优先用它（改源不用重装 APK） */
    private static final String LIVE_M3U_LOCAL = "/sdcard/cctv.m3u";
    private static final String[][] LIVE_CHANNELS = {
            {"1", "CCTV-1 综合"},
            {"2", "CCTV-2 财经"},
            {"3", "CCTV-3 综艺"},
            {"4", "CCTV-4 中文国际"},
            {"5", "CCTV-5 体育"},
            {"6", "CCTV-6 电影"},
            {"7", "CCTV-7 国防军事"},
            {"8", "CCTV-8 电视剧"},
            {"9", "CCTV-9 纪录"},
            {"10", "CCTV-10 科教"},
            {"11", "CCTV-11 戏曲"},
            {"12", "CCTV-12 社会与法"},
            {"13", "CCTV-13 新闻"},
            {"14", "CCTV-14 少儿"},
            {"15", "CCTV-15 音乐"},
            {"17", "CCTV-17 农业农村"},
    };
    private static final String UPDATE_APK_URL = "https://gitee.com/feudal_1/code/releases/download/apks/tvplay.apk";
    private static final String UPDATE_TMP_PATH = "/sdcard/tvplay_update.apk.tmp";
    private static final String UPDATE_APK_PATH = "/sdcard/tvplay_update.apk";
    private static final long UPDATE_PERIOD_MS = 6 * 60 * 60 * 1000L;

    private SurfaceView sv;
    private SurfaceHolder holder;
    private ListView fileList;
    private ArrayAdapter<String> adapter;
    private TextView osd;
    private final Runnable hideOsd = new Runnable() {
        public void run() { if (osd != null) osd.setVisibility(View.GONE); }
    };
    private final List<String> srcs = new ArrayList<String>(); // 与列表行一一对应的播放地址
    private final List<String> remoteTitles = new ArrayList<String>();
    private final List<String> remoteSrcs = new ArrayList<String>();
    /** 直播频道表（片库加载 list= 里的央视 m3u 时按 group-title="央视" 收集）：播这些源时上下键直接换台 */
    private final List<String> liveSrcs = new ArrayList<String>();
    private final List<String> liveNames = new ArrayList<String>();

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
    /** 开机自启（BootReceiver 带 autoplay_live=true 拉起）时要自动播直播；播过一次就置 false */
    private boolean autoplayLive = false;
    private int autoplayRetries = 0;
    private ServerSocket http;
    private java.net.DatagramSocket udp;
    private volatile String remoteBase = DEFAULT_REMOTE;
    private boolean confRemote = false;
    private String confRemoteBase = "";
    private String failedConfBase = "";
    private String discoveredRemote = "";
    private volatile boolean remoteDiscovering = false;
    private final List<String> listUrls = new ArrayList<String>();
    private final List<String> directItems = new ArrayList<String>(); // "title|src"
    private String curKey = ""; // 进度存档 key（B站条目用 bili:// 而不是会过期的 cdn 地址）

    // 列表页；列表态 ←→ 切页
    private static final int TAB_COUNT = 14;
    private static final String[] TAB_NAMES = {"片库", "教学", "推荐", "知识", "AI", "生活", "美食", "萌宠", "美剧", "电影", "清剧", "宝莱坞", "动漫", "收藏"};
    private static final int VOD_FILTER_NONE = 0;
    private static final int VOD_FILTER_QING = 1;
    private static final int VOD_FILTER_BOLLY = 2;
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
    // 清剧：快源内地剧/国产剧 + 关键词搜名剧；片单浏览时过滤宫斗标题
    private static final String[][] VOD_QING = {
            {VOD_HUYA, "内地剧"}, {VOD_JINYING, "内地剧"}, {VOD_ZUIDA, "国产剧"},
            {VOD_NIUNIU, "内地剧"},
    };
    private static final String[] QING_SEARCH = {
            "康熙王朝", "雍正王朝", "走向共和", "铁齿铜牙纪晓岚", "宰相刘罗锅",
            "李卫当官", "于成龙", "神医喜来乐", "大清盐商", "少年康熙",
            "红顶商人胡雪岩", "杨乃武与小白菜", "大宅门", "闯关东", "林则徐", "末代皇帝",
    };
    private static final String[] QING_APIS = {VOD_JINYING, VOD_HUYA, VOD_ZUIDA};
    private static final String[] BOLLYWOOD_SEARCH = {
            "三傻大闹宝莱坞", "摔跤吧爸爸", "巴霍巴利王", "神秘巨星", "小萝莉的猴神大叔",
            "贫民窟的百万富翁", "一个母亲的复仇", "起跑线", "调音师", "误杀瞒天记",
            "宝莱坞", "地球上的星星", "午餐盒", "脑残粉", "天空的颜色",
    };
    private static final String[] BOLLYWOOD_APIS = {VOD_JINYING, VOD_HUYA, VOD_ZUIDA};
    /** 收藏置顶：《钢铁…》2000 电视剧 20 集（金鹰/虎牙等 MacCMS 无条目，构建时固定分集表，零网络解析） */
    private static final String FAV_STEEL_VOD_KEY = "vod://favsteel:2000";
    private static final String FAV_STEEL_BVID = "BV1kaPTzEEtU";
    private static final long[] FAV_STEEL_CIDS = {
            36373859620L, 36373922169L, 36373924274L, 36373925562L, 36373990588L,
            36374382556L, 36374384430L, 36374972964L, 36375431860L, 36375432706L,
            36375494859L, 36375758758L, 36376150557L, 36376151128L, 36376152098L,
            36376152921L, 36376153941L, 36376216172L, 36376216915L, 36376217553L,
    };
    private static final String FAV_STEEL_LABEL = "钢铁是怎样炼成的（2000·20集）";
    private static final String FAV_HORN_VOD_KEY = "vod://favhorn:kzs";
    private static final String FAV_HORN_LABEL = "号角与白鸽 · 抗战史（33期）";
    /** {分集短标题, bvid, cid} — 号角与白鸽【抗战史】构建时写死 */
    private static final String[][] FAV_HORN_PARTS = {
            {"全面抗战的爆发：从七七事变到平津沦陷", "BV1Wdc4e5ELy", "27862958409"},
            {"淞沪会战：老蒋如何在三个月内打光国军精锐？", "BV1w99VYXEUi", "28623569005"},
            {"南京保卫战：南京，有没有不战而亡？", "BV1bSR2YtE3f", "29280176694"},
            {"太原会战：国共两党共赴国难，10万官兵血洒晋北大地", "BV11nL3zaEzt", "29587080740"},
            {"太原保卫战：抗战史上最混乱的城市保卫战", "BV1jeV6zbEyj", "29804201622"},
            {"徐州会战：“杂牌军”如何打胜仗？", "BV17yJJzXEyN", "30088891000"},
            {"台儿庄战役：用血和肉守卫我们的1平方公里", "BV1QqTkzkEyM", "30419977902"},
            {"滕县保卫战：天府子弟，抗日报国！", "BV1VaNjzPEPo", "30561996291"},
            {"徐州突围：60万大军如何跳出包围圈？", "BV1zX3KzhEWF", "30826301715"},
            {"兰封会战：从兰封到花园口，决堤救得了中国吗？", "BV15MgNzUEQw", "31106666210"},
            {"武汉会战（上）：哪里才是日军的“停止线”？", "BV1QzbGzLEYS", "31622760728"},
            {"万家岭大捷：“老虎仔”薛岳如何绞杀106师团？", "BV1yAaBz2EXX", "32197051765"},
            {"武汉会战（下）：武汉沦陷是走向失败还是胜利？", "BV1gtn8zuECD", "32623297294"},
            {"广州战役：中国的南大门是如何不战而失的？", "BV1iE4NzfER9", "32999934764"},
            {"南昌会战：中国，到底怎样才会投降？", "BV1MoUHBeEQP", "34179777127"},
            {"反攻南昌：钩心斗角能打赢日本人吗？", "BV1kD2kB3EqK", "34590821181"},
            {"随枣会战：中国军队如何狂追日军数百里？", "BV1cpijBuE8s", "35182479246"},
            {"第一次长沙会战：谁为日军布下了“罗网”？", "BV1LmzCBmE5W", "35583559951"},
            {"桂南会战：从大胜走向大败，抗战史上处罚最严厉的会战", "BV1zKcKziEMw", "35927822063"},
            {"昆仑关大捷：第一次对日攻坚战的胜利是如何取得的？", "BV1QTw4zJESn", "36690330712"},
            {"抗战时期，中国唯一的一支机械化新军是如何建立的？", "BV1hpAEzcEeS", "36833527559"},
            {"五原大捷：如何在塞北荒原收复一座城？", "BV1SMQ4BpEmu", "37472111623"},
            {"1939年冬季攻势：抗战中的“冰与火之歌”是如何打响的？", "BV1kMoKBhE1b", "37663344057"},
            {"张自忠：“悲情”上将如何陨落抗日战场？", "BV1MnGi6UEaG", "38553453609"},
            {"枣宜会战：反转反转再反转，枣宜会战为何惨败至此？", "BV1Gn7D6CE5P", "38906957305"},
            {"上高会战：谁打出了抗战史上“最精彩的一战”？", "BV18Xj46zE9A", "39278022086"},
            {"中条山会战：谁打出了抗战史上“最耻辱的一战”？", "BV1bqTs6zEK9", "39718029466"},
            {"第二次长沙会战：如何从正面一路平推到长沙？", "BV1iJ346eEFs", "40440562331"},
            {"第三次长沙会战：如何将日军引诱到包围圈？", "BV16s4R6ZEyF", "41325694471"},
            {"入缅援英：中国军队为何要远征缅甸？", "BV1TLaH6sEnr", "42308337717"},
            {"缅中败局：谁坑害了中国远征军？", "BV1rvnd6EE6v", "43069147602"},
            {"败走印度：缅北大撤军到底有多惨？", "BV1MYWq6UEm4", "43567416869"},
            {"抗战时期，日军为什么不占领陕西、四川？", "BV1mB1CzNEGt", "44100946857"},
    };
    private static final String FAV_LUHUO_VOD_KEY = "vod://favluhuo:2850224";
    private static final String FAV_LUHUO_MID = "2850224";
    private static final String FAV_LUHUO_LABEL = "路祸社";
    private static final long FAV_LUHUO_CACHE_MS = 6L * 3600L * 1000L;

    private static final String FAV_PXDX_VOD_KEY = "vod://favpxdx:1433916603";
    private static final String FAV_PXDX_MID = "1433916603";
    private static final String FAV_PXDX_LABEL = "上校派大星";

    private static final String FAV_FLZT_VOD_KEY = "vod://favflzt:199787639";
    private static final String FAV_FLZT_MID = "199787639";
    private static final String FAV_FLZT_LABEL = "法外狂徒张三的日记";

    /** 收藏：猎人战情室（俄乌/也门/缅甸沙盘）。投稿列表走 chat-proxy /api/bili-up-videos——
     *  TV 直连 B站空间接口必被 -352 风控（缺 buvid + dm_img 参数 + 登录态），服务端带齐才有 832 条 */
    private static final String FAV_LRZQS_VOD_KEY = "vod://favlrzqs:2109906209";
    private static final String FAV_LRZQS_MID = "2109906209";
    private static final String FAV_LRZQS_LABEL = "猎人战情室";

    /** 收藏：一摩尔炸鸡翅（xQc 切片翻译）。投稿 8000+，服务端只翻最新 2000 期（MAX_PAGES=40） */
    private static final String FAV_YIMOL_VOD_KEY = "vod://favyimol:34842921";
    private static final String FAV_YIMOL_MID = "34842921";
    private static final String FAV_YIMOL_LABEL = "一摩尔炸鸡翅";

    /** 收藏：长生不老的巴国王（牢A 切片）。投稿 3000+，服务端只翻最新 2000 期（MAX_PAGES=40） */
    private static final String FAV_BAGUO_VOD_KEY = "vod://favbago:325434749";
    private static final String FAV_BAGUO_MID = "325434749";
    private static final String FAV_BAGUO_LABEL = "长生不老的巴国王";

    /** 收藏：黄家守卫军（军事/政权史讲解，投稿 18 期，一次拉全） */
    private static final String FAV_HJSWJ_VOD_KEY = "vod://favhjswj:393865074";
    private static final String FAV_HJSWJ_MID = "393865074";
    private static final String FAV_HJSWJ_LABEL = "黄家守卫军";

    /** 收藏：壹根甘蔗（投稿 43 期，一次拉全） */
    private static final String FAV_YGGZ_VOD_KEY = "vod://favyggz:153333159";
    private static final String FAV_YGGZ_MID = "153333159";
    private static final String FAV_YGGZ_LABEL = "壹根甘蔗";

    /** 收藏：子牧野（B站空间 39754246） */
    private static final String FAV_ZIMUYE_VOD_KEY = "vod://favzimuye:39754246";
    private static final String FAV_ZIMUYE_MID = "39754246";
    private static final String FAV_ZIMUYE_LABEL = "子牧野";

    private static final String FAV_CHUHAN_VOD_KEY = "vod://favchuhan:48449";
    private static final String FAV_CHUHAN_LABEL = "楚汉传奇 · 楚汉争霸（金鹰·80集）";
    /** {分集名, 原始 m3u8 页址} — 金鹰 jinyingm3u8 / 楚汉传奇 */
    private static final String[][] FAV_CHUHAN_PARTS = {
            {"第1集", "https://hd.kuktxu.com/play/QdJx9Zva/index.m3u8"},
            {"第2集", "https://hd.kuktxu.com/play/xbolgQkd/index.m3u8"},
            {"第3集", "https://hd.kuktxu.com/play/QbYm9vWb/index.m3u8"},
            {"第4集", "https://hd.kuktxu.com/play/negE9LDb/index.m3u8"},
            {"第5集", "https://hd.kuktxu.com/play/0dNB69Nd/index.m3u8"},
            {"第6集", "https://hd.kuktxu.com/play/7e54z9Ad/index.m3u8"},
            {"第7集", "https://hd.kuktxu.com/play/ZdPEV12e/index.m3u8"},
            {"第8集", "https://hd.kuktxu.com/play/7axxrvEa/index.m3u8"},
            {"第9集", "https://hd.kuktxu.com/play/oeEpV94d/index.m3u8"},
            {"第10集", "https://hd.kuktxu.com/play/6dBmYrob/index.m3u8"},
            {"第11集", "https://hd.kuktxu.com/play/PdRJVlwd/index.m3u8"},
            {"第12集", "https://hd.kuktxu.com/play/9avvplna/index.m3u8"},
            {"第13集", "https://hd.kuktxu.com/play/9avvplMa/index.m3u8"},
            {"第14集", "https://hd.kuktxu.com/play/vbmj9O3d/index.m3u8"},
            {"第15集", "https://hd.kuktxu.com/play/Pe9NE1Ya/index.m3u8"},
            {"第16集", "https://hd.kuktxu.com/play/Qe1Nvzja/index.m3u8"},
            {"第17集", "https://hd.kuktxu.com/play/wdLzVZva/index.m3u8"},
            {"第18集", "https://hd.kuktxu.com/play/vbmj9Ond/index.m3u8"},
            {"第19集", "https://hd.kuktxu.com/play/QdJx9Nya/index.m3u8"},
            {"第20集", "https://hd.kuktxu.com/play/kazzw62a/index.m3u8"},
            {"第21集", "https://hd.kuktxu.com/play/QbYm9yYb/index.m3u8"},
            {"第22集", "https://hd.kuktxu.com/play/zbqnkQyd/index.m3u8"},
            {"第23集", "https://hd.kuktxu.com/play/ZdPEVz6e/index.m3u8"},
            {"第24集", "https://hd.kuktxu.com/play/Qe1Nv6qa/index.m3u8"},
            {"第25集", "https://hd.kuktxu.com/play/xe70B9Ba/index.m3u8"},
            {"第26集", "https://hd.kuktxu.com/play/mbkL02vd/index.m3u8"},
            {"第27集", "https://hd.kuktxu.com/play/oeEpVxWd/index.m3u8"},
            {"第28集", "https://hd.kuktxu.com/play/0dNB602d/index.m3u8"},
            {"第29集", "https://hd.kuktxu.com/play/7axxr1la/index.m3u8"},
            {"第30集", "https://hd.kuktxu.com/play/xbolgyYd/index.m3u8"},
            {"第31集", "https://hd.kuktxu.com/play/xbolgjLd/index.m3u8"},
            {"第32集", "https://hd.kuktxu.com/play/negE9njb/index.m3u8"},
            {"第33集", "https://hd.kuktxu.com/play/negE9nrb/index.m3u8"},
            {"第34集", "https://hd.kuktxu.com/play/NbW09qEd/index.m3u8"},
            {"第35集", "https://hd.kuktxu.com/play/vbmj9ERd/index.m3u8"},
            {"第36集", "https://hd.kuktxu.com/play/Qe1Nv9Za/index.m3u8"},
            {"第37集", "https://hd.kuktxu.com/play/PdRJVLVd/index.m3u8"},
            {"第38集", "https://hd.kuktxu.com/play/Pe9NEgJa/index.m3u8"},
            {"第39集", "https://hd.kuktxu.com/play/6dBmYnQb/index.m3u8"},
            {"第40集", "https://hd.kuktxu.com/play/9avvpj8a/index.m3u8"},
            {"第41集", "https://hd.kuktxu.com/play/wdLzVPDa/index.m3u8"},
            {"第42集", "https://hd.kuktxu.com/play/Le3XxwAa/index.m3u8"},
            {"第43集", "https://hd.kuktxu.com/play/NbW09Wxd/index.m3u8"},
            {"第44集", "https://hd.kuktxu.com/play/oeEpVKgd/index.m3u8"},
            {"第45集", "https://hd.kuktxu.com/play/0dNB67vd/index.m3u8"},
            {"第46集", "https://hd.kuktxu.com/play/Pe9NELDa/index.m3u8"},
            {"第47集", "https://hd.kuktxu.com/play/vbmj9MGd/index.m3u8"},
            {"第48集", "https://hd.kuktxu.com/play/9avvp95a/index.m3u8"},
            {"第49集", "https://hd.kuktxu.com/play/vbmj9M9d/index.m3u8"},
            {"第50集", "https://hd.kuktxu.com/play/Le3XxKRa/index.m3u8"},
            {"第51集", "https://hd.kuktxu.com/play/zbqnkD0d/index.m3u8"},
            {"第52集", "https://hd.kuktxu.com/play/6dBmYRkb/index.m3u8"},
            {"第53集", "https://hd.kuktxu.com/play/9avvp90a/index.m3u8"},
            {"第54集", "https://hd.kuktxu.com/play/Qe1NvQVa/index.m3u8"},
            {"第55集", "https://hd.kuktxu.com/play/PdRJVwOd/index.m3u8"},
            {"第56集", "https://hd.kuktxu.com/play/xe70BOya/index.m3u8"},
            {"第57集", "https://hd.kuktxu.com/play/wdLzV5Xa/index.m3u8"},
            {"第58集", "https://hd.kuktxu.com/play/mbkL0DNd/index.m3u8"},
            {"第59集", "https://hd.kuktxu.com/play/kazzw9Za/index.m3u8"},
            {"第60集", "https://hd.kuktxu.com/play/QdJx9lJa/index.m3u8"},
            {"第61集", "https://hd.kuktxu.com/play/QbYm9rMb/index.m3u8"},
            {"第62集", "https://hd.kuktxu.com/play/ZdPEVg1e/index.m3u8"},
            {"第63集", "https://hd.kuktxu.com/play/xbolg8Bd/index.m3u8"},
            {"第64集", "https://hd.kuktxu.com/play/negE98Gb/index.m3u8"},
            {"第65集", "https://hd.kuktxu.com/play/7e54zVKd/index.m3u8"},
            {"第66集", "https://hd.kuktxu.com/play/5eVRp5Me/index.m3u8"},
            {"第67集", "https://hd.kuktxu.com/play/0dNB6Wpd/index.m3u8"},
            {"第68集", "https://hd.kuktxu.com/play/NbW09ovd/index.m3u8"},
            {"第69集", "https://hd.kuktxu.com/play/oeEpVW0d/index.m3u8"},
            {"第70集", "https://hd.kuktxu.com/play/QbYm9YKb/index.m3u8"},
            {"第71集", "https://hd.kuktxu.com/play/negE9yYb/index.m3u8"},
            {"第72集", "https://hd.kuktxu.com/play/ZdPEVKwe/index.m3u8"},
            {"第73集", "https://hd.kuktxu.com/play/7e54zwBd/index.m3u8"},
            {"第74集", "https://hd.kuktxu.com/play/mbkL0j5d/index.m3u8"},
            {"第75集", "https://hd.kuktxu.com/play/kazzw4Ya/index.m3u8"},
            {"第76集", "https://hd.kuktxu.com/play/zbqnkp2d/index.m3u8"},
            {"第77集", "https://hd.kuktxu.com/play/xbolgmjd/index.m3u8"},
            {"第78集", "https://hd.kuktxu.com/play/oeEpVyvd/index.m3u8"},
            {"第79集", "https://hd.kuktxu.com/play/7axxry9a/index.m3u8"},
            {"第80集完结", "https://hd.kuktxu.com/play/QdJx9K2a/index.m3u8"},
    };

    private static final String FAV_JOE_VOD_KEY = "vod://favjoe:54909";
    private static final String FAV_JOE_LABEL = "明日之丈（金鹰·79集）";
    /** {分集名, m3u8} — 金鹰 jinyingm3u8 */
    private static final String[][] FAV_JOE_PARTS = {
            {"第1集", "https://hd.kuktxu.com/play/vbmmlErb/index.m3u8"},
            {"第2集", "https://hd.kuktxu.com/play/7axAO13b/index.m3u8"},
            {"第3集", "https://hd.kuktxu.com/play/xboopyBb/index.m3u8"},
            {"第4集", "https://hd.kuktxu.com/play/vbmmlE9b/index.m3u8"},
            {"第5集", "https://hd.kuktxu.com/play/7e5kJLKb/index.m3u8"},
            {"第6集", "https://hd.kuktxu.com/play/NbWrk8Qa/index.m3u8"},
            {"第7集", "https://hd.kuktxu.com/play/wdLOMYAb/index.m3u8"},
            {"第8集", "https://hd.kuktxu.com/play/mbkk9r6b/index.m3u8"},
            {"第9集", "https://hd.kuktxu.com/play/0dNgQ8De/index.m3u8"},
            {"第10集", "https://hd.kuktxu.com/play/9avyKj0e/index.m3u8"},
            {"第11集", "https://hd.kuktxu.com/play/mbkk9rNb/index.m3u8"},
            {"第12集", "https://hd.kuktxu.com/play/ZdPkXQ1b/index.m3u8"},
            {"第13集", "https://hd.kuktxu.com/play/kazDV7Zd/index.m3u8"},
            {"第14集", "https://hd.kuktxu.com/play/QbYwo5Me/index.m3u8"},
            {"第15集", "https://hd.kuktxu.com/play/Qe1Ox6mb/index.m3u8"},
            {"第16集", "https://hd.kuktxu.com/play/Le3gB9Oe/index.m3u8"},
            {"第17集", "https://hd.kuktxu.com/play/6dBAl8Nb/index.m3u8"},
            {"第18集", "https://hd.kuktxu.com/play/negO12Ge/index.m3u8"},
            {"第19集", "https://hd.kuktxu.com/play/oeEErxYe/index.m3u8"},
            {"第20集", "https://hd.kuktxu.com/play/Pe9oR2Bb/index.m3u8"},
            {"第21集", "https://hd.kuktxu.com/play/PdRm2MKb/index.m3u8"},
            {"第22集", "https://hd.kuktxu.com/play/9avyKjXe/index.m3u8"},
            {"第23集", "https://hd.kuktxu.com/play/6dBAlrYb/index.m3u8"},
            {"第24集", "https://hd.kuktxu.com/play/zbqqwl0b/index.m3u8"},
            {"第25集", "https://hd.kuktxu.com/play/PdRm2lEb/index.m3u8"},
            {"第26集", "https://hd.kuktxu.com/play/9avyKQ5e/index.m3u8"},
            {"第27集", "https://hd.kuktxu.com/play/vbmmlqGb/index.m3u8"},
            {"第28集", "https://hd.kuktxu.com/play/zbqqwlpb/index.m3u8"},
            {"第29集", "https://hd.kuktxu.com/play/wdLOMZrb/index.m3u8"},
            {"第30集", "https://hd.kuktxu.com/play/QdJMGNJb/index.m3u8"},
            {"第31集", "https://hd.kuktxu.com/play/xe7mNp1b/index.m3u8"},
            {"第32集", "https://hd.kuktxu.com/play/Pe9oR9Db/index.m3u8"},
            {"第33集", "https://hd.kuktxu.com/play/oeEEr6ve/index.m3u8"},
            {"第34集", "https://hd.kuktxu.com/play/negO173e/index.m3u8"},
            {"第35集", "https://hd.kuktxu.com/play/wdLOMnwb/index.m3u8"},
            {"第36集", "https://hd.kuktxu.com/play/7e5kJAvb/index.m3u8"},
            {"第37集", "https://hd.kuktxu.com/play/xboop6jb/index.m3u8"},
            {"第38集", "https://hd.kuktxu.com/play/ZdPkXgnb/index.m3u8"},
            {"第39集", "https://hd.kuktxu.com/play/Qe1OxQRb/index.m3u8"},
            {"第40集", "https://hd.kuktxu.com/play/9avyKJre/index.m3u8"},
            {"第41集", "https://hd.kuktxu.com/play/zbqqw6rb/index.m3u8"},
            {"第42集", "https://hd.kuktxu.com/play/xe7mNnrb/index.m3u8"},
            {"第43集", "https://hd.kuktxu.com/play/QbYwoVne/index.m3u8"},
            {"第44集", "https://hd.kuktxu.com/play/mbkk9wEb/index.m3u8"},
            {"第45集", "https://hd.kuktxu.com/play/QbYwoqpe/index.m3u8"},
            {"第46集", "https://hd.kuktxu.com/play/zbqqwVGb/index.m3u8"},
            {"第47集", "https://hd.kuktxu.com/play/0dNgQ56e/index.m3u8"},
            {"第48集", "https://hd.kuktxu.com/play/6dBAlQXb/index.m3u8"},
            {"第49集", "https://hd.kuktxu.com/play/vbmmlGOb/index.m3u8"},
            {"第50集", "https://hd.kuktxu.com/play/kazDVQ8d/index.m3u8"},
            {"第51集", "https://hd.kuktxu.com/play/negO1QYe/index.m3u8"},
            {"第52集", "https://hd.kuktxu.com/play/mbkk9BXb/index.m3u8"},
            {"第53集", "https://hd.kuktxu.com/play/NbWrkoga/index.m3u8"},
            {"第54集", "https://hd.kuktxu.com/play/xboopA3b/index.m3u8"},
            {"第55集", "https://hd.kuktxu.com/play/Qe1OxYPb/index.m3u8"},
            {"第56集", "https://hd.kuktxu.com/play/9avyKDme/index.m3u8"},
            {"第57集", "https://hd.kuktxu.com/play/NbWrkjJa/index.m3u8"},
            {"第58集", "https://hd.kuktxu.com/play/zbqqw62b/index.m3u8"},
            {"第59集", "https://hd.kuktxu.com/play/7axAO79b/index.m3u8"},
            {"第60集", "https://hd.kuktxu.com/play/mbkk9B5b/index.m3u8"},
            {"第61集", "https://hd.kuktxu.com/play/oeEErWke/index.m3u8"},
            {"第62集", "https://hd.kuktxu.com/play/Le3gBKMe/index.m3u8"},
            {"第63集", "https://hd.kuktxu.com/play/Le3gBJQe/index.m3u8"},
            {"第64集", "https://hd.kuktxu.com/play/xboopXKb/index.m3u8"},
            {"第65集", "https://hd.kuktxu.com/play/PdRm2wqb/index.m3u8"},
            {"第66集", "https://hd.kuktxu.com/play/Pe9oRLxb/index.m3u8"},
            {"第67集", "https://hd.kuktxu.com/play/negO1M6e/index.m3u8"},
            {"第68集", "https://hd.kuktxu.com/play/Pe9oRX3b/index.m3u8"},
            {"第69集", "https://hd.kuktxu.com/play/9avyKJVe/index.m3u8"},
            {"第70集", "https://hd.kuktxu.com/play/kazDVqmd/index.m3u8"},
            {"第71集", "https://hd.kuktxu.com/play/ZdPkX6Wb/index.m3u8"},
            {"第72集", "https://hd.kuktxu.com/play/vbmmlXpb/index.m3u8"},
            {"第73集", "https://hd.kuktxu.com/play/0dNgQWze/index.m3u8"},
            {"第74集", "https://hd.kuktxu.com/play/7e5kJKRb/index.m3u8"},
            {"第75集", "https://hd.kuktxu.com/play/QdJMGzob/index.m3u8"},
            {"第76集", "https://hd.kuktxu.com/play/xe7mNOjb/index.m3u8"},
            {"第77集", "https://hd.kuktxu.com/play/7axAOLrb/index.m3u8"},
            {"第78集", "https://hd.kuktxu.com/play/vbmmlX0b/index.m3u8"},
            {"第79集完结", "https://hd.kuktxu.com/play/QdJMGEPb/index.m3u8"},
    };

    private static final String FAV_EVA_VOD_KEY = "vod://faveva:35935";
    private static final String FAV_EVA_LABEL = "新世纪福音战士（金鹰·TV）";
    /** {分集名, m3u8} — 含 21–24 分割篇 */
    private static final String[][] FAV_EVA_PARTS = {
            {"第01集", "https://hd.kuktxu.com/play/negnJ83d/index.m3u8"},
            {"第02集", "https://hd.kuktxu.com/play/vbmYZ8rb/index.m3u8"},
            {"第03集", "https://hd.kuktxu.com/play/zbqlx6Ga/index.m3u8"},
            {"第04集", "https://hd.kuktxu.com/play/7ax2kLqd/index.m3u8"},
            {"第05集", "https://hd.kuktxu.com/play/6dBPB9Na/index.m3u8"},
            {"第06集", "https://hd.kuktxu.com/play/QdJN6WPd/index.m3u8"},
            {"第07集", "https://hd.kuktxu.com/play/0dNYkWpb/index.m3u8"},
            {"第08集", "https://hd.kuktxu.com/play/PdRP6jKa/index.m3u8"},
            {"第09集", "https://hd.kuktxu.com/play/QbYyEqnb/index.m3u8"},
            {"第10集", "https://hd.kuktxu.com/play/Le3y1Vxb/index.m3u8"},
            {"第11集", "https://hd.kuktxu.com/play/xe7p3Vra/index.m3u8"},
            {"第12集", "https://hd.kuktxu.com/play/negnJM3d/index.m3u8"},
            {"第13集", "https://hd.kuktxu.com/play/vbmYZNrb/index.m3u8"},
            {"第14集", "https://hd.kuktxu.com/play/zbqlxLGa/index.m3u8"},
            {"第15集", "https://hd.kuktxu.com/play/negnJXYd/index.m3u8"},
            {"第16集", "https://hd.kuktxu.com/play/vbmYZXOb/index.m3u8"},
            {"第17集", "https://hd.kuktxu.com/play/zbqlx82a/index.m3u8"},
            {"第18集", "https://hd.kuktxu.com/play/7ax2kj9d/index.m3u8"},
            {"第19集", "https://hd.kuktxu.com/play/6dBPBEXa/index.m3u8"},
            {"第20集", "https://hd.kuktxu.com/play/QdJN6X2d/index.m3u8"},
            {"第21-1集", "https://hd.kuktxu.com/play/PdRP6Bqa/index.m3u8"},
            {"第21-2集", "https://hd.kuktxu.com/play/xe7p3Jja/index.m3u8"},
            {"第22-1集", "https://hd.kuktxu.com/play/negnJDYd/index.m3u8"},
            {"第22-2集", "https://hd.kuktxu.com/play/vbmYZ0Ob/index.m3u8"},
            {"第23-1集", "https://hd.kuktxu.com/play/zbqlxp2a/index.m3u8"},
            {"第23-2集", "https://hd.kuktxu.com/play/7ax2kz9d/index.m3u8"},
            {"第24-1集", "https://hd.kuktxu.com/play/6dBPBXXa/index.m3u8"},
            {"第24-2集", "https://hd.kuktxu.com/play/QdJN6K2d/index.m3u8"},
            {"第25集", "https://hd.kuktxu.com/play/0dNYkK6b/index.m3u8"},
            {"第26集", "https://hd.kuktxu.com/play/PdRP6Kqa/index.m3u8"},
    };

    private int bollywoodSearchIdx = 0;
    private int tab = 0;
    private String vodBase = DEFAULT_VOD;
    private static String biliSessdata = "";
    private String biliFallbackSrc = "";
    private String biliFallbackLabel = "";
    @SuppressWarnings("unchecked")
    private final List<String>[] tabLabels = newArrayLists(TAB_COUNT);
    @SuppressWarnings("unchecked")
    private final List<String>[] tabSrcs = newArrayLists(TAB_COUNT);
    @SuppressWarnings("unchecked")
    private final java.util.Set<String>[] tabSeen = newHashSets(TAB_COUNT);
    private final boolean[] tabLoaded = new boolean[TAB_COUNT];
    private final int[] tabPage = new int[TAB_COUNT];    // 最近拉到第几页（可续页用）
    private final int[] tabMaxPage = new int[TAB_COUNT];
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

    @SuppressWarnings("unchecked")
    private static List<String>[] newArrayLists(int n) {
        List<String>[] a = (List<String>[]) new List[n];
        for (int i = 0; i < n; i++) a[i] = new ArrayList<String>();
        return a;
    }

    @SuppressWarnings("unchecked")
    private static java.util.Set<String>[] newHashSets(int n) {
        java.util.Set<String>[] a = (java.util.Set<String>[]) new java.util.Set[n];
        for (int i = 0; i < n; i++) a[i] = new java.util.HashSet<String>();
        return a;
    }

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
        ensureFavSteelVodMap(); // 收藏《钢铁…》分集表常驻，不依赖收藏页是否已加载
        ensureFavHornVodMap();
        ensureFavChuhanVodMap();
        ensureFavJoeVodMap();
        ensureFavEvaVodMap();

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
                if (src.length() == 0 || src.startsWith("noop://")) return; // 占位/暂无片源
                if (src.equals("back://")) exitEps();
                else if (src.equals("home://")) exitToTvHome();
                else if (src.startsWith("vod://")) showEps(src);
                else if (src.startsWith("bmddm://")) onBmddmPick(src, adapter.getItem(pos));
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
        osd.setVisibility(View.GONE);

        setContentView(root);

        readConf();
        startRemoteDiscovery();
        refreshList();
        handleIntent(getIntent());
        startHttp();
        startDiscovery();
        startUpdateCheck(false);
        ui.postDelayed(updateTick, UPDATE_PERIOD_MS);
    }

    @Override
    protected void onNewIntent(Intent intent) {
        super.onNewIntent(intent);
        handleIntent(intent);
    }

    @Override
    protected void onResume() {
        super.onResume();
        // 被 /launch、HOME 或最近任务拉回前台且当前没在播：补播 CCTV-9（onNewIntent 已置 autoplayLive）
        if (autoplayLive && !prepared) maybeAutoplayLive();
    }

    @Override
    protected void onDestroy() {
        running = false;
        try { if (http != null) http.close(); } catch (Exception ignored) {}
        try { if (udp != null) udp.close(); } catch (Exception ignored) {}
        releasePlayer();
        try { if (wl.isHeld()) wl.release(); } catch (Exception ignored) {}
        super.onDestroy();
    }

    private void handleIntent(Intent it) {
        if (it == null) return;
        Uri d = it.getData();
        boolean deepLink = d != null && "tvplay".equals(d.getScheme());
        // 一点开 TVPlay 就自动播 CCTV-9（HOME/开机/桌面图标/最近任务都算；已经在播就不重复处理）
        if (!deepLink && !prepared) {
            autoplayLive = true;
            autoplayRetries = 0;
        }
        if (deepLink) {
            String url = d.getQueryParameter("url");
            if (url != null && url.length() > 0) play(url, url);
        }
    }

    /** 回电视自己的桌面（TVPlay 当 HOME 时用）：优酷桌面 → 海尔设置 → 系统设置 */
    private void exitToTvHome() {
        for (String pkg : new String[]{"com.youku.taitan.tv", "com.haier.tv.menusetting"}) {
            try {
                Intent it = getPackageManager().getLaunchIntentForPackage(pkg);
                if (it != null) {
                    it.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK);
                    startActivity(it);
                    return;
                }
            } catch (Exception ignored) {}
        }
        try {
            startActivity(new Intent(android.provider.Settings.ACTION_SETTINGS));
        } catch (Exception e) {
            osd("找不到电视主页，按 HOME 键切回");
        }
    }

    /** HTTP /launch?pkg=：打开已装应用；tvplay/self 回自己，youku 回优酷，home 回电视主页 */
    private void launchApp(String pkg) {
        try {
            String p = pkg == null ? "" : pkg.trim();
            evlog("launch req [" + p + "]");
            if ("home".equalsIgnoreCase(p)) { exitToTvHome(); return; }
            if ("youku".equalsIgnoreCase(p)) p = "com.youku.taitan.tv";
            if (p.length() == 0 || "tvplay".equalsIgnoreCase(p) || "self".equalsIgnoreCase(p)) {
                // 从别的 App 回来不能只 startActivity（5.1 上自己拉自己任务不回前台）：直接把自己的任务提到最前
                if (!prepared) autoplayLive = true;
                try {
                    android.app.ActivityManager am = (android.app.ActivityManager) getSystemService(ACTIVITY_SERVICE);
                    am.moveTaskToFront(getTaskId(), 0);
                    evlog("launch self moveTask");
                    return;
                } catch (Exception e) {
                    evlog("moveTask fail " + e);
                }
                p = getPackageName();
            }
            Intent it = getPackageManager().getLaunchIntentForPackage(p);
            if (it == null) { evlog("launch no activity " + p); osd("找不到应用 " + p); return; }
            it.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK);
            startActivity(it);
            evlog("launch start " + p);
        } catch (Exception e) {
            evlog("launch fail " + e);
            osd("打开失败 " + e.getMessage());
        }
    }

    // ---------- 配置 ----------

    private void readConf() {
        listUrls.clear();
        directItems.clear();
        biliSessdata = "";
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
                    // 电脑地址以 APK 内置 BUILTIN_REMOTE 为准；conf 里 remote=http://旧IP 不再生效
                    if ("auto".equalsIgnoreCase(v)) forceAuto = true;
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
        if (isAbandonedRemote(discoveredRemote)) {
            discoveredRemote = "";
            prefs.edit().remove("discovered_remote").apply();
        }
        confRemote = false;
        confRemoteBase = "";
        failedConfBase = "";
        if (forceAuto) {
            remoteBase = discoveredRemote.length() > 0 ? discoveredRemote : BUILTIN_REMOTE;
        } else if (discoveredRemote.length() > 0) {
            remoteBase = discoveredRemote;
        } else {
            remoteBase = BUILTIN_REMOTE;
        }
    }

    /** 已弃用的电脑 LAN 地址（prefs/conf 里清掉，避免升级后仍指旧机） */
    private static boolean isAbandonedRemote(String base) {
        if (base == null || base.length() == 0) return false;
        String h = hostOf(base);
        return "192.168.1.7".equals(h);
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
        if (confRemote && confRemoteBase.length() > 0 && confRemoteBase.equals(preferred)) {
            failedConfBase = confRemoteBase;
        }
        for (int i = 0; i < REMOTE_LAN_FALLBACKS.length; i++) {
            String fb = REMOTE_LAN_FALLBACKS[i];
            if (fb.equals(preferred) || fb.equals(failedConfBase)) continue;
            if (probeRemote(fb)) return fb;
        }
        List<String> lan = new ArrayList<String>();
        List<String> tunnel = new ArrayList<String>();
        for (String u0 : LATEST_URLS) {
            String u = u0 + (u0.contains("?") ? "&" : "?") + "t=" + System.currentTimeMillis();
            String body = httpGet(u, true, 4000, 5000);
            if (body == null) continue;
            try {
                JSONObject o = new JSONObject(body.trim());
                addUnique(lan, lanBase(o));
                String lip = o.optString("lanIp", "");
                if (isPrivateIp(lip)) addUnique(lan, "http://" + lip + ":8787");
                addUnique(tunnel, tunnelBase(o));
            } catch (Exception e) {
                evlog("latest parse " + u0 + " " + e);
            }
        }
        for (String base : lan) if (probeRemote(base)) return base;
        for (String base : tunnel) if (probeRemote(base)) return base;
        for (int i = 0; i < REMOTE_LAN_FALLBACKS.length; i++) {
            String fb = REMOTE_LAN_FALLBACKS[i];
            if (probeRemote(fb)) return fb;
        }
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
                    if (t != 13 && paths.size() == 0) { // 接口抖一下别直接空页，隔 1.2s 再试一次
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
        else if (t == 10) {
            fetchVodQingCurated(labels, paths);
            if (paths.size() == 0) fetchVod(labels, paths, 1 + r.nextInt(5), VOD_QING, "清剧", t, VOD_FILTER_QING);
        } else if (t == 11) {
            fetchVodBollywoodCurated(labels, paths);
            if (paths.size() == 0) fetchVodBollywoodMore(labels, paths, t);
        } else if (t == 12) {
            fetchBmddm(labels, paths, Math.max(1, tabPage[12]));
        } else if (t == 13) {
            fetchFavoritesCurated(labels, paths, t);
        } else if (t == 8 || t == 9) {
            String[][] feeds = t == 8 ? VOD_DRAMA : VOD_MOVIE;
            String tag = t == 8 ? "美剧" : "电影";
            fetchVod(labels, paths, 1, feeds, tag, t, VOD_FILTER_NONE); // 先第 1 页摸 pagecount
            if (tabMaxPage[t] > 1) {
                int pg = 1 + r.nextInt(Math.min(tabMaxPage[t], 300));
                if (pg != 1) {
                    List<String> l2 = new ArrayList<String>();
                    List<String> p2 = new ArrayList<String>();
                    fetchVod(l2, p2, pg, feeds, tag, t, VOD_FILTER_NONE);
                    if (p2.size() > 0) { labels.clear(); paths.clear(); labels.addAll(l2); paths.addAll(p2); }
                }
            }
        }
    }

    private void postCache(final int t, final List<String> labels, final List<String> paths) {
        if (t == 13) {
            addFavRows(labels, paths);
        }
        ui.post(new Runnable() {
            public void run() {
                tabLabels[t].clear(); tabLabels[t].addAll(labels);
                tabSrcs[t].clear(); tabSrcs[t].addAll(paths);
                tabSeen[t].clear(); tabSeen[t].addAll(paths);
                tabLoaded[t] = true;
                if (tab == t) applyList(labels, paths);
                if (t == 0) maybeAutoplayLive(); // 开机自启：片库一到位就直接开播央视
            }
        });
    }

    /** 打开 App 自动开播：固定 CCTV-9（不记上次的台）；列表还没到就隔 10 秒重试（最多 6 次，等电视网络起来） */
    private void maybeAutoplayLive() {
        if (!autoplayLive || prepared) return;
        int idx = 0, size = 0;
        String src = "", name = "";
        synchronized (liveSrcs) {
            size = liveSrcs.size();
            if (size > 0) {
                idx = -1;
                for (int i = 0; i < size; i++) {
                    String n = liveNames.get(i);
                    if (n != null && n.matches("^CCTV-?9(\\s.*|$)")) { idx = i; break; }
                }
                if (idx < 0) idx = 0; // 列表里没写 CCTV-9 就播第一个
                src = liveSrcs.get(idx);
                name = liveNames.get(idx);
            }
        }
        if (size == 0) {
            if (autoplayRetries++ < 6) {
                ui.postDelayed(new Runnable() {
                    public void run() {
                        if (autoplayLive && !prepared) refreshList();
                    }
                }, 10000);
            } else {
                // 等不到直播列表（电视网络一直没起来）就退回菜单，别一直黑屏
                autoplayLive = false;
                showList();
            }
            return;
        }
        autoplayLive = false;
        osd("自动播放 " + name);
        play(src, (idx + 1) + "/" + size + " " + name, src);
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
        final int t = tab;
        if (!tabLoaded[t]) return;
        loadingMore = true;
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
                } else if (t == 10) {
                    int max = Math.max(1, tabMaxPage[t]);
                    fetchVod(labels, paths, tabPage[t] + 1 > max ? 1 : tabPage[t] + 1, VOD_QING, "清剧", t, VOD_FILTER_QING);
                } else if (t == 11) {
                    fetchVodBollywoodMore(labels, paths, t);
                } else if (t == 12) {
                    fetchBmddm(labels, paths, tabPage[12] + 1);
                } else if (t == 13) {
                    // 收藏页仅置顶条目，不续拉搜索
                } else if (t == 8 || t == 9) {
                    int max = Math.max(1, tabMaxPage[t]);
                    fetchVod(labels, paths, tabPage[t] + 1 > max ? 1 : tabPage[t] + 1,
                            t == 8 ? VOD_DRAMA : VOD_MOVIE, t == 8 ? "美剧" : "电影", t, VOD_FILTER_NONE);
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
        // 自动开播等待中 / 正在播放时，后台刷新到的列表不能把菜单弹出来盖住电视画面
        if (listVisible) {
            osd("选择视频播放 (" + srcs.size() + ") ◀▶切源  http://" + localIp() + ":" + HTTP_PORT);
        } else if (!autoplayLive && !prepared && mp == null) {
            showList();
        }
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
        synchronized (liveSrcs) {
            liveSrcs.clear();
            liveNames.clear();
        }
        for (String lu : new ArrayList<String>(listUrls)) fetchPlaylist(lu, titles, srcList);
        ensureLiveChannels(titles, srcList);
        for (String it : new ArrayList<String>(directItems)) {
            int p = it.indexOf('|');
            titles.add("【在线】" + it.substring(0, p));
            srcList.add(proxify(it.substring(p + 1)));
        }
        // TVPlay 当默认桌面（HOME）时，给一条回优酷/海尔桌面的路，不然只能重启电视
        titles.add("« 返回电视主页（优酷）");
        srcList.add("home://");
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

    /** bmddm.com（黑猫动漫）：经 chat-proxy 刮削片单 */
    private void fetchBmddm(List<String> titles, List<String> srcsOut, int pg) {
        if (remoteBase.length() == 0) return;
        String body = httpGet(remoteBase + "/api/bmddm-videos?pg=" + pg);
        if (body == null) {
            startRemoteDiscovery();
            return;
        }
        try {
            JSONObject root = new JSONObject(body);
            JSONArray items = root.optJSONArray("items");
            if (items == null || items.length() == 0) return;
            tabPage[12] = pg;
            for (int i = 0; i < items.length(); i++) {
                JSONObject it = items.optJSONObject(i);
                if (it == null) continue;
                String id = it.optString("id", "");
                String name = it.optString("title", "?");
                if (id.length() == 0) continue;
                titles.add("【动漫】" + name);
                srcsOut.add("bmddm://" + id);
            }
        } catch (Exception e) {
            evlog("fetchBmddm " + e);
        }
    }

    private void onBmddmPick(String src, final String label) {
        String path = src.length() > 9 ? src.substring(9) : "";
        String[] parts = path.split("/");
        if (parts.length >= 3) {
            resolveBmddm(parts[0], parts[1], parts[2], label);
            return;
        }
        if (parts.length == 1 && parts[0].length() > 0) showBmddmEps(parts[0], label);
    }

    private void showBmddmEps(final String showId, final String listLabel) {
        osd("加载分集…");
        new Thread(new Runnable() {
            public void run() {
                String body = httpGet(remoteBase + "/api/bmddm-episodes?show=" + showId);
                final List<String> labels = new ArrayList<String>();
                final List<String> paths = new ArrayList<String>();
                labels.add("« 返回片单");
                paths.add("back://");
                if (body != null) {
                    try {
                        JSONObject root = new JSONObject(body);
                        JSONArray eps = root.optJSONArray("episodes");
                        if (eps != null) {
                            for (int i = 0; i < eps.length(); i++) {
                                JSONObject e = eps.optJSONObject(i);
                                if (e == null) continue;
                                String title = e.optString("title", "集");
                                String line = e.optString("line", "0");
                                String ep = e.optString("ep", "0");
                                labels.add(title);
                                paths.add("bmddm://" + showId + "/" + line + "/" + ep);
                            }
                        }
                    } catch (Exception ex) {
                        evlog("showBmddmEps " + ex);
                    }
                }
                if (paths.size() <= 1) {
                    labels.add("【提示】分集拉取失败");
                    paths.add("");
                }
                ui.post(new Runnable() {
                    public void run() {
                        inEpPicker = true;
                        applyList(labels, paths);
                        fileList.setSelection(0);
                    }
                });
            }
        }, "bmddm-eps").start();
    }

    private void resolveBmddm(final String showId, final String line, final String ep, final String label) {
        osd("解析播放地址…");
        new Thread(new Runnable() {
            public void run() {
                String body = httpGet(remoteBase + "/api/bmddm-play?show=" + showId + "&line=" + line + "&ep=" + ep);
                String play = "";
                if (body != null) {
                    try {
                        play = new JSONObject(body).optString("url", "");
                    } catch (Exception e) {
                        evlog("resolveBmddm " + e);
                    }
                }
                if (play.length() == 0) {
                    ui.post(new Runnable() {
                        public void run() { osd("bmddm 解析失败，检查电脑 chat-proxy"); }
                    });
                    return;
                }
                final String prox = proxify(play);
                ui.post(new Runnable() {
                    public void run() { play(prox, label.length() > 0 ? label : showId); }
                });
            }
        }, "bmddm-play").start();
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
        // 本地文件（/sdcard/xxx.m3u）直接读，断网/电脑不开也能用
        String body;
        if (listUrl.startsWith("/") || listUrl.startsWith("file://")) {
            body = readLocalText(listUrl.startsWith("file://") ? listUrl.substring(7) : listUrl);
        } else {
            body = httpGet(listUrl);
        }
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
                String tag = group != null && group.length() > 0 ? group : "在线";
                String raw = resolveUrl(listUrl, line);
                // 央视直播直连 CDN：不走电脑预取代理，电脑不开机也能看（直播也不需要预取）
                boolean live = "央视".equals(tag) || listUrl.contains("/api/cctv");
                String src = live ? raw : proxify(raw);
                String title = name != null && name.length() > 0 ? name : tail(src);
                titles.add("【" + tag + "】" + title);
                srcs.add(src);
                // 央视直播列表：记下顺序，播放中上下键换台用
                if (live) {
                    synchronized (liveSrcs) {
                        if (!liveSrcs.contains(src)) {
                            liveSrcs.add(src);
                            liveNames.add(title);
                        }
                    }
                }
                name = null;
                group = null;
            }
        }
    }

    /** 读本地文件（UTF-8），失败返回 null */
    private static String readLocalText(String path) {
        java.io.FileInputStream in = null;
        try {
            in = new java.io.FileInputStream(path);
            java.io.ByteArrayOutputStream bos = new java.io.ByteArrayOutputStream();
            byte[] b = new byte[8192];
            for (int n; (n = in.read(b)) >= 0; ) bos.write(b, 0, n);
            return new String(bos.toByteArray(), "UTF-8");
        } catch (Exception e) {
            return null;
        } finally {
            try { if (in != null) in.close(); } catch (Exception ignored) {}
        }
    }

    /** 直播频道表：优先 /sdcard/cctv.m3u（手改不用重装），否则用内置 16 个央视台；conf 里已有直播列表就不动 */
    private void ensureLiveChannels(List<String> titles, List<String> srcList) {
        synchronized (liveSrcs) {
            if (!liveSrcs.isEmpty()) return;
        }
        String body = readLocalText(LIVE_M3U_LOCAL);
        if (body != null && body.trim().startsWith("#EXTM3U")) {
            int before = titles.size();
            parseM3U(body, "file://" + LIVE_M3U_LOCAL, titles, srcList);
            synchronized (liveSrcs) {
                if (!liveSrcs.isEmpty()) return;
            }
            while (titles.size() > before) {
                titles.remove(titles.size() - 1);
                srcList.remove(srcList.size() - 1);
            }
        }
        for (String[] ch : LIVE_CHANNELS) {
            addLiveChannel(titles, srcList,
                    LIVE_CDN + "/G_CCTV-" + ch[0] + "-HQ/G_CCTV-" + ch[0] + "-HQ.m3u8", ch[1]);
        }
    }

    private void addLiveChannel(List<String> titles, List<String> srcList, String url, String name) {
        if (!srcList.contains(url)) {
            titles.add("【央视】" + name);
            srcList.add(url);
        }
        synchronized (liveSrcs) {
            if (!liveSrcs.contains(url)) {
                liveSrcs.add(url);
                liveNames.add(name);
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

    private static boolean isGongDouName(String name) {
        if (name == null || name.length() == 0) return false;
        String[] k = {"甄嬛", "如懿", "延禧", "宫锁", "美人心计", "步步惊心", "宫心计", "武媚娘", "倾世皇妃", "宫怨", "媚者"};
        for (int i = 0; i < k.length; i++) if (name.contains(k[i])) return true;
        return false;
    }

    /** 内地剧翻页时粗筛清朝相关片名，避免整页古装言情 */
    private static boolean isQingThemedName(String name) {
        if (name == null || name.length() == 0) return false;
        String[] k = {"清", "康熙", "雍正", "乾隆", "慈禧", "和珅", "纪晓岚", "刘罗锅", "李卫", "王朝", "共和",
                "洋务", "道光", "光绪", "宣统", "林则徐", "李鸿章", "曾国藩", "于成龙", "喜来乐", "盐商", "虎门",
                "溥仪", "末代皇", "胡雪岩", "闯关东", "大宅门", "杨乃武", "漕运", "八旗", "鸦片战争", "状元", "师爷"};
        for (int i = 0; i < k.length; i++) if (name.contains(k[i])) return true;
        return false;
    }

    /** 清剧首页：按名剧关键词 wd= 搜，源轮询金鹰/虎牙/最大 */
    private void fetchVodQingCurated(List<String> titles, List<String> srcsOut) {
        java.util.Random r = new java.util.Random();
        int apiStart = r.nextInt(QING_APIS.length);
        java.util.HashSet<String> seenName = new java.util.HashSet<String>();
        for (int qi = 0; qi < QING_SEARCH.length; qi++) {
            String kw = QING_SEARCH[qi];
            String base = QING_APIS[(apiStart + qi) % QING_APIS.length];
            String api = base + (base.contains("?") ? "&" : "?");
            String body = fetchJson(api + "ac=videolist&wd=" + urlEnc(kw));
            if (body == null) continue;
            try {
                JSONArray list = new JSONObject(body).optJSONArray("list");
                if (list == null) continue;
                for (int i = 0; i < list.length() && srcsOut.size() < 80; i++) {
                    JSONObject v = list.optJSONObject(i);
                    if (v == null) continue;
                    String name = v.optString("vod_name", "");
                    if (isGongDouName(name)) continue;
                    String dedupe = name.replaceAll("\\s+", "");
                    if (!seenName.add(dedupe)) continue;
                    ingestOneVod(v, base, "清剧", titles, srcsOut);
                }
            } catch (Exception e) {
                evlog("fetchVodQing " + e);
            }
        }
        tabPage[10] = 1;
        tabMaxPage[10] = Math.max(tabMaxPage[10], 1);
    }

    private static boolean isBollywoodJunkName(String name) {
        if (name == null || name.length() == 0) return true;
        String[] k = {"短剧", "千金", "假千金", "印度尼西亚", "印尼", "肯尼亚", "网剧", "爽剧", "逆风翻盘", "擦边"};
        for (int i = 0; i < k.length; i++) if (name.contains(k[i])) return true;
        return false;
    }

    private static boolean isBollywoodLike(String name) {
        if (isBollywoodJunkName(name)) return false;
        String[] k = {"宝莱坞", "Bollywood", "印地语", "巴霍巴利", "阿米尔", "沙鲁克", "萨尔曼", "赫里尼克",
                "摔跤吧", "三傻大闹", "神秘巨星", "猴神大叔", "贫民窟的百万", "母亲的复仇", "起跑线",
                "调音师", "误杀瞒天", "印度", "孟买", "泰米尔", "泰卢固", "咖喱", "星星", "冠军女儿", "午餐盒"};
        for (int i = 0; i < k.length; i++) if (name.contains(k[i])) return true;
        return false;
    }

    /** 宝莱坞首页：名剧/名片 wd= 搜，源轮询金鹰/虎牙/最大 */
    private void fetchVodBollywoodCurated(List<String> titles, List<String> srcsOut) {
        java.util.Random r = new java.util.Random();
        int apiStart = r.nextInt(BOLLYWOOD_APIS.length);
        java.util.HashSet<String> seenName = new java.util.HashSet<String>();
        bollywoodSearchIdx = 0;
        for (int qi = 0; qi < BOLLYWOOD_SEARCH.length; qi++) {
            String kw = BOLLYWOOD_SEARCH[qi];
            String base = BOLLYWOOD_APIS[(apiStart + qi) % BOLLYWOOD_APIS.length];
            String api = base + (base.contains("?") ? "&" : "?");
            String body = fetchJson(api + "ac=videolist&wd=" + urlEnc(kw));
            if (body == null) continue;
            try {
                JSONArray list = new JSONObject(body).optJSONArray("list");
                if (list == null) continue;
                for (int i = 0; i < list.length() && srcsOut.size() < 80; i++) {
                    JSONObject v = list.optJSONObject(i);
                    if (v == null) continue;
                    String name = v.optString("vod_name", "");
                    if (!isBollywoodLike(name)) continue;
                    String dedupe = name.replaceAll("\\s+", "");
                    if (!seenName.add(dedupe)) continue;
                    ingestOneVod(v, base, "宝莱坞", titles, srcsOut);
                }
            } catch (Exception e) {
                evlog("fetchVodBollywood " + e);
            }
        }
        bollywoodSearchIdx = 0;
        tabPage[11] = 1;
        tabMaxPage[11] = BOLLYWOOD_SEARCH.length;
    }

    /** 收藏首页：写死/预置行 + UP 行（UP 列表只吃本地缓存，没缓存点进去再拉，保证这页秒开） */
    private void fetchFavoritesCurated(List<String> titles, List<String> srcsOut, int tabIdx) {
        addFavRows(titles, srcsOut);
        tabPage[tabIdx] = 1;
        tabMaxPage[tabIdx] = 1;
    }

    /** 构建时写入的分集表进 vodMap；列表只出一行，点进选集（与美剧集相同交互） */
    private void ensureFavSteelVodMap() {
        if (vodMap.containsKey(FAV_STEEL_VOD_KEY)) return;
        List<String[]> eps = new ArrayList<String[]>();
        for (int i = 0; i < FAV_STEEL_CIDS.length; i++) {
            eps.add(new String[]{
                    "第" + String.format("%02d", i + 1) + "集",
                    "bili://" + FAV_STEEL_BVID + "/" + FAV_STEEL_CIDS[i],
            });
        }
        vodMap.put(FAV_STEEL_VOD_KEY, eps);
    }

    private void addFavPinnedSteelVod(List<String> titles, List<String> srcsOut) {
        ensureFavSteelVodMap();
        String src = FAV_STEEL_VOD_KEY;
        int idx = srcsOut.indexOf(src);
        if (idx >= 0) {
            titles.remove(idx);
            srcsOut.remove(idx);
        }
        titles.add("【收藏】" + FAV_STEEL_LABEL);
        srcsOut.add(src);
    }

    private void ensureFavHornVodMap() {
        if (vodMap.containsKey(FAV_HORN_VOD_KEY)) return;
        List<String[]> eps = new ArrayList<String[]>();
        for (int i = 0; i < FAV_HORN_PARTS.length; i++) {
            String[] p = FAV_HORN_PARTS[i];
            if (p.length < 3) continue;
            eps.add(new String[]{
                    String.format("%02d %s", i + 1, p[0]),
                    "bili://" + p[1] + "/" + p[2],
            });
        }
        vodMap.put(FAV_HORN_VOD_KEY, eps);
    }

    private void addFavPinnedHornVod(List<String> titles, List<String> srcsOut) {
        ensureFavHornVodMap();
        String src = FAV_HORN_VOD_KEY;
        int idx = srcsOut.indexOf(src);
        if (idx >= 0) {
            titles.remove(idx);
            srcsOut.remove(idx);
        }
        titles.add(0, "【收藏】" + FAV_HORN_LABEL);
        srcsOut.add(0, src);
    }

    /** 收藏里的 UP 页：走 chat-proxy 拉投稿列表（服务端带登录态 + 风控参数翻页，电视自己拉必 -352） */
    private boolean loadFavUpVodMap(String key, String mid, String cachePrefix, boolean force) {
        if (!force) {
            List<String[]> cur = vodMap.get(key);
            if (cur != null && cur.size() > 0) return true;
            String cached = prefs.getString("fav_" + cachePrefix + "_json", "");
            long ts = prefs.getLong("fav_" + cachePrefix + "_ts", 0L);
            if (cached.length() > 2 && System.currentTimeMillis() - ts < FAV_LUHUO_CACHE_MS) {
                if (applyFavUpCacheJson(key, cached)) return true;
            }
        }
        if (remoteBase.length() == 0) return false;
        // 服务端一次给全量（猎人战情室 832 条约 30 秒；一摩尔炸鸡翅 8000+ 只给最新 2000 条约 50 秒），之后服务端缓存 30 分钟
        String body = httpGet(remoteBase + "/api/bili-up-videos?mid=" + mid, false, 8000, 120000);
        if (body == null) {
            evlog("favUp " + cachePrefix + " http null");
            return false;
        }
        try {
            JSONObject root = new JSONObject(body);
            JSONArray items = root.optJSONArray("items");
            if (items == null || items.length() == 0) return false;
            JSONArray cache = new JSONArray();
            for (int i = 0; i < items.length(); i++) {
                JSONObject it = items.optJSONObject(i);
                if (it == null) continue;
                String bvid = it.optString("bvid", "");
                if (bvid.length() == 0) continue;
                JSONObject c = new JSONObject();
                c.put("bvid", bvid);
                c.put("title", it.optString("title", bvid));
                cache.put(c);
            }
            if (!applyFavUpCacheJson(key, cache.toString())) return false;
            int total = root.optInt("total", 0);
            prefs.edit().putString("fav_" + cachePrefix + "_json", cache.toString())
                    .putLong("fav_" + cachePrefix + "_ts", System.currentTimeMillis())
                    .putInt("fav_" + cachePrefix + "_total", total)
                    .apply();
            evlog("favUp " + cachePrefix + " loaded " + cache.length() + "/" + total);
            return true;
        } catch (Exception e) {
            evlog("loadFavUpVodMap " + cachePrefix + " " + e);
            return false;
        }
    }

    /** [{bvid,title}] → vodMap[key] 的分集表（新→旧） */
    private boolean applyFavUpCacheJson(String key, String json) {
        try {
            JSONArray arr = new JSONArray(json);
            List<String[]> eps = new ArrayList<String[]>();
            for (int i = 0; i < arr.length(); i++) {
                JSONObject it = arr.optJSONObject(i);
                if (it == null) continue;
                String bvid = it.optString("bvid", "");
                if (bvid.length() == 0) continue;
                String title = it.optString("title", bvid);
                if (title.length() > 34) title = title.substring(0, 34);
                eps.add(new String[]{
                        String.format("%03d %s", i + 1, title),
                        "bili://" + bvid + "/0",
                });
            }
            if (eps.size() == 0) return false;
            vodMap.put(key, eps);
            return true;
        } catch (Exception e) {
            evlog("applyFavUpCache " + e);
            return false;
        }
    }

    /** 置顶一行：只用本地 prefs 缓存上屏（不联网，收藏页要秒开）；没缓存写「点开加载」，点进去再后台拉 */
    private void addFavPinnedUpVod(List<String> titles, List<String> srcsOut,
                                   String key, String label, String cachePrefix, int pos) {
        if (vodMap.get(key) == null) {
            String cached = prefs.getString("fav_" + cachePrefix + "_json", "");
            if (cached.length() > 2) applyFavUpCacheJson(key, cached);
        }
        List<String[]> eps = vodMap.get(key);
        String tag;
        if (eps != null && eps.size() > 0) {
            int total = prefs.getInt("fav_" + cachePrefix + "_total", 0);
            if (total > eps.size()) tag = label + "（最新 " + eps.size() + " / 共 " + total + " 期）";
            else tag = label + "（" + eps.size() + " 期·新→旧）";
        } else tag = label + "（点开加载）";
        String src = key;
        int idx = srcsOut.indexOf(src);
        if (idx >= 0) {
            titles.remove(idx);
            srcsOut.remove(idx);
        }
        int at = Math.min(pos, titles.size());
        titles.add(at, "【收藏】" + tag);
        srcsOut.add(at, src);
    }

    /** 收藏页的行顺序统一在这里排（首页和 postCache 都走它，避免两处顺序不一致） */
    private void addFavRows(List<String> titles, List<String> srcsOut) {
        addFavPinnedHornVod(titles, srcsOut);                                                    // 0
        addFavPinnedUpVod(titles, srcsOut, FAV_LRZQS_VOD_KEY, FAV_LRZQS_LABEL, "lrzqs", 1);
        addFavPinnedUpVod(titles, srcsOut, FAV_YIMOL_VOD_KEY, FAV_YIMOL_LABEL, "yimol", 2);
        addFavPinnedUpVod(titles, srcsOut, FAV_LUHUO_VOD_KEY, FAV_LUHUO_LABEL, "luhuo", 3);
        addFavPinnedUpVod(titles, srcsOut, FAV_BAGUO_VOD_KEY, FAV_BAGUO_LABEL, "bago", 4);
        addFavPinnedUpVod(titles, srcsOut, FAV_HJSWJ_VOD_KEY, FAV_HJSWJ_LABEL, "hjswj", 5);
        addFavPinnedUpVod(titles, srcsOut, FAV_YGGZ_VOD_KEY, FAV_YGGZ_LABEL, "yggz", 6);
        addFavPinnedUpVod(titles, srcsOut, FAV_ZIMUYE_VOD_KEY, FAV_ZIMUYE_LABEL, "zimuye", 7);
        addFavPinnedChuhanVod(titles, srcsOut);
        addFavPinnedJoeVod(titles, srcsOut);
        addFavPinnedEvaVod(titles, srcsOut);
        addFavPinnedSteelVod(titles, srcsOut);
        addFavPinnedUpVod(titles, srcsOut, FAV_PXDX_VOD_KEY, FAV_PXDX_LABEL, "pxdx", Integer.MAX_VALUE);
        addFavPinnedUpVod(titles, srcsOut, FAV_FLZT_VOD_KEY, FAV_FLZT_LABEL, "flzt", Integer.MAX_VALUE);
    }

    /** 收藏里的 UP 页 → {vodKey, mid, prefs 前缀, 名字}；不是 UP 页返回 null */
    private static String[] favUpOf(String id) {
        if (FAV_LRZQS_VOD_KEY.equals(id)) return new String[]{id, FAV_LRZQS_MID, "lrzqs", FAV_LRZQS_LABEL};
        if (FAV_YIMOL_VOD_KEY.equals(id)) return new String[]{id, FAV_YIMOL_MID, "yimol", FAV_YIMOL_LABEL};
        if (FAV_LUHUO_VOD_KEY.equals(id)) return new String[]{id, FAV_LUHUO_MID, "luhuo", FAV_LUHUO_LABEL};
        if (FAV_BAGUO_VOD_KEY.equals(id)) return new String[]{id, FAV_BAGUO_MID, "bago", FAV_BAGUO_LABEL};
        if (FAV_HJSWJ_VOD_KEY.equals(id)) return new String[]{id, FAV_HJSWJ_MID, "hjswj", FAV_HJSWJ_LABEL};
        if (FAV_YGGZ_VOD_KEY.equals(id)) return new String[]{id, FAV_YGGZ_MID, "yggz", FAV_YGGZ_LABEL};
        if (FAV_ZIMUYE_VOD_KEY.equals(id)) return new String[]{id, FAV_ZIMUYE_MID, "zimuye", FAV_ZIMUYE_LABEL};
        if (FAV_PXDX_VOD_KEY.equals(id)) return new String[]{id, FAV_PXDX_MID, "pxdx", FAV_PXDX_LABEL};
        if (FAV_FLZT_VOD_KEY.equals(id)) return new String[]{id, FAV_FLZT_MID, "flzt", FAV_FLZT_LABEL};
        return null;
    }

    private void ensureFavChuhanVodMap() {
        if (vodMap.containsKey(FAV_CHUHAN_VOD_KEY)) return;
        List<String[]> eps = new ArrayList<String[]>();
        for (int i = 0; i < FAV_CHUHAN_PARTS.length; i++) {
            String[] p = FAV_CHUHAN_PARTS[i];
            if (p.length < 2) continue;
            eps.add(new String[]{
                    String.format("%02d %s", i + 1, p[0]),
                    proxify(normalizeVodSrc(p[1])),
            });
        }
        vodMap.put(FAV_CHUHAN_VOD_KEY, eps);
    }

    private void addFavPinnedChuhanVod(List<String> titles, List<String> srcsOut) {
        ensureFavChuhanVodMap();
        String src = FAV_CHUHAN_VOD_KEY;
        int idx = srcsOut.indexOf(src);
        if (idx >= 0) {
            titles.remove(idx);
            srcsOut.remove(idx);
        }
        int at = titles.size(); // 顺序由 addFavRows 的调用次序决定
        titles.add(at, "【收藏】" + FAV_CHUHAN_LABEL);
        srcsOut.add(at, src);
    }


    private void ensureFavJoeVodMap() {
        if (vodMap.containsKey(FAV_JOE_VOD_KEY)) return;
        List<String[]> eps = new ArrayList<String[]>();
        for (int i = 0; i < FAV_JOE_PARTS.length; i++) {
            String[] p = FAV_JOE_PARTS[i];
            if (p.length < 2) continue;
            eps.add(new String[]{
                    String.format("%02d %s", i + 1, p[0]),
                    proxify(normalizeVodSrc(p[1])),
            });
        }
        vodMap.put(FAV_JOE_VOD_KEY, eps);
    }

    private void addFavPinnedJoeVod(List<String> titles, List<String> srcsOut) {
        ensureFavJoeVodMap();
        String src = FAV_JOE_VOD_KEY;
        int idx = srcsOut.indexOf(src);
        if (idx >= 0) {
            titles.remove(idx);
            srcsOut.remove(idx);
        }
        int at = titles.size();
        titles.add(at, "【收藏】" + FAV_JOE_LABEL);
        srcsOut.add(at, src);
    }

    private void ensureFavEvaVodMap() {
        if (vodMap.containsKey(FAV_EVA_VOD_KEY)) return;
        List<String[]> eps = new ArrayList<String[]>();
        for (int i = 0; i < FAV_EVA_PARTS.length; i++) {
            String[] p = FAV_EVA_PARTS[i];
            if (p.length < 2) continue;
            eps.add(new String[]{
                    String.format("%02d %s", i + 1, p[0]),
                    proxify(normalizeVodSrc(p[1])),
            });
        }
        vodMap.put(FAV_EVA_VOD_KEY, eps);
    }

    private void addFavPinnedEvaVod(List<String> titles, List<String> srcsOut) {
        ensureFavEvaVodMap();
        String src = FAV_EVA_VOD_KEY;
        int idx = srcsOut.indexOf(src);
        if (idx >= 0) {
            titles.remove(idx);
            srcsOut.remove(idx);
        }
        int at = titles.size();
        titles.add(at, "【收藏】" + FAV_EVA_LABEL);
        srcsOut.add(at, src);
    }

    /** 宝莱坞续页：轮询关键词再搜一批 */
    private void fetchVodBollywoodMore(List<String> titles, List<String> srcsOut, int tabIdx) {
        if (BOLLYWOOD_SEARCH.length == 0) return;
        java.util.Random r = new java.util.Random();
        for (int attempt = 0; attempt < BOLLYWOOD_SEARCH.length; attempt++) {
            int qi = (bollywoodSearchIdx + attempt) % BOLLYWOOD_SEARCH.length;
            String kw = BOLLYWOOD_SEARCH[qi];
            String base = BOLLYWOOD_APIS[r.nextInt(BOLLYWOOD_APIS.length)];
            String api = base + (base.contains("?") ? "&" : "?");
            String body = fetchJson(api + "ac=videolist&wd=" + urlEnc(kw));
            bollywoodSearchIdx = (qi + 1) % BOLLYWOOD_SEARCH.length;
            tabPage[tabIdx] = qi + 1;
            if (body == null) continue;
            try {
                JSONArray list = new JSONObject(body).optJSONArray("list");
                if (list == null) continue;
                int count = 0;
                for (int i = 0; i < list.length() && count < 40; i++) {
                    JSONObject v = list.optJSONObject(i);
                    if (v == null) continue;
                    if (!isBollywoodLike(v.optString("vod_name", ""))) continue;
                    if (ingestOneVod(v, base, "宝莱坞", titles, srcsOut)) count++;
                }
                if (count > 0) return;
            } catch (Exception e) {
                evlog("fetchVodBollywoodMore " + e);
            }
        }
    }

    private static String urlEnc(String s) {
        try {
            return URLEncoder.encode(s, "UTF-8");
        } catch (Exception e) {
            return s;
        }
    }

    /** 写入一条 vod 片单行；成功返回 true */
    private boolean ingestOneVod(JSONObject v, String base, String tag, List<String> titles, List<String> srcsOut) {
        try {
            String name = v.optString("vod_name", "?");
            String pu = v.optString("vod_play_url", "");
            int d = pu.indexOf("$$$");
            if (d >= 0) {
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
            if (eps.size() == 0) return false;
            String siteKey = Integer.toHexString(base.hashCode());
            String id = "vod://" + siteKey + ":" + v.optString("vod_id", "x");
            vodMap.put(id, eps);
            String rmk = v.optString("vod_remarks", "");
            titles.add("【" + tag + "】" + name + (rmk.length() > 0 ? " " + rmk : "") + (eps.size() > 1 ? "（" + eps.size() + "集）" : ""));
            srcsOut.add(id);
            return true;
        } catch (Exception e) {
            evlog("ingestOneVod " + e);
            return false;
        }
    }

    private boolean passesVodNameFilter(String name, int filter) {
        if (filter == VOD_FILTER_QING) return !isGongDouName(name) && isQingThemedName(name);
        if (filter == VOD_FILTER_BOLLY) return isBollywoodLike(name);
        return true;
    }

    /** vod 页：feeds 里随机挑一源，分类探测后 ac=videolist 取指定页 */
    private void fetchVod(List<String> titles, List<String> srcsOut, int pg, String[][] feeds, String tag, int tabIdx, int nameFilter) {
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
                int count = 0;
                for (int i = 0; i < list.length() && count < 100; i++) {
                    JSONObject v = list.optJSONObject(i);
                    if (v == null) continue;
                    String name = v.optString("vod_name", "?");
                    if (nameFilter != VOD_FILTER_NONE && !passesVodNameFilter(name, nameFilter)) continue;
                    if (ingestOneVod(v, base, tag, titles, srcsOut)) count++;
                }
                if (count > 0) return;
            } catch (Exception e) {
                evlog("fetchVod " + e);
            }
        }
    }

    /** vod 页点进某部片：列出分集/源，首行「返回」回片单 */
    private void showEps(final String id) {
        if (FAV_STEEL_VOD_KEY.equals(id)) ensureFavSteelVodMap();
        if (FAV_HORN_VOD_KEY.equals(id)) ensureFavHornVodMap();
        // UP 页：分集表还没拉到就后台拉一次（拉列表要几十秒，不能卡 UI 线程），拉完自动展开
        final String[] up = favUpOf(id);
        if (up != null) {
            List<String[]> cur = vodMap.get(id);
            if (cur == null || cur.size() == 0) {
                osd("正在拉取" + up[3] + "列表…");
                new Thread(new Runnable() {
                    public void run() {
                        final boolean ok = loadFavUpVodMap(id, up[1], up[2], true);
                        ui.post(new Runnable() {
                            public void run() {
                                if (ok) showEps(id);
                                else osd(up[3] + " 列表拉取失败，检查电脑 chat-proxy 是否在跑");
                            }
                        });
                    }
                }, "favUp-" + up[2]).start();
                return;
            }
        }
        if (FAV_CHUHAN_VOD_KEY.equals(id)) ensureFavChuhanVodMap();
        if (FAV_JOE_VOD_KEY.equals(id)) ensureFavJoeVodMap();
        if (FAV_EVA_VOD_KEY.equals(id)) ensureFavEvaVodMap();
        List<String[]> eps = vodMap.get(id);
        if (eps == null || eps.size() == 0) {
            osd("暂无分集数据");
            return;
        }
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
        fileList.setSelection(paths.size() > 1 ? 1 : 0); // 默认落在第 1 集，避免再按 OK 误触「返回」
    }

    private void exitEps() {
        inEpPicker = false;
        applyList(tabLabels[tab], tabSrcs[tab]);
        fileList.setSelection(0);
    }

    /** bili://bvid/cid → playurl 接口取 mp4 durl，再正常开播（进度 key 仍记 bili:// 串） */
        /** bili:// 优先走 chat-proxy 混流端点拿 1080p ts 流，播放失败（onError）再回落直连 mp4 */
    private static boolean isFavSteelBiliSrc(String src) {
        return src != null && src.startsWith("bili://" + FAV_STEEL_BVID + "/");
    }

    private static boolean isFavHornBiliSrc(String src) {
        return isFavBiliPartsSrc(src, FAV_HORN_PARTS);
    }

    private static boolean isFavBiliPartsSrc(String src, String[][] parts) {
        if (src == null || !src.startsWith("bili://")) return false;
        for (String[] p : parts) {
            if (p.length >= 2 && src.startsWith("bili://" + p[1] + "/")) return true;
        }
        return false;
    }

    /** src 是不是某个收藏 UP 页里的条目（这些走直连 mp4：能拖进度、进度角标正常，老电视不秒退） */
    private boolean isFavUpPlaySrc(String src) {
        if (src == null) return false;
        String[] keys = {FAV_LRZQS_VOD_KEY, FAV_YIMOL_VOD_KEY, FAV_LUHUO_VOD_KEY, FAV_BAGUO_VOD_KEY, FAV_HJSWJ_VOD_KEY, FAV_YGGZ_VOD_KEY};
        for (String key : keys) {
            List<String[]> eps = vodMap.get(key);
            if (eps == null) continue;
            for (String[] e : eps) {
                if (src.equals(e[1])) return true;
            }
        }
        return false;
    }

    private boolean isFavCuratedBiliSrc(String src) {
        return isFavSteelBiliSrc(src) || isFavHornBiliSrc(src) || isFavUpPlaySrc(src);
    }

    private void resolveBili(final String src, final String label) {
        if (isFavCuratedBiliSrc(src)) {
            biliFallbackSrc = "";
            biliFallbackLabel = "";
            resolveBiliDirect(src, label); // 收藏剧 20 集：直链 mp4 比混流 TS 稳（老设备/平板不易秒退列表）
            return;
        }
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
        synchronized (liveSrcs) {
            if (liveSrcs.contains(src)) return ""; // 直播没有进度/看完，别显示角标
        }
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
        synchronized (liveSrcs) {
            if (liveSrcs.contains(src)) {
                prefs.edit().remove(src).remove(src + ".d").apply(); // 直播不存进度
            }
        }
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
                    // 老电视上 prepare 可能早于 surface 就绪：这里再挂一次显示，避免「有声音没图像」
                    if (!nosurface && surfaceReady) {
                        try { m.setDisplay(holder); } catch (Exception ignored) {}
                    }
                    long dur = m.getDuration();
                    long resume = prefs.getLong(prefKey, 0);
                    if (!isLiveSrc(prefKey) && resume > 5000 && resume < dur - 10000) m.seekTo((int) resume);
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
                    int dur = 0, pos = 0;
                    try { dur = m.getDuration(); pos = m.getCurrentPosition(); } catch (Exception ignored) {}
                    if (dur >= 0 && dur < 8000 && pos < 3000) {
                        evlog("completed early dur=" + dur + " pos=" + pos);
                        osd("播放异常，请换源或重试");
                        if (biliFallbackSrc.length() > 0 && biliFallbackSrc.equals(curKey)) {
                            String s = biliFallbackSrc, l = biliFallbackLabel;
                            biliFallbackSrc = ""; biliFallbackLabel = "";
                            resolveBiliDirect(s, l);
                            return;
                        }
                        return;
                    }
                    evlog("completed");
                    finished = true;
                    savePos(dur);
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
        synchronized (liveSrcs) {
            if (liveSrcs.contains(curKey)) return; // 直播时长是 -1，存进度没意义还会留角标
        }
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
                if (isLiveNow()) { vol(-1); return true; } // 直播没有快退，左右改音量
                seek(-10000); return true;
            case KeyEvent.KEYCODE_DPAD_RIGHT:
                if (listVisible) { setTab(tab + 1); return true; }
                if (isLiveNow()) { vol(1); return true; }
                seek(10000); return true;
            case KeyEvent.KEYCODE_DPAD_UP:
                // 播央视直播时上键 = 下一个台（遥控器 CH+ 习惯），普通播放仍是音量
                if (!listVisible) { if (isLiveNow()) { zap(1); return true; } vol(1); return true; }
                break;
            case KeyEvent.KEYCODE_DPAD_DOWN:
                if (!listVisible) { if (isLiveNow()) { zap(-1); return true; } vol(-1); return true; }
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

    /** 当前播的是不是直播频道（片库「央视」列表里的源） */
    private boolean isLiveNow() {
        return curSrc != null && curSrc.length() > 0 && isLiveSrc(curSrc);
    }

    private boolean isLiveSrc(String src) {
        if (src == null || src.length() == 0) return false;
        synchronized (liveSrcs) {
            return liveSrcs.contains(src);
        }
    }

    /** 上下键换台：dir=+1 下一个台、-1 上一个台，到头绕回 */
    private void zap(int dir) {
        int size = 0, idx = 0;
        String src = "", name = "";
        synchronized (liveSrcs) {
            size = liveSrcs.size();
            if (size == 0) return;
            idx = liveSrcs.indexOf(curSrc);
            if (idx < 0) idx = dir > 0 ? -1 : 0;
            idx = ((idx + dir) % size + size) % size;
            src = liveSrcs.get(idx);
            name = liveNames.get(idx);
        }
        play(src, (idx + 1) + "/" + size + " " + name, src); // OSD 显示「2/16 CCTV-2 财经」
    }

    /** 直接切 CCTV 频道：HTTP /live?n= 用。n 认 1..17、cctv-9，也认完整频道名（CCTV-9 纪录） */
    private void playCctv(String arg) {
        String want = arg == null ? "" : arg.trim();
        if (want.length() == 0) return;
        boolean empty;
        synchronized (liveSrcs) { empty = liveSrcs.isEmpty(); }
        if (empty) ensureLiveChannels(new ArrayList<String>(), new ArrayList<String>());
        String num = want.replaceAll("(?i)^cctv[-\\s]?", "");
        if (!num.matches("\\d+")) num = null;
        int idx = -1, size = 0;
        String name = "", src = "";
        synchronized (liveSrcs) {
            size = liveSrcs.size();
            for (int i = 0; i < size; i++) {
                String nm = liveNames.get(i);
                if (nm == null) continue;
                boolean hit = num != null
                        ? nm.matches("(?i)^CCTV-?0*" + num + "(\\s.*|$)")
                        : nm.equalsIgnoreCase(want);
                if (hit) { idx = i; name = nm; src = liveSrcs.get(i); break; }
            }
        }
        if (idx < 0) { osd("没有频道 " + arg); return; }
        osd((idx + 1) + "/" + size + " " + name);
        play(src, (idx + 1) + "/" + size + " " + name, src);
    }

    // ---------- Surface ----------

    public void surfaceCreated(SurfaceHolder h) {
        surfaceReady = true;
        evlog("surfaceCreated player=" + (mp != null));
        // 播放器已经开始（甚至已经出声）但 surface 晚到时，补挂显示
        if (!nosurface && mp != null) {
            try { mp.setDisplay(h); } catch (Exception e) { evlog("setDisplay fail " + e); }
        }
    }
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

    /** UDP 发现口 :7755 —— ESP 广播 TVPLAY_DISCOVER，回 TVPLAY_IP <本机IP>（电视 IP 变了也能自动找到） */
    private void startDiscovery() {
        new Thread(new Runnable() {
            public void run() {
                try {
                    java.net.DatagramSocket ds = new java.net.DatagramSocket(HTTP_PORT);
                    udp = ds;
                    byte[] buf = new byte[128];
                    while (running) {
                        java.net.DatagramPacket p = new java.net.DatagramPacket(buf, buf.length);
                        ds.receive(p);
                        String s = new String(p.getData(), 0, p.getLength(), "UTF-8").trim();
                        if (s.startsWith("TVPLAY_DISCOVER")) {
                            byte[] out = ("TVPLAY_IP " + localIp()).getBytes("UTF-8");
                            ds.send(new java.net.DatagramPacket(out, out.length, p.getAddress(), p.getPort()));
                        }
                    }
                } catch (Exception e) {
                    if (running) evlog("udp discovery " + e);
                }
            }
        }, "discover").start();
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
        if ("/live".equals(path)) {
            final String n = arg(q, "n");
            if (n == null || n.length() == 0) return "need n";
            ui.post(new Runnable() { public void run() { playCctv(n); } });
            return "ok";
        }
        if ("/launch".equals(path)) {
            final String pkg = arg(q, "pkg");
            ui.post(new Runnable() { public void run() { launchApp(pkg); } });
            return "ok";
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
            return "{\"pos\":" + pos + ",\"dur\":" + dur + ",\"playing\":" + playing + ",\"surface\":" + surfaceReady
                    + ",\"list\":" + listVisible + ",\"url\":\"" + jsonEsc(curSrc) + "\"}";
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
        ui.post(new Runnable() {
            public void run() {
                osd.setText(s);
                osd.setVisibility(View.VISIBLE);
                ui.removeCallbacks(hideOsd);
                ui.postDelayed(hideOsd, 3000); // 提示 3 秒后自动消失，别一直盖在电视画面上
            }
        });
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
